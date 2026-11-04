using Autofac;
using Autofac.Core;
using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Context.Parameters
{
    public class NestedFilterRulesParameter<T> : ResolvedParameter where T : FilterRule
    {
        internal NestedFilterRulesParameter(object group) : base(
            (parameter, context) => parameter.ParameterType == typeof(T[]),
            (parameter, context) => context.ResolveKeyed<IEnumerable<FilterRule>>(group).Cast<T>().ToArray())
        {

        }
    }
}
