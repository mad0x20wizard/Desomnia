using Autofac;
using Autofac.Core.Resolving.Pipeline;
using Xunit;

namespace MadWizard.Desomnia.Tests;

public class AutofacMiddlewareTests
{
    [Fact]
    public void MiddlewareMatchesImplementationTypesAndSkipsOtherActivationStyles()
    {
        var calls = new List<Type>();
        var builder = new ContainerBuilder();

        builder.RegisterType<Service>();
        builder.RegisterMiddleware<Service>(new CallbackMiddleware(context => calls.Add(context.Registration.Activator.LimitType)));
        builder.RegisterType<DerivedService>().As<IService>();
        builder.RegisterType<UnrelatedService>();
        builder.RegisterInstance(new Service()).Named<Service>("instance");
        builder.Register(_ => new Service()).Named<Service>("delegate");

        using var container = builder.Build();

        container.Resolve<Service>();
        container.Resolve<IService>();
        container.Resolve<UnrelatedService>();
        container.ResolveNamed<Service>("instance");
        container.ResolveNamed<Service>("delegate");

        Assert.Equal(new[] { typeof(Service), typeof(DerivedService) }, calls);
    }

    [Fact]
    public void ModulesAttachMiddlewareToEarlierAndLaterRegistrations()
    {
        var calls = new List<Type>();
        var builder = new ContainerBuilder();

        builder.RegisterType<Service>();
        builder.RegisterModule(new MiddlewareModule(new CallbackMiddleware(context => calls.Add(context.Registration.Activator.LimitType))));
        builder.RegisterType<DerivedService>().As<IService>();

        using var container = builder.Build();

        container.Resolve<Service>();
        container.Resolve<IService>();

        Assert.Equal(new[] { typeof(Service), typeof(DerivedService) }, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChildRegistrationsInheritMiddlewareWithoutModifyingImportedRegistrations(bool useModule)
    {
        var parentCalls = new List<Type>();
        var childCalls = new List<Type>();
        var builder = new ContainerBuilder();

        builder.RegisterMiddleware<Service>(new CallbackMiddleware(context => parentCalls.Add(context.Registration.Activator.LimitType)));
        builder.RegisterType<Service>();

        using var root = builder.Build();
        using var child = root.BeginLifetimeScope(registrations =>
        {
            registrations.RegisterType<DerivedService>();

            var middleware = new CallbackMiddleware(context => childCalls.Add(context.Registration.Activator.LimitType));

            if (useModule)
                registrations.RegisterModule(new MiddlewareModule(middleware));
            else
                registrations.RegisterMiddleware<Service>(middleware);
        });
        using var sibling = root.BeginLifetimeScope(registrations => registrations.RegisterType<DerivedService>());

        child.Resolve<Service>();
        child.Resolve<DerivedService>();
        sibling.Resolve<DerivedService>();

        Assert.Equal(new[] { typeof(Service), typeof(DerivedService), typeof(DerivedService) }, parentCalls);
        Assert.Equal(new[] { typeof(DerivedService) }, childCalls);
    }

    [Fact]
    public void MiddlewareRespectsTheRequestedInsertionOrder()
    {
        var calls = new List<string>();
        var builder = new ContainerBuilder();

        builder.RegisterMiddleware<Service>(new CallbackMiddleware(_ => calls.Add("first")));
        builder.RegisterMiddleware<Service>(new CallbackMiddleware(_ => calls.Add("last")), MiddlewareInsertionMode.EndOfPhase);
        builder.RegisterMiddleware<Service>(new CallbackMiddleware(_ => calls.Add("start")), MiddlewareInsertionMode.StartOfPhase);
        builder.RegisterType<Service>();

        using var container = builder.Build();

        container.Resolve<Service>();

        Assert.Equal(new[] { "start", "first", "last" }, calls);
    }

    private sealed class CallbackMiddleware(Action<ResolveRequestContext> callback) : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            callback(context);
            next(context);
        }
    }

    private sealed class MiddlewareModule(IResolveMiddleware middleware) : Autofac.Module
    {
        protected override void Load(ContainerBuilder builder)
        {
            builder.RegisterMiddleware<Service>(middleware);
        }
    }

    private interface IService { }

    private class Service : IService { }
    private sealed class DerivedService : Service { }
    private sealed class UnrelatedService { }
}
