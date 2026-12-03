using System.Text.Json.Nodes;
using System.Text.Json;
using System.Xml.Linq;
using AurorisNet.AppBlocks.Forms.Authoring;
using Microsoft.Extensions.FileProviders;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Tests;

public sealed class NativeBlocksTests
{
    [Fact]
    public void AppBlockValues_supports_custom_elements_settings_returnWithKey_and_BlockList_json()
    {
        var customType = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var customSettingsType = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var pageKey = Guid.Parse("33333333-3333-3333-3333-333333333333");

        Assert.Equal(BlockDefinitionKeys.Key("block:hero"), AppBlockValues.BlockKey("hero"));
        Assert.Equal("umb://document/33333333333333333333333333333333", AppBlockValues.Udi(pageKey));
        Assert.Equal("umb://media/33333333333333333333333333333333", AppBlockValues.Udi(pageKey, "media"));

        var grid = new AppBlockValues();
        var custom = grid.Add(customType, new { title = "Notice" }, id: "notice.1", columnSpan: 6,
            settingsElementTypeKey: customSettingsType, settings: new { theme = "dark" }, alias: "customNotice");
        var region = grid.Add(BlockDefinitionKeys.RegionAlias, new { heading = "Section" }, id: "region.1", settings: new { surface = "tinted" });
        var form = grid.Form("orders", [grid.Field("appText", "title", id: "orders.title")],
            returnPage: pageKey, id: "orders.form", returnWithKey: true);
        grid.Place(custom, region, form);

        var parsed = JsonNode.Parse(grid.ToJson())!.AsObject();
        var layout = parsed["layout"]!["Umbraco.BlockGrid"]!.AsArray();
        Assert.Equal(3, layout.Count);
        Assert.Equal(custom.Key.ToString(), layout[0]!["contentKey"]!.GetValue<string>());
        Assert.Equal(6, layout[0]!["columnSpan"]!.GetValue<int>());
        Assert.NotNull(custom.SettingsKey);
        Assert.Equal(custom.SettingsKey.ToString(), layout[0]!["settingsKey"]!.GetValue<string>());

        var settingsByKey = parsed["settingsData"]!.AsArray().ToDictionary(n => n!["key"]!.GetValue<string>(), n => n!);
        var customSettingsValues = settingsByKey[custom.SettingsKey!.Value.ToString()]["values"]!.AsArray();
        Assert.Equal("dark", customSettingsValues.Single(v => v!["alias"]!.GetValue<string>() == "theme")!["value"]!.GetValue<string>());
        var regionSettingsValues = settingsByKey[region.SettingsKey!.Value.ToString()]["values"]!.AsArray();
        Assert.Equal("tinted", regionSettingsValues.Single(v => v!["alias"]!.GetValue<string>() == "surface")!["value"]!.GetValue<string>());

        var formContent = parsed["contentData"]!.AsArray().Single(n => n!["key"]!.GetValue<string>() == form.Key.ToString())!;
        var formInterface = formContent["values"]!.AsArray().Single(v => v!["alias"]!.GetValue<string>() == "formInterface")!["value"]!["contentData"]![0]!["values"]!.AsArray();
        Assert.True(formInterface.Single(v => v!["alias"]!.GetValue<string>() == "returnWithKey")!["value"]!.GetValue<bool>());

        var listJson = AppBlockValues.BlockList(list => list.Place(list.Add(customType, new { title = "List item" }, id: "item.1")));
        var listDoc = JsonNode.Parse(listJson)!.AsObject();
        var listLayout = listDoc["layout"]!["Umbraco.BlockList"]!.AsArray();
        Assert.Single(listLayout);
        Assert.Equal(AppBlockValues.BlockKey("item.1").ToString(), listLayout[0]!["contentKey"]!.GetValue<string>());
        Assert.Null(listLayout[0]!["areas"]);
    }

    [Theory]
    [InlineData("Umbraco.BlockList")]
    [InlineData("Umbraco.BlockGrid")]
    [InlineData("Umbraco.SingleBlock")]
    public void Discovery_finds_forms_inside_a_native_container_and_ignores_text_that_looks_like_blocks(string editor)
    {
        var form = Guid.NewGuid(); var field = Guid.NewGuid(); var container = Guid.NewGuid();
        var nested = new {
            layout = new Dictionary<string, object> { ["Umbraco.BlockGrid"] = new[] { new { contentKey = form, areas = new[] { new { items = new[] { new { contentKey = field } } } } } } },
            contentData = new object[] {
                new { key = form, contentTypeKey = BlockDefinitionKeys.Key("appForm"), values = Array.Empty<object>() },
                new { key = field, contentTypeKey = BlockDefinitionKeys.Key("appCheckbox"), values = new[] { new { alias = "field", value = "approved" } } },
            },
        };
        var json = JsonSerializer.Serialize(new {
            layout = new Dictionary<string, object> { [editor] = new[] { new { contentKey = container } } },
            contentData = new object[] {
                new { key = container, contentTypeKey = BlockDefinitionKeys.Key(BlockDefinitionKeys.FormsContainerAlias), values = new[] { new { alias = "forms", value = nested } } },
                new { key = Guid.NewGuid(), contentTypeKey = Guid.NewGuid(), values = new[] { new { alias = "text", value = JsonSerializer.Serialize(nested) } } },
            },
        });
        var discovered = Assert.Single(FormInventory.Parse(Guid.NewGuid(), "Ordinary article", false, null, json));
        Assert.Equal(form, discovered.FormKey);
        Assert.Equal("checkbox", Assert.Single(discovered.Fields).Kind);
        Assert.Equal("approved", discovered.Fields[0].Key);
    }

    [Fact]
    public void A_native_block_keeps_its_page_out_of_caches_only_when_it_or_something_inside_it_is_interactive()
    {
        static BlockGridItem Block(string alias, params BlockGridItem[] children)
        {
            var type = TestStubs.Stub<IPublishedContentType>((method, _) => method.Name switch {
                "get_Alias" => alias, "get_PropertyTypes" => Array.Empty<IPublishedPropertyType>(), _ => throw new NotImplementedException(method.Name),
            });
            var element = TestStubs.Stub<IPublishedElement>((method, _) => method.Name switch {
                "get_ContentType" => type, "GetProperty" => null, _ => throw new NotImplementedException(method.Name),
            });
            return new(Guid.NewGuid(), element, null, null) { Areas = children.Length == 0 ? [] : [new BlockGridArea(children, "content", 1, 12)] };
        }
        IAppBlockPlugin[] plugins = [new Plugin("publicList", variesByData: true), new Plugin("banner", variesByData: false)];
        Assert.False(AppBlockContent.IsInteractive([Block(BlockDefinitionKeys.FormsContainerAlias, Block(BlockDefinitionKeys.RichTextAlias))], plugins));
        Assert.True(AppBlockContent.IsInteractive([Block(BlockDefinitionKeys.FormsContainerAlias, Block(BlockDefinitionKeys.RegionAlias, Block("appForm")))], plugins));
        Assert.True(AppBlockContent.IsInteractive([Block(BlockDefinitionKeys.TabularAlias)], plugins));
        Assert.True(AppBlockContent.IsInteractive([Block(BlockDefinitionKeys.FormsContainerAlias, Block("publicList"))], plugins));
        Assert.False(AppBlockContent.IsInteractive([Block(BlockDefinitionKeys.FormsContainerAlias, Block("banner"))], plugins));
    }

    private sealed class Plugin(string alias, bool variesByData) : IAppBlockPlugin
    {
        public string Alias => alias;
        public string ViewPath => alias + ".cshtml";
        public bool RequiresUser => false;
        public bool VariesByData => variesByData;
        public void Validate(JsonElement block, List<string> errors) { }
    }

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
        // The content blocks Block.cshtml renders. Raw HTML and script stay out of the Forms container's grid: a site offers them by adding them to its own.
        var grid = files.GetDirectoryContents("Schema/DataTypes").Single(f => f.Name == "ApplicationApplicationBlocks.config");
        using (var gridStream = grid.CreateReadStream())
        {
            var gridConfig = XElement.Load(gridStream).Element("Config")!.Value;
            foreach (var alias in new[] { BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias })
            {
                var type = types.Single(t => (string?)t.Attribute("Alias") == alias);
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
}
