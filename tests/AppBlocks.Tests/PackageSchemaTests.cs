using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.FileProviders;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Tabular;

namespace AurorisNet.AppBlocks.Tests;

public sealed class PackageSchemaTests
{
    [Fact]
    public void Package_schema_contains_native_blocks_without_a_page_type_or_template_and_has_unique_definition_keys()
    {
        var files = new ManifestEmbeddedFileProvider(typeof(AppBlocksExtensions).Assembly);
        Assert.Empty(files.GetDirectoryContents("Schema/Templates"));
        var identities = new HashSet<Guid>();
        var types = files.GetDirectoryContents("Schema/ContentTypes").Where(f => !f.IsDirectory).Select(f => {
            using var stream = f.CreateReadStream(); return XElement.Load(stream);
        }).ToArray();
        Assert.DoesNotContain(types, t => (string?)t.Attribute("Alias") == "appBlockPage");
        foreach (var type in types) {
            Assert.True(identities.Add(Guid.Parse(type.Attribute("Key")!.Value)));
            foreach (var key in type.Descendants("GenericProperty").Select(p => p.Element("Key")!).Concat(type.Element("Tabs")!.Elements("Tab").Select(p => p.Element("Key")!)))
                Assert.True(identities.Add(Guid.Parse(key.Value)), "Duplicate schema identity: " + key.Value);
        }
        Assert.Equal("true", types.Single(t => (string?)t.Attribute("Alias") == BlockDefinitionKeys.FormsContainerAlias).Element("Info")!.Element("IsElement")!.Value);
        Assert.DoesNotContain(types, t => (string?)t.Attribute("Alias") == "appReport");
        string[] Properties(string alias) => [.. types.Single(t => (string?)t.Attribute("Alias") == alias).Descendants("GenericProperty").Select(p => p.Element("Alias")!.Value)];
        // Everything the data source engine and the block views read. A site's content sets these, and uSync no longer brings them.
        Assert.Contains("paperReport", Properties("appForm"));
        Assert.Contains("sql", Properties("listOfValues"));
        Assert.Contains("connection", Properties("listOfValues"));
        foreach (var property in new[] { "connection", "source", "keyColumns", "mapping", "rowRestriction", "insertDefaults", "auditColumns", "keySequences", "customStatements", "allowAnonymousWrites" })
            Assert.Contains(property, Properties("sqlDataSource"));
        var source = types.Single(type => (string?)type.Attribute("Alias") == "sqlDataSource")
            .Descendants("GenericProperty").Single(property => property.Element("Alias")!.Value == "source");
        Assert.Equal("64d2fba9-1cb2-490b-9de9-37211a072cf4", source.Element("Definition")!.Value);
        var access = types.Single(type => (string?)type.Attribute("Alias") == "sqlDataSource")
            .Descendants("GenericProperty").Single(property => property.Element("Alias")!.Value == "access");
        Assert.True((bool)access.Element("Mandatory")!);
        Assert.Contains("Select an access value", access.Element("MandatoryMessage")!.Value);
        using (var stream = files.GetFileInfo("Schema/DataTypes/AppBlocksTable.config").CreateReadStream()) {
            var picker = XElement.Load(stream);
            Assert.Equal("Umbraco.TextArea", picker.Element("Info")!.Element("EditorAlias")!.Value);
            Assert.Equal("AppBlocks.TablePicker", picker.Element("Info")!.Element("EditorUIAlias")!.Value);
        }
        // The content blocks of the ContentFormComponents pack. Raw HTML and script stay out of the Forms container's grid: a site offers them by adding them to its own.
        var contentTypes = new AurorisNet.AppBlocks.Setup.PackageDefinitions(typeof(AurorisNet.AppBlocks.ContentFormComponents.ContentFormComponentsExtensions).Assembly).Definitions("ContentTypes").ToArray();
        var grid = files.GetDirectoryContents("Schema/DataTypes").Single(f => f.Name == "ApplicationApplicationBlocks.config");
        using (var gridStream = grid.CreateReadStream())
        {
            var gridConfig = XElement.Load(gridStream).Element("Config")!.Value;
            foreach (var alias in new[] { BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias })
            {
                var type = contentTypes.Single(t => (string?)t.Attribute("Alias") == alias);
                Assert.Equal("true", type.Element("Info")!.Element("IsElement")!.Value);
                Assert.DoesNotContain(type.Attribute("Key")!.Value, gridConfig);
            }
        }
        Assert.DoesNotContain(typeof(AppBlocksExtensions).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("InteractiveReport"));
        Assert.False(files.GetFileInfo("Views/Partials/blockgrid/Components/appReport.cshtml").Exists);
        foreach (var file in files.GetDirectoryContents("Schema/DataTypes").Where(f => !f.IsDirectory)) {
            using var stream = file.CreateReadStream();
            var config = XElement.Load(stream).Element("Config")?.Value;
            if (string.IsNullOrWhiteSpace(config)) continue;
            using var json = JsonDocument.Parse(config);
            Assert.DoesNotContain(BlockDefinitionKeys.Key("appReport").ToString(), config);
        }
    }

    [Fact]
    public void The_tabular_form_type_keeps_its_key_and_its_settings_in_order()
    {
        var key = BlockDefinitionKeys.Key(BlockDefinitionKeys.TabularAlias).ToString();
        Assert.Equal("79343cba-465f-6ee6-08c7-c00efc155c40", key);
        var type = new AurorisNet.AppBlocks.Setup.PackageDefinitions(typeof(AurorisNet.AppBlocks.AppBlocksExtensions).Assembly).Definitions("ContentTypes").Single(definition => definition.Attribute("Alias")!.Value == BlockDefinitionKeys.TabularAlias);
        Assert.Equal(key, type.Attribute("Key")!.Value);
        Assert.Equal(BlockDefinitionKeys.TabularAlias, type.Attribute("Alias")!.Value);
        var properties = type.Element("GenericProperties")!.Elements("GenericProperty").Where(p => (string?)p.Element("Tab")!.Attribute("Alias") != "blockConditions").ToArray();
        var aliases = properties.Select(p => p.Element("Alias")!.Value).ToArray();
        Assert.Equal(new[] { TabularBlock.HeadingAlias, TabularBlock.HelpAlias, TabularBlock.DataSourceAlias, TabularBlock.LinkFieldAlias, TabularBlock.FieldsAlias,
            TabularBlock.OwnerResourceAlias, TabularBlock.OwnerKeyAlias, TabularBlock.HideAddAlias, TabularBlock.HideEditAlias, TabularBlock.HideDeleteAlias,
            TabularBlock.ReadOnlyAlias, TabularBlock.MaxRowsAlias, TabularBlock.EmptyMessageAlias, TabularBlock.AddLabelAlias, TabularBlock.SaveLabelAlias }, aliases);
        // The backoffice lists them in this order too.
        Assert.Equal(Enumerable.Range(0, aliases.Length), properties.Select(p => (int)p.Element("SortOrder")!));
    }
}
