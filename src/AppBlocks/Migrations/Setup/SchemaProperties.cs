using System.Xml.Linq;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>
/// Builds properties and groups for newly installed definitions from their schema files.
/// </summary>
public sealed class SchemaProperties(IDataTypeService dataTypes, IShortStringHelper strings)
{
    internal async Task<PropertyType> PropertyAsync(string typeAlias, XElement property)
    {
        var dataTypeKey = Guid.Parse(Value(property, "Definition"));
        var dataType = await dataTypes.GetAsync(dataTypeKey)
            ?? throw new InvalidOperationException($"AppBlocks property '{typeAlias}.{Value(property, "Alias")}' requires missing data type '{dataTypeKey}'.");
        return new PropertyType(strings, dataType)
        {
            Key = Guid.Parse(Value(property, "Key")),
            Alias = Value(property, "Alias"),
            Name = Value(property, "Name"),
            Description = Value(property, "Description"),
            SortOrder = (int)property.Element("SortOrder")!,
            Mandatory = (bool)property.Element("Mandatory")!,
            MandatoryMessage = Value(property, "MandatoryMessage"),
            ValidationRegExp = Value(property, "Validation"),
            ValidationRegExpMessage = Value(property, "ValidationRegExpMessage"),
            LabelOnTop = (bool)property.Element("LabelOnTop")!,
            Variations = Enum.Parse<ContentVariation>(Value(property, "Variations")),
        };
    }

    internal static void Add(IContentType type, PropertyType property, string? group)
    {
        if (string.IsNullOrEmpty(group)) type.AddPropertyType(property);
        else type.AddPropertyType(property, group);
    }

    internal static PropertyGroup Group(XElement tab) => new(true)
    {
        Key = Guid.Parse(Value(tab, "Key")),
        Name = Value(tab, "Caption"),
        Alias = Value(tab, "Alias"),
        Type = Enum.Parse<PropertyGroupType>(Value(tab, "Type")),
        SortOrder = (int)tab.Element("SortOrder")!,
    };

    /// <summary>
    /// The sort order each property of a definition is saved with, by alias: the file's own, except in a tab where two properties share
    /// one. Umbraco renumbers such properties each time it reads the type, so a definition saved with the file's numbers never matched it
    /// and was saved again at every start. There they are numbered in the file's order instead, each after the one before it.
    /// </summary>
    internal static IReadOnlyDictionary<string, int> SortOrders(XElement definition)
    {
        var orders = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tab in Tabs(definition))
        {
            var properties = tab.OrderBy(Order).ToArray(); // Stable, so equal numbers keep the file's order.
            var shared = properties.DistinctBy(Order).Count() < properties.Length;
            var last = int.MinValue;
            foreach (var property in properties)
            {
                last = shared && last != int.MinValue ? Math.Max(last + 1, Order(property)) : Order(property);
                orders[Value(property, "Alias")] = last;
            }
        }
        return orders;
    }

    /// <summary>What to correct in a definition's sort orders, one line for each number that properties of one tab share.</summary>
    internal static IEnumerable<string> SortOrderProblems(XElement definition) =>
        from tab in Tabs(definition)
        from shared in tab.GroupBy(Order)
        where shared.Count() > 1
        select $"The properties {string.Join(", ", shared.Select(property => Value(property, "Alias")))} of '{PackageDefinitions.Alias(definition)}' share sort order {shared.Key}"
            + $"{(tab.Key.Length == 0 ? "" : $" on the tab '{tab.Key}'")}. Give each its own, such as 0, 1 and 2, in the order the editor should show them.";

    private static IEnumerable<IGrouping<string, XElement>> Tabs(XElement definition) =>
        (definition.Element("GenericProperties")?.Elements("GenericProperty") ?? []).GroupBy(property => (string?)property.Element("Tab")?.Attribute("Alias") ?? "", StringComparer.Ordinal);
    private static int Order(XElement property) => (int)property.Element("SortOrder")!;

    internal static string Value(XElement element, string name) => element.Element(name)?.Value.Trim() ?? "";
}
