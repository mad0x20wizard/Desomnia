using Autofac;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Configuration.Filter;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Configuration.Knocking;
using MadWizard.Desomnia.Network.Context.Parameters;
using MadWizard.Desomnia.Network.Filter.Rules;
using MadWizard.Desomnia.Network.Knocking;
using MadWizard.Desomnia.Network.Knocking.Events;
using MadWizard.Desomnia.Network.Knocking.Filter;
using MadWizard.Desomnia.Network.Knocking.Secrets;
using MadWizard.Desomnia.Network.Neighborhood;
using MadWizard.Desomnia.Network.Neighborhood.Options;
using MadWizard.Desomnia.Network.Services.Knocking;
using NetTools;
using System.Net;
using System.Text;

namespace MadWizard.Desomnia.Network.Context
{
    public class DynamicRangeContext : NetworkRangeContext, IIEnumerable<KnockStanza>
    {
        readonly IList<ILifetimeScope> _scopes = [];

        private readonly DynamicHostRangeInfo _config;

        private NetworkSegment TargetNetwork { get; set; } = null!;

        public DynamicRangeContext(ILifetimeScope parent, DynamicHostRangeInfo config) : base(parent, config)
        {
            _config = config;
        }

        protected override void RegisterRange(ContainerBuilder builder, NetworkHostRangeInfo info)
        {
            var rules = ((DynamicHostRangeInfo)info).ServiceFilterRule.SelectMany(filter =>
                filter.Service.Select(service => new ServiceFilterRule
                {
                    Type = filter.Type,
                    Service = service,
                    HostRules = []
                })).ToArray();

            builder.RegisterType<NetworkServiceHostRange>().As<NetworkHostRange>()
                .WithParameter(TypedParameter.From(info.Name))
                .WithParameter(TypedParameter.From(rules))
                .SingleInstance();
        }

        public override void Activate(NetworkContext context)
        {
            var network = context.Config;
            var config = _config;
            var method = DetermineMethod(Scope, network, config);
            var port = DeterminePort(network, config);

            TargetNetwork = context.Network;

            // Keep activation separate from range ownership so a failed stanza setup
            // can be rolled back without disposing the range's existing members.
            var lifetime = Scope.BeginLifetimeScope();

            try
            {
                foreach (var secret in config.SharedSecret)
                {
                    var scope = lifetime.BeginLifetimeScope(MatchingScopeLifetimeTags.KnockLifetimeScopeTag, builder =>
                    {
                        var stanza = builder.RegisterType<KnockStanza>()
                            .WithParameter(TypedNamedResolvedParameter<IKnockDetector>.FindBy(method))
                            .WithParameter(TypedParameter.From(DetermineTimeout(network, config)))
                            .WithParameter(TypedParameter.From(DetermineLabel(config, secret)))
                            .WithParameter(TypedParameter.From(BuildSharedSecret(secret)))
                            .WithParameter(TypedParameter.From(port))
                            .SingleInstance()
                            .AsSelf();

                        stanza.OnActivated(args => args.Instance.Knocked += KnockStanza_Knocked);
                        stanza.OnRelease(instance => instance.Knocked -= KnockStanza_Knocked);

                        PreventUsingParentFilterRules(builder);

                        RegisterTrafficFilter(builder, port);
                        RegisterPacketFilters(builder, config);
                        RegisterKnockFilters(builder, config);
                    });

                    lifetime.Disposer.AddInstanceForDisposal(scope);

                    _scopes.Add(scope);
                }

                var knocking = context.Scope.Resolve<KnockService>();

                foreach (var stanza in this)
                {
                    knocking.AddStanza(stanza);

                    lifetime.CurrentScopeEnding += (sender, args) =>
                    {
                        knocking.RemoveStanza(stanza);
                    };
                }

                Scope.Disposer.AddInstanceForDisposal(lifetime);
            }
            catch
            {
                lifetime.Dispose();

                _scopes.Clear();

                throw;
            }
        }

        #region Configuration coalescing
        private static string DetermineMethod(ILifetimeScope parent, NetworkMonitorConfig network, DynamicHostRangeInfo config)
        {
            var method = config.KnockMethod ?? network.KnockMethod;

            // Fail here, while the caller can still discard this context, instead of on first stanza resolution.
            if (!parent.IsRegisteredWithName<IKnockDetector>(method))
                throw new InvalidOperationException($"Unknown knock method '{method}'");

            return method;
        }

        private static IPService DeterminePort(NetworkMonitorConfig network, DynamicHostRangeInfo config)
        {
            return new IPService(config.KnockProtocol ?? network.KnockProtocol, config.KnockPort ?? network.KnockPort);
        }

        private static TimeSpan DetermineTimeout(NetworkMonitorConfig network, DynamicHostRangeInfo config)
        {
            return config.KnockTimeout ?? network.KnockTimeout;
        }

        private static string DetermineLabel(DynamicHostRangeInfo config, SharedSecretData secret)
        {
            return $"{config.Name}{(secret.Label != null ? $"::{secret.Label}" : "")}"; // maybe mit index?
        }

        private static SharedSecret BuildSharedSecret(SharedSecretData data)
        {
            byte[]? key = null;
            byte[]? authKey = null;

            DigestType authType = default;

            Encoding defaultEncoding = data.Encoding ?? Encoding.UTF8;

            if (data.Key is KeyData keyData)
            {
                key = SharedSecret.TryConvert(keyData.Text, keyData.Encoding ?? defaultEncoding);

                if (data.AuthKey is AuthKeyData authKeyData)
                {
                    authKey = SharedSecret.TryConvert(authKeyData.Text, authKeyData.Encoding ?? defaultEncoding);
                    authType = authKeyData.Type;
                }
            }
            else
            {
                key = SharedSecret.TryConvert(data.Text, defaultEncoding);
            }

            return new SharedSecret(key ?? throw new Exception($"Invalid SecretKey = '{data.Label}'"), authKey, authType);
        }
        #endregion

        #region Filter registration
        private void RegisterPacketFilters(ContainerBuilder builder, DynamicHostRangeInfo config)
        {
            // Host predicates restrict incoming knocks; service predicates restrict range usage.
            RegisterFilterRules(builder, config.Where(rule => rule is HostFilterRuleInfo or HostRangeFilterRuleInfo));
        }

        private void RegisterKnockFilters(ContainerBuilder builder, DynamicHostRangeInfo config)
        {
            if (config.ProofIP)
            {
                builder.RegisterType<KnockSourceIPFilter>().As<IKnockFilter>()
                    .SingleInstance();
            }

            if (config.ProofTime is TimeSpan time)
            {
                builder.RegisterType<KnockTimeFilter>().As<IKnockFilter>()
                    .WithParameter(TypedParameter.From(time))
                    .SingleInstance();
            }

            builder.RegisterComposite<CompositeKnockFilter, IKnockFilter>();
        }

        protected internal override void ResolveFilterRules()
        {
            // Knock rules live in the individual stanza scopes. Resolve them here as well,
            // once their hosts exist, so those hosts are protected by the filter references.

            foreach (var stanza in this)
            {
                _ = stanza.PacketFilter.Value;
            }
        }
        #endregion

        private void KnockStanza_Knocked(object? sender, KnockEventArgs args)
        {
            var stanza = (KnockStanza)sender!;

            var ip = args.SourceEndPoint.Address;

            Range.AddAddressRange(new IPAddressRange(ip), new IPAddressRangeOptions(args.Timeout));

            TargetNetwork.RememberHostName(ip, stanza.Label, args.Timeout);
        }

        /// <summary>
        /// Each scope owns a single stanza; its packet filter resolves separately after
        /// the caller has created any missing dynamic filter hosts.
        /// </summary>
        IEnumerator<KnockStanza> IEnumerable<KnockStanza>.GetEnumerator()
        {
            return _scopes.Select(scope => scope.Resolve<KnockStanza>()).GetEnumerator();
        }
    }
}
