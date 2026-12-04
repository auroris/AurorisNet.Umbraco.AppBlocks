using System.Xml.Linq;
using AurorisNet.AppBlocks.Setup;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Testing;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DefinitionKeyTests
{
    [Fact]
    public void Definition_keys_follow_the_permanent_seed_or_match_their_historical_exception()
    {
        Assert.Equal(Guid.Parse("259a78cc-393e-3fef-881d-219c597f14a6"), BlockDefinitionKeys.Key("appText"));
        var migrations = ReleaseCheck.FindMigrations();
        var lines = File.ReadAllLines(Path.Combine(migrations, "Tests", "legacy-definition-keys.tsv"));
        Assert.InRange(lines.Length, 0, 309);
        var exceptions = lines.ToHashSet();
        foreach (var file in ReleaseCheck.DefinitionFiles("ContentTypes").Concat(ReleaseCheck.DefinitionFiles("DataTypes")))
        {
            var xml = XElement.Load(file);
            var alias = PackageDefinitions.Alias(xml);
            Check(xml.Name == "DocumentType" ? "ContentType" : "DataType", alias, PackageDefinitions.Key(xml));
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
        var migrations = ReleaseCheck.FindMigrations();
        var guide = File.ReadAllText(Path.Combine(migrations, "../docs/fields.md")).Split("## ");
        var types = ReleaseCheck.DefinitionFiles("ContentTypes").Select(XElement.Load).ToArray();
        foreach (var alias in new[] { "appText", "appTextArea", "appNumber", "appDate", "appCheckbox", "appSelect" })
        {
            var section = Assert.Single(guide, s => s.Split('\n')[0].Contains("(`" + alias + "`)"));
            var definition = types.Single(x => PackageDefinitions.Alias(x) == alias);
            var rows = section.Split('\n').Where(line => line.StartsWith("| ") && line.Contains("`")).ToArray();
            var properties = definition.Descendants("GenericProperty").ToArray();
            Assert.Equal(properties.Length, rows.Length);
            foreach (var property in properties)
                Assert.Contains(rows, row => row.StartsWith($"| {property.Element("Name")!.Value} | `{property.Element("Alias")!.Value}` |"));
        }
    }
}
