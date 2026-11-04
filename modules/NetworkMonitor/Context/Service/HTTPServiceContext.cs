using Autofac;
using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Services;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using MadWizard.Desomnia.Network.Watch;
using System.Net;

namespace MadWizard.Desomnia.Network.Context
{
    public class HTTPServiceContext : NetworkServiceContext
    {
        public HTTPServiceContext(ILifetimeScope parent, WatchedHTTPServiceInfo info, ServiceOptions options = default)
            : base(parent, info, options)
        {

        }

        protected override void RegisterServiceWatch(ContainerBuilder builder, WatchedServiceInfo info)
        {
            if (info.Protocol != IPProtocol.TCP)
                throw new ArgumentException("A HTTP service must be a TCP service.", nameof(info));

            var watch = RegisterServiceWatch<HTTPServiceWatch>(builder, info);

            if (((WatchedHTTPServiceInfo)info).Pattern is { IsEmpty: false } root)
            {
                watch.WithProperty(TypedParameter.From<HTTPRequestPattern?>(root));
            }
        }

        protected override bool RegisterFilters(ContainerBuilder builder, WatchedServiceInfo info)
        {
            bool needsPayload = base.RegisterFilters(builder, info);

            if (((WatchedHTTPServiceInfo)info).Pattern is { IsEmpty: false } root)
            {
                // Interpret the service's root pattern as a sibling Must rule.
                RegisterFilterRule(builder, new HTTPRequestFilterRuleInfo(root) { Type = FilterRuleType.Must });

                needsPayload = true;
            }

            if (needsPayload)
            {
                builder.RegisterType<HTTPFilterContextParser>()
                    .As<IFilterContextParser>()
                    .SingleInstance();
            }

            return needsPayload;
        }

        protected override bool RegisterFilterRule(ContainerBuilder builder, IFilterRuleInfo rule)
        {
            if (rule is HTTPRequestFilterRuleInfo request)
            {
                var hosts = RegisterNestedFilterRules<HostFilterRule>(builder,
                    request.Where(child => child is HostFilterRuleInfo or HostRangeFilterRuleInfo));
                var requests = RegisterNestedFilterRules<HTTPRequestFilterRule>(builder, 
                    request.RequestFilterRule);

                RegisterRule<HTTPRequestFilterRule>(builder, request)
                    .WithParameter(TypedParameter.From<HTTPRequestPattern>(request))
                    .WithProperty(hosts)
                    .WithProperty(requests);

                return true;
            }

            return base.RegisterFilterRule(builder, rule);
        }
    }
}
