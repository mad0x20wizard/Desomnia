using Autofac;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Context;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class NestedFilterRegistrationTests
{
    private static readonly IPAddress First = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress Second = IPAddress.Parse("192.0.2.2");

    [Fact]
    public void SiblingAndEmptyGroupsDoNotLeakIntoRootRules()
    {
        using var root = Container();
        using var context = new RegistrationContext(root, (context, builder) =>
        {
            context.RegisterGroup<HostFilterRule>(builder, [new HostFilterRuleInfo(First)]);
            context.RegisterGroup<HostFilterRule>(builder, [new HostFilterRuleInfo(Second)]);
            context.RegisterGroup<HostFilterRule>(builder, []);
            context.Register(builder, new HostFilterRuleInfo(IPAddress.Loopback));
        });

        var groups = context.Scope.Resolve<RuleGroup<HostFilterRule>[]>();
        Assert.Equal(3, groups.Length);
        Assert.True(Assert.Single(groups[0].Rules).MatchesAddress(First));
        Assert.False(groups[0].Rules[0].MatchesAddress(Second));
        Assert.True(Assert.Single(groups[1].Rules).MatchesAddress(Second));
        Assert.Empty(groups[2].Rules);
        Assert.True(Assert.IsType<StaticHostFilterRule>(Assert.Single(context.Scope.Resolve<FilterRule[]>())).MatchesAddress(IPAddress.Loopback));
    }

    [Fact]
    public void OneDefinitionCanRegisterMultipleRulesInTheSameGroup()
    {
        using var root = Container();
        using var context = new RegistrationContext(root, (context, builder) =>
            context.RegisterGroup<ServiceFilterRule>(builder,
            [
                new ServiceFilterRuleInfo { Protocol = IPProtocol.TCP | IPProtocol.UDP, Port = 53, Type = FilterRuleType.MustNot }
            ]));

        var group = context.Scope.Resolve<RuleGroup<ServiceFilterRule>>();

        Assert.Equal(new[] { IPProtocol.TCP, IPProtocol.UDP }, group.Rules.Select(rule => rule.Service.Protocol));
        Assert.All(group.Rules, rule => Assert.Empty(rule.HostRules));
        Assert.Empty(context.Scope.Resolve<FilterRule[]>());
    }

    [Fact]
    public void FailedNestedRegistrationRestoresBothEnclosingGroupAndRootOptions()
    {
        using var root = Container();
        using var context = new RegistrationContext(root, (context, builder) =>
        {
            context.Isolate(builder);
            context.RegisterGroup<HostFilterRule>(builder, [new RecoveringHostInfo { IPv4 = First }]);

            Assert.Throws<NotSupportedException>(() => context.RegisterGroup<HostFilterRule>(builder, [new UnsupportedInfo()]));
            context.Register(builder, new HostFilterRuleInfo(Second));
        });

        var group = context.Scope.Resolve<RuleGroup<HostFilterRule>>();
        var rootRule = Assert.IsType<StaticHostFilterRule>(Assert.Single(context.Scope.Resolve<IFilter>().Rules));

        Assert.True(Assert.Single(group.Rules).MatchesAddress(First));
        Assert.True(rootRule.MatchesAddress(Second));
    }

    [Fact]
    public void IsolatedChildUsesItsOwnTagEvenWhenParentIsAlreadyIsolated()
    {
        using var root = Container();
        using var parent = new RegistrationContext(root, (context, builder) =>
        {
            context.Isolate(builder);
            context.Register(builder, new HostFilterRuleInfo(First));
        });
        using var child = new RegistrationContext(parent.Scope, (context, builder) =>
        {
            context.Isolate(builder);
            context.Register(builder, new HostFilterRuleInfo(Second));
        });

        var parentRule = Assert.IsType<StaticHostFilterRule>(Assert.Single(parent.Scope.Resolve<IFilter>().Rules));
        var childRule = Assert.IsType<StaticHostFilterRule>(Assert.Single(child.Scope.Resolve<IFilter>().Rules));

        Assert.True(parentRule.MatchesAddress(First));
        Assert.True(childRule.MatchesAddress(Second));
        Assert.NotSame(parentRule, childRule);
    }

    private static IContainer Container()
    {
        var builder = new ContainerBuilder();
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>));

        return builder.Build();
    }

    private sealed class RuleGroup<T>(T[] rules) where T : FilterRule
    {
        public T[] Rules => rules;
    }

    private sealed class UnsupportedInfo : IFilterRuleInfo
    {
        public FilterRuleType Type { get; set; }
    }

    private sealed class RecoveringHostInfo : HostFilterRuleInfo { }

    private sealed class RegistrationContext : FilterContext
    {
        public RegistrationContext(ILifetimeScope parent, Action<RegistrationContext, ContainerBuilder> configure) : base(parent)
        {
            Scope = parent.BeginLifetimeScope(builder => configure(this, builder));
        }

        public void Register(ContainerBuilder builder, IFilterRuleInfo rule) => RegisterFilterRule(builder, rule);

        public void RegisterGroup<T>(ContainerBuilder builder, IEnumerable<IFilterRuleInfo> rules) where T : FilterRule
        {
            var children = RegisterNestedFilterRules<T>(builder, rules);

            builder.RegisterType<RuleGroup<T>>().WithParameter(children);
        }

        public void Isolate(ContainerBuilder builder) => PreventUsingParentFilterRules(builder);

        protected override bool RegisterFilterRule(ContainerBuilder builder, IFilterRuleInfo rule)
        {
            if (rule is RecoveringHostInfo host)
            {
                Assert.Throws<NotSupportedException>(() => RegisterNestedFilterRules<HostFilterRule>(builder, [new UnsupportedInfo()]));

                RegisterHostFilter(builder, host);
                return false;
            }

            return base.RegisterFilterRule(builder, rule);
        }
    }
}
