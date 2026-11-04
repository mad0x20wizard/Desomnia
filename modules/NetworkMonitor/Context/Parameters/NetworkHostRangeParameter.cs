using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Network.Neighborhood;

namespace MadWizard.Desomnia.Network.Context.Parameters
{
    internal class NetworkHostRangeParameter(string name) : ResolvedParameter(
        (parameter, context) => parameter.ParameterType == typeof(NetworkHostRange),
        (parameter, context) => context.Resolve<NetworkContext>().FindRangeBy(name)
            ?? throw new KeyNotFoundException(name))
    {
        internal static NetworkHostRangeParameter FindBy(string name) => new(name);
    }
}
