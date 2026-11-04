using Autofac;
using Autofac.Builder;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Context.Parameters;
using MadWizard.Desomnia.Network.Device.Filter;
using MadWizard.Desomnia.Network.Filter;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Neighborhood;
using NetTools;
using System.Collections.Concurrent;
using System.Net;
using System.Reactive.Disposables;

namespace MadWizard.Desomnia.Network.Context
{
    public abstract class FilterContext : Context
    {
        private readonly bool _needsTCPData;

        private readonly ConcurrentBag<string> _dynamicHostFilters = [];

        protected FilterContext(ILifetimeScope parent)
        {
            _needsTCPData = parent.ResolveOptional<SystemUsageInspector>() is not null;
        }

        protected void PreventUsingParentFilterRules(ContainerBuilder builder)
        {
            builder.UseTaggedFilterRules(Guid.NewGuid().ToString("N"));
        }

        protected void RegisterFilters(ContainerBuilder builder, IFilterInfo info)
        {
            RegisterFilterRules(builder, info.FilterRules);
        }

        protected bool RegisterFilterRules(ContainerBuilder builder, IEnumerable<IFilterRuleInfo> rules)
        {
            bool needsPayload = false;

            foreach (var rule in rules)
                needsPayload |= RegisterFilterRule(builder, rule);

            return needsPayload;
        }

        protected virtual bool RegisterFilterRule(ContainerBuilder builder, IFilterRuleInfo rule)
        {
            switch (rule)
            {
                case HostFilterRuleInfo host:
                    RegisterHostFilter(builder, host);
                    break;

                case HostRangeFilterRuleInfo range:
                    RegisterHostRangeFilter(builder, range);
                    break;

                case ForeignHostFilterRuleInfo foreign:
                    RegisterManyHostFilter<ForeignHostFilterRule>(builder, foreign);
                    break;

                case EveryHostFilterRuleInfo every:
                    RegisterManyHostFilter<EveryHostFilterRule>(builder, every);
                    break;

                case ServiceFilterRuleInfo service:
                    RegisterServiceFilter(builder, service);
                    break;

                case PingFilterRuleInfo ping:
                    RegisterPingFilter(builder, ping);
                    break;

                default:
                    throw new NotSupportedException($"Filter rule '{rule.GetType().FullName}' is not supported by '{GetType().Name}'.");
            }

            return false;
        }

        protected IRegistrationBuilder<T, ConcreteReflectionActivatorData, SingleRegistrationStyle> RegisterRule<T>(
            ContainerBuilder builder, IFilterRuleInfo info) where T : FilterRule
        {
            RememberDynamicHostFilters([info]);

            return builder.RegisterFilterRule<T>(info.Type);
        }

        protected NestedFilterRulesParameter<T> RegisterNestedFilterRules<T>(ContainerBuilder builder, IEnumerable<IFilterRuleInfo> rules) where T : FilterRule
        {
            NestedFilterRulesParameter<T> nested;

            using (builder.RegisterNestedFilterRules(out nested))
            {
                foreach (var rule in rules)
                {
                    RegisterFilterRule(builder, rule);
                }
            }

            return nested;
        }

        protected void RegisterHostFilter(ContainerBuilder builder, HostFilterRuleInfo filter)
        {
            if (filter.IsDynamic)
            {
                RegisterRule<DynamicHostFilterRule>(builder, filter)
                    .WithParameter(NetworkHostParameter<NetworkHost>.FindBy(filter.Name!));
            }
            else
            {
                RegisterRule<StaticHostFilterRule>(builder, filter)
                    .WithParameter(TypedParameter.From(filter.IPAddresses));
            }
        }

        protected void RegisterHostRangeFilter(ContainerBuilder builder, HostRangeFilterRuleInfo filter)
        {
            if (filter is LocalRangeFilterRuleInfo)
            {
                RegisterRule<LocalRangeFilterRule>(builder, filter);
            }
            else if (filter.IsDynamic)
            {
                RegisterRule<DynamicHostRangeFilterRule>(builder, filter)
                    .WithParameter(NetworkHostRangeParameter.FindBy(filter.Name!));
            }
            else if (filter.AddressRange is IPAddressRange addressRange)
            {
                RegisterRule<StaticHostRangeFilterRule>(builder, filter)
                    .WithParameter(TypedParameter.From(addressRange));
            }
            else
            {
                throw new ArgumentException("A host range filter requires a name or an address range.", nameof(filter));
            }
        }

        private void RegisterManyHostFilter<T>(ContainerBuilder builder, EveryHostFilterRuleInfo filter) where T : EveryHostFilterRule
        {
            RegisterRule<T>(builder, filter).WithProperty(RegisterNestedFilterRules<HostFilterRule>(builder, filter));
        }

        protected void RegisterServiceFilter(ContainerBuilder builder, ServiceFilterRuleInfo filter)
        {
            var children = RegisterNestedFilterRules<HostFilterRule>(builder, filter);

            foreach (var service in filter.Service)
            {
                RegisterRule<ServiceFilterRule>(builder, filter)
                    .WithParameter(TypedParameter.From(service))
                    .WithProperty(children);

                if (filter.Type is FilterRuleType.Must or FilterRuleType.May)
                    RegisterServiceTrafficFilter(builder, [service]);
            }
        }

        /// <summary>Capture selection belongs to the service, independently of its admission rules.</summary>
        protected void RegisterServiceTrafficFilter(ContainerBuilder builder, IEnumerable<IPService> ports, bool needsPayload = false)
        {
            foreach (var port in ports.Distinct())
            {
                if (port.Protocol.HasFlag(IPProtocol.TCP))
                    RegisterTrafficFilter(builder, new TCPTrafficType(port.Port, _needsTCPData || needsPayload));
                if (port.Protocol.HasFlag(IPProtocol.UDP))
                    RegisterTrafficFilter(builder, new UDPTrafficType(port.Port));
            }
        }

        protected void RegisterPingFilter(ContainerBuilder builder, PingFilterRuleInfo? filter)
        {
            if (filter != null)
            {
                if (filter.Type is FilterRuleType.Must or FilterRuleType.May)
                    RegisterTrafficFilter(builder, new ICMPEchoTrafficType());

                var children = RegisterNestedFilterRules<HostFilterRule>(builder, filter);

                RegisterRule<PingFilterRule>(builder, filter)
                    .WithParameter(children);
            }
        }

        #region Dynamic HostFilterRule resolution
        private void RememberDynamicHostFilters(IEnumerable<IFilterRuleInfo> rules)
        {
            foreach (var name in FilterRuleReferences.GetHostReferences(rules))
            {
                _dynamicHostFilters.Add(name);
            }
        }

        public IEnumerable<string> FindMissingDynamicHosts(IEnumerable<NetworkHost> hosts)
        {
            foreach (string name in _dynamicHostFilters.Distinct())
            {
                if (!hosts.Any(host => host.Name == name))
                {
                    yield return name;
                }
            }
        }

        protected internal virtual void ResolveFilterRules()
        {
            Scope?.Resolve<FilterRule[]>();
        }
        #endregion

    }

    file static class FilterContextExt
    {
        const string FILTER_OPTIONS    = "filterOptions";

        public readonly record struct FilterRuleOptions
        {
            internal string? TagName { get; init; }

            internal object? Group { get; init; }
        }

        extension(ContainerBuilder builder)
        {
            private FilterRuleOptions? Options
            {
                get
                {
                    if (builder.Properties.TryGetValue(FILTER_OPTIONS, out object? opt) && opt is FilterRuleOptions options)
                    {
                        return options;
                    }

                    return null;
                }

                set
                {
                    builder.Properties[FILTER_OPTIONS] = value;
                }
            }

            private IDisposable Use(FilterRuleOptions options)
            {
                var previous = builder.Options;

                builder.Options = options;

                return Disposable.Create(() => builder.Options = previous);
            }

            public void UseTaggedFilterRules(string tagName)
            {
                // A child builder may inherit its parent's tag, but an active nested group must remain intact.
                if (builder.Options?.Group is not null)
                    throw new InvalidOperationException("FilterRule tag must be applied before creating nested filter rules.");

                builder.RegisterComposite<RuleFilter, IFilter>()
                    .WithParameter(new FilterRulesParameter(tagName));

                builder.Options = new() { TagName = tagName };
            }

            public IDisposable RegisterNestedFilterRules<T>(out NestedFilterRulesParameter<T> children) where T : FilterRule
            {
                var group = new object();

                children = new NestedFilterRulesParameter<T>(group);

                return builder.Use((builder.Options ?? default) with { Group = group });
            }

            public IRegistrationBuilder<T, ConcreteReflectionActivatorData, SingleRegistrationStyle> RegisterFilterRule<T>(FilterRuleType type) where T : FilterRule
            {
                var reg = builder.RegisterType<T>()
                    .WithParameter(TypedParameter.From(type))
                    .SingleInstance();

                var options = builder.Options ?? default;

                if (options.TagName is string tag)
                {
                    reg.WithMetadata("tag", tag);
                }

                if (options.Group is object group)
                {
                    reg.Keyed<FilterRule>(group);
                }
                else
                {
                    reg.As<FilterRule>();
                }

                return reg;
            }

        }
    }
}
