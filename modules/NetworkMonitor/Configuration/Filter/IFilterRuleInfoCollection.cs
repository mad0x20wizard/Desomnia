using MadWizard.Desomnia.Configuration.Binding;
using System.Collections;

namespace MadWizard.Desomnia.Network.Configuration.Filter
{
    [ConfigurationObject]
    public interface IFilterRuleInfoCollection : ICollection<IFilterRuleInfo>
    {
        bool ICollection<IFilterRuleInfo>.IsReadOnly => false;

        int ICollection<IFilterRuleInfo>.Count
        {
            get
            {
                int count = 0;

                foreach (var rule in this)
                    count = checked(count + 1);

                return count;
            }
        }

        bool ICollection<IFilterRuleInfo>.Contains(IFilterRuleInfo item)
        {
            foreach (var rule in this)
                if (EqualityComparer<IFilterRuleInfo>.Default.Equals(rule, item))
                    return true;

            return false;
        }

        void ICollection<IFilterRuleInfo>.Clear()
        {
            if (IsReadOnly)
                throw new NotSupportedException("The filter rule collection is read-only.");

            // Removing a child can invalidate the enumerator of its typed collection.
            List<IFilterRuleInfo> children = [];

            foreach (var rule in this)
                children.Add(rule);

            foreach (var rule in children)
                Remove(rule);
        }

        void ICollection<IFilterRuleInfo>.CopyTo(IFilterRuleInfo[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);

            if (arrayIndex > array.Length || Count > array.Length - arrayIndex)
                throw new ArgumentException("The destination array has insufficient space.", nameof(array));

            foreach (var rule in this)
                array[arrayIndex++] = rule;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
