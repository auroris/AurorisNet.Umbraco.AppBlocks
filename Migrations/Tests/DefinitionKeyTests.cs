using System.Xml.Linq;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Testing;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DefinitionKeyTests
{
    [Theory]
    [InlineData("*-Base")]
    [InlineData("*-Current")]
    public void Definition_keys_follow_the_permanent_seed_or_match_their_historical_exception(string pattern)
    {
        Assert.Equal(Guid.Parse("259a78cc-393e-3fef-881d-219c597f14a6"), BlockDefinitionKeys.Key("appText"));
        var migrations = ReleaseCheck.FindMigrations();
        var lines = File.ReadAllLines(Path.Combine(migrations, "Tests", "legacy-definition-keys.tsv"));
        Assert.InRange(lines.Length, 0, 309);
        var exceptions = lines.ToHashSet();
        var root = Assert.Single(Directory.GetDirectories(migrations, pattern));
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
        var migrations = ReleaseCheck.FindMigrations();
        var guide = File.ReadAllText(Path.Combine(migrations, "../docs/fields.md")).Split("## ");
        var current = Assert.Single(Directory.GetDirectories(migrations, "*-Current"));
        // The field blocks are defined by the field packs; every package's element types are searched.
        var types = Directory.GetDirectories(current).Select(package => Path.Combine(package, "Schema", "ContentTypes")).Where(Directory.Exists).ToArray();
        foreach (var alias in new[] { "appText", "appTextArea", "appNumber", "appDate", "appCheckbox", "appSelect" })
        {
            var section = Assert.Single(guide, s => s.Split('\n')[0].Contains("(`" + alias + "`)"));
            var definition = types.SelectMany(directory => Directory.EnumerateFiles(directory, "*.config")).Select(XElement.Load).Single(x => (string?)x.Attribute("Alias") == alias);
            var rows = section.Split('\n').Where(line => line.StartsWith("| ") && line.Contains("`")).ToArray();
            var properties = definition.Descendants("GenericProperty").ToArray();
            Assert.Equal(properties.Length, rows.Length);
            foreach (var property in properties)
                Assert.Contains(rows, row => row.StartsWith($"| {property.Element("Name")!.Value} | `{property.Element("Alias")!.Value}` |"));
        }
    }
}
