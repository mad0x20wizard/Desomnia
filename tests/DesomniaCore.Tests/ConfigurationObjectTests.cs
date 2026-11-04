using MadWizard.Desomnia.Configuration.Binding;
using MadWizard.Desomnia.Configuration.Model;
using MadWizard.Desomnia.Configuration.Xml;
using Microsoft.Extensions.Configuration;
using System.Collections.ObjectModel;
using Xunit;

namespace MadWizard.Desomnia.Tests;

public class ConfigurationObjectTests
{
    [Theory]
    [InlineData(typeof(AttributedCollection))]
    [InlineData(typeof(InheritedCollection))]
    [InlineData(typeof(InterfaceCollection))]
    [InlineData(typeof(DerivedInterfaceCollection))]
    public void MarkedCollectionsBindPropertiesWithoutCallingTheirAdd(Type type)
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Name"] = "group",
            ["Member:0:Name"] = "first",
            ["Member:1:Name"] = "second"
        }).Build();

        var value = Assert.IsAssignableFrom<ObjectCollection>(StrictConfigurationBinder.Get(configuration, type,
            options => options.ErrorOnUnknownConfiguration = true));

        Assert.Equal("group", value.Name);
        Assert.Equal(new[] { "first", "second" }, value.Member.Select(member => member.Name));
        Assert.Empty(value); // the collection Add path was not used
    }

    [Fact]
    public void XmlDistinguishesSingularObjectsFromListsAndDictionaries()
    {
        var elements = CollectionElements.Derive([typeof(Settings)]);

        Assert.False(elements.IsCollectionElement(nameof(Settings.Group)));
        Assert.True(elements.IsCollectionElement(nameof(Settings.Groups)));
        Assert.True(elements.IsCollectionElement(nameof(ObjectCollection.Member)));
        Assert.Equal(CollectionKind.Dictionary, elements.KindOf(nameof(Settings.Lookup)));

        var path = Path.GetTempFileName();

        try
        {
            File.WriteAllText(path, """
                <Settings>
                  <Group name="singular"><Member name="first" /></Group>
                  <Groups name="one"><Member name="second" /></Groups>
                  <Groups name="two" />
                  <Lookup name="entry" />
                </Settings>
                """);
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().Add(new ExtendedXmlConfigurationSource(path)
            {
                Collections = elements
            }).Build();
            var value = StrictConfigurationBinder.Get<Settings>(configuration)!;

            Assert.Equal("singular", value.Group!.Name);
            Assert.Equal("first", Assert.Single(value.Group.Member).Name);
            Assert.Equal(new[] { "one", "two" }, value.Groups.Select(group => group.Name));
            Assert.Equal("second", Assert.Single(value.Groups[0].Member).Name);
            Assert.Equal("entry", value.Lookup["entry"].Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Settings
    {
        public InterfaceCollection? Group { get; set; }
        public List<InterfaceCollection> Groups { get; } = [];
        public Dictionary<string, MemberInfo> Lookup { get; } = [];
    }

    private sealed class MemberInfo
    {
        public required string Name { get; set; }
    }

    private class ObjectCollection : Collection<MemberInfo>
    {
        public required string Name { get; set; }
        public List<MemberInfo> Member { get; } = [];

        protected override void InsertItem(int index, MemberInfo item)
            => throw new InvalidOperationException("The binder must use the typed Member property.");
    }

    [ConfigurationObject]
    private class AttributedCollection : ObjectCollection { }

    private sealed class InheritedCollection : AttributedCollection { }

    [ConfigurationObject]
    private interface IObjectConfiguration { }

    private interface IDerivedObjectConfiguration : IObjectConfiguration { }

    private sealed class InterfaceCollection : ObjectCollection, IObjectConfiguration { }

    private sealed class DerivedInterfaceCollection : ObjectCollection, IDerivedObjectConfiguration { }
}
