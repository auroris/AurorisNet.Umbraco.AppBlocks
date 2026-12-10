using System.Text.Json;
using System.Xml.Linq;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.Tests;

public sealed class BlockPreviewTests
{
    [Fact]
    public void Published_alias_constants_match_owned_content_types()
    {
        var aliases = ReleaseCheck.DefinitionFiles("ContentTypes").Select(file => PackageDefinitions.Alias(XElement.Load(file)));
        var catalog = typeof(AppBlocksAliases).GetFields().Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);
        Assert.Empty(catalog.Except(aliases, StringComparer.Ordinal));
    }

    [Fact]
    public void Every_block_has_a_registered_preview_or_an_Umbraco_card()
    {
        var files = ReleaseCheck.DefinitionFiles("ContentTypes").ToArray();
        var settings = ReleaseCheck.DefinitionFiles("DataTypes").Select(XElement.Load)
            .Select(type => type.Attribute("Configuration")?.Value)
            .Where(config => !string.IsNullOrWhiteSpace(config))
            .SelectMany(config => JsonDocument.Parse(config!).RootElement.TryGetProperty("blocks", out var blocks) ? blocks.EnumerateArray().ToArray() : [])
            .Where(block => block.TryGetProperty("settingsElementTypeKey", out var key) && key.ValueKind == JsonValueKind.String)
            .Select(block => block.GetProperty("settingsElementTypeKey").GetGuid())
            .ToHashSet();
        // Items of a block list that Umbraco draws as labelled cards.
        string[] conditions = ["appFieldCondition", "appFieldRule", "appSecurityCondition", "appReadOnlyCondition", "appVisibilityCondition", "appReportParameter"];
        string[] nativeCards = ["appFullWidth", "appFormFullWidth", "appThreeColumns", "appFormThreeColumns"];
        var blocks = files.Select(XElement.Load)
            .Where(type => (bool?)type.Element("Info")?.Element("IsElement") == true && !settings.Contains(PackageDefinitions.Key(type)))
            .Select(PackageDefinitions.Alias).Except(conditions).Except(nativeCards);

        var projects = files.Select(file => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../.."))).Distinct();
        var manifests = projects.Select(project => Path.Combine(project, "wwwroot", "App_Plugins")).Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "umbraco-package.json", SearchOption.AllDirectories));
        var previews = new HashSet<string>();
        foreach (var file in manifests)
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(file));
            if (!manifest.RootElement.TryGetProperty("extensions", out var extensions)) continue;
            foreach (var extension in extensions.EnumerateArray())
                if (extension.GetProperty("type").GetString() == "blockEditorCustomView")
                    previews.Add(extension.GetProperty("forContentTypeAlias").GetString()!);
        }

        Assert.NotEmpty(previews);
        Assert.Equal(blocks.Order(StringComparer.Ordinal), previews.Order(StringComparer.Ordinal));
    }
}
