using System.Text.Json.Nodes;
using System.Xml.Linq;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;

namespace AurorisNet.AppBlocks.Setup;

public sealed partial class SchemaInstaller
{
    private async Task<bool> DataMatchesAsync(XElement definition, IDataType live)
    {
        var (editor, storage, configuration) = Editor(definition, editors, serializer);
        var name = Name(definition);
        if (live.Name != name || live.EditorAlias != editor.Alias || live.DatabaseType != storage ||
            live.EditorUiAlias != (string?)definition.Attribute("EditorUiAlias")) return false;
        var folder = await FindFolderAsync(dataFolders, Folder(definition));
        if (folder is null && Folder(definition).Length != 0 || live.ParentId != (folder?.Id ?? Constants.System.Root)) return false;

        var settings = editor.GetConfigurationEditor();
        var wanted = JsonNode.Parse(settings.ToDatabase(configuration, serializer));
        if (wanted is JsonObject blocks && editor.Alias is (Constants.PropertyEditors.Aliases.BlockGrid or Constants.PropertyEditors.Aliases.BlockList))
        {
            allowances.ConfigureExpected(blocks, live.Key, name, editor.Alias == Constants.PropertyEditors.Aliases.BlockGrid);
            wanted = JsonNode.Parse(settings.ToDatabase(settings.FromDatabase(blocks.ToJsonString(), serializer), serializer));
        }
        return JsonNode.DeepEquals(wanted, JsonNode.Parse(settings.ToDatabase(live.ConfigurationData, serializer)));
    }

    private async Task<bool> ContentMatchesAsync(XElement definition, IContentType live)
    {
        var path = Folder(definition);
        var folder = await FindFolderAsync(contentFolders, path);
        if (folder is null && path.Length != 0) return false;
        var expected = await ExpectedContentTypeAsync(live, definition, folder?.Id ?? Constants.System.Root, new Change());
        return ContentMatches(live, expected);
    }

    private bool ContentMatches(IContentType live, IContentType expected)
    {
        // Umbraco's package XML omits history cleanup and represents null and empty text interchangeably on import.
        var current = live.HistoryCleanup;
        var wanted = expected.HistoryCleanup;
        return live.ParentId == expected.ParentId && live.ListView == expected.ListView
            && (current?.PreventCleanup ?? false) == (wanted?.PreventCleanup ?? false)
            && current?.KeepAllVersionsNewerThanDays == wanted?.KeepAllVersionsNewerThanDays
            && current?.KeepLatestVersionPerDayForDays == wanted?.KeepLatestVersionPerDayForDays
            && Children(live).SequenceEqual(Children(expected))
            && XNode.DeepEquals(Export(live), Export(expected));

        static IEnumerable<(Guid, int)> Children(IContentType type) =>
            (type.AllowedContentTypes ?? []).OrderBy(child => child.SortOrder).ThenBy(child => child.Key).Select(child => (child.Key, child.SortOrder));

        XElement Export(IContentType type)
        {
            var exported = xml.Serialize(type);
            // The package serializer emits children in enumeration order and omits their sort orders.
            exported.Element("Structure")?.Remove();
            foreach (var leaf in exported.Descendants().Where(e => !e.HasElements && e.Value.Length == 0)) leaf.RemoveNodes();
            return exported;
        }
    }

    private List<ContentTypeSort> AllowedChildren(XElement definition)
    {
        var allowed = new List<ContentTypeSort>();
        foreach (var child in definition.Element("Structure")!.Elements("DocumentType").OrderBy(child => (int)child.Attribute("SortOrder")!))
        {
            var target = contentTypes.Get((Guid)child.Attribute("Key")!) ?? contentTypes.Get(child.Value.Trim());
            if (target is null && (bool?)child.Attribute("Optional") == true) continue;
            if (target is null) throw new InvalidOperationException($"AppBlocks content type '{PackageDefinitions.Alias(definition)}' requires missing child type '{child.Value}'.");
            allowed.Add(new ContentTypeSort(target.Key, allowed.Count, target.Alias));
        }
        return allowed;
    }
}
