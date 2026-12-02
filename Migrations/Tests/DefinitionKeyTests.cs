using System.Runtime.CompilerServices;
using System.Xml.Linq;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DefinitionKeyTests
{
    private static string DirectoryOfTest([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Theory]
    [InlineData("1.0.0-Base")]
    [InlineData("1.0.0-Current")]
    public void Definition_keys_follow_the_permanent_seed_or_match_their_historical_exception(string snapshot)
    {
        Assert.Equal(Guid.Parse("259a78cc-393e-3fef-881d-219c597f14a6"), BlockDefinitionKeys.Key("appText"));
        var exceptions = File.ReadAllLines(Path.Combine(DirectoryOfTest(), "legacy-definition-keys.tsv")).ToHashSet();
        var root = Path.Combine(DirectoryOfTest(), "..", snapshot);
        foreach (var file in Directory.EnumerateFiles(root, "*.config", SearchOption.AllDirectories))
        {
            var xml = XElement.Load(file);
            if (xml.Name.LocalName is not ("DataType" or "ContentType")) continue;
            var alias = (string)xml.Attribute("Alias")!;
            Check(xml.Name.LocalName, alias, (Guid)xml.Attribute("Key")!);
            foreach (var property in xml.Descendants("GenericProperty"))
                Check("Property", $"{alias}:{(string?)property.Element("Alias")}", (Guid)property.Element("Key")!);
        }
        Assert.Empty(exceptions);
        void Check(string kind, string name, Guid key)
        {
            if (!exceptions.Remove($"{kind}\t{name}\t{key}")) Assert.Equal(BlockDefinitionKeys.Key(name), key);
        }
    }

    [Fact]
    public void Field_reference_lists_each_installed_setting()
    {
        var root = Path.GetFullPath(Path.Combine(DirectoryOfTest(), "../.."));
        var guide = File.ReadAllText(Path.Combine(root, "docs/fields.md")).Split("## ");
        var types = Path.Combine(root, "Migrations/1.0.0-Current/AppBlocks/Schema/ContentTypes");
        foreach (var alias in new[] { "appText", "appTextArea", "appNumber", "appDate", "appCheckbox", "appSelect" })
        {
            var section = Assert.Single(guide, s => s.Split('\n')[0].Contains("(`" + alias + "`)"));
            var definition = Directory.EnumerateFiles(types, "*.config").Select(XElement.Load).Single(x => (string?)x.Attribute("Alias") == alias);
            var rows = section.Split('\n').Where(line => line.StartsWith("| ") && line.Contains("`")).ToArray();
            var properties = definition.Descendants("GenericProperty").ToArray();
            Assert.Equal(properties.Length, rows.Length);
            foreach (var property in properties)
                Assert.Contains(rows, row => row.StartsWith($"| {property.Element("Name")!.Value} | `{property.Element("Alias")!.Value}` |"));
        }
    }
}
