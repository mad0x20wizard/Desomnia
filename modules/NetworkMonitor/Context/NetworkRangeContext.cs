using Autofac;
using MadWizard.Desomnia.Network.Configuration.Hosts;
using MadWizard.Desomnia.Network.Neighborhood;

namespace MadWizard.Desomnia.Network.Context
{
    public class NetworkRangeContext : FilterContext
    {
        public NetworkHostRange Range { get; }

        public NetworkHostRangeInfo Config { get; }

        public NetworkRangeContext(ILifetimeScope parent, NetworkHostRangeInfo info) : base(parent)
        {
            Config = info;

            Scope = parent.BeginLifetimeScope(builder => RegisterRange(builder, info));

            try
            {
                Range = Scope.Resolve<NetworkHostRange>();
            }
            catch
            {
                Scope.Dispose();
                throw;
            }
        }

        protected virtual void RegisterRange(ContainerBuilder builder, NetworkHostRangeInfo info)
        {
            builder.RegisterType<NetworkHostRange>()
                .WithParameter(TypedParameter.From(info.Name))
                .SingleInstance();
        }

        // Called only after all range members and referenced definitions are available.
        // Derived contexts own any activated provider through their scope.
        public virtual void Activate(NetworkContext network) { }
    }
}
