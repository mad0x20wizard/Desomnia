namespace MadWizard.Desomnia.Configuration.Binding
{
    /// <summary>Bind properties even when the type also implements a collection interface.</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = true)]
    public sealed class ConfigurationObjectAttribute : Attribute
    {
        internal static bool IsDefinedOn(Type type) => type.IsDefined(typeof(ConfigurationObjectAttribute), inherit: true)
            || type.GetInterfaces().Any(contract => contract.IsDefined(typeof(ConfigurationObjectAttribute), inherit: true));
    }
}
