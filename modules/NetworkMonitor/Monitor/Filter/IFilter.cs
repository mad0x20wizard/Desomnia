using MadWizard.Desomnia.Network.Filter.Rules;

namespace MadWizard.Desomnia.Network.Filter
{
    public interface IFilter
    {
        FilterRule[] Rules => [];

        bool ShouldFilter(IFilterContext context);
    }

    internal class CompositeFilter(IEnumerable<IFilter> filters) : IFilter
    {
        FilterRule[] IFilter.Rules => field ??= [.. filters.SelectMany(x => x.Rules)];

        bool IFilter.ShouldFilter(IFilterContext context)
        {
            AdditionalDataNeededException? pending = null;

            foreach (IFilter filter in filters)
            {
                try
                {
                    if (filter.ShouldFilter(context))
                        return true;
                }
                catch (AdditionalDataNeededException needed)
                {
                    pending ??= needed;
                }
            }

            return pending is null ? false : throw pending;
        }
    }
}
