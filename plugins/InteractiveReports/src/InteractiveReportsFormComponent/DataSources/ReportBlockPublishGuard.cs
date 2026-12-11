using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Blocks;
using AurorisNet.AppBlocks.Authentication;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

internal sealed class ReportBlockPublishGuard(ApplicationAccessPolicy access, IBackOfficeSecurityAccessor security,
    IContentService contents, IContentTypeService contentTypes) : IBlockPublishGuard
{
    public string? Refusal(IContent page, string propertyAlias, string? culture, IReadOnlyList<BlockValue> draft)
    {
        var reportKey = contentTypes.Get("appReport")?.Key ?? BlockDefinitionKeys.Key("appReport");
        var proposed = ReportSources(draft, reportKey);
        if (proposed.Count == 0) return null;
        var refusal = access.Refusal(security, page, "Only AppBlocks administrators may add or change Interactive Report data sources.");
        if (refusal is null) return null;
        // Umbraco has copied the draft into the notification's published values. Read the live version from storage.
        var live = (contents.GetById(page.Key) ?? page).GetValue(propertyAlias, culture, published: true)?.ToString();
        var before = string.IsNullOrWhiteSpace(live) ? [] : ReportSources(BlockValueSets.Read(live, contentTypes), reportKey);
        return proposed.Any(entry => !before.TryGetValue(entry.Key, out var previous) || previous != entry.Value) ? refusal : null;
    }

    private static Dictionary<Guid, string> ReportSources(IReadOnlyList<BlockValue> sets, Guid reportKey)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var set in sets)
            foreach (var item in set.ContentData)
                if (item.ContentTypeKey == reportKey) result[item.Key] = CanonicalReportSource(BlockValueSets.Text(item, "dataSource"));
        return result;
    }

    private static string CanonicalReportSource(string raw)
    {
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('{')) return trimmed;
        try
        {
            using var json = JsonDocument.Parse(trimmed);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String
                && kind.GetString()?.Trim() == "dataSource"
                && root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String
                && AppBlockValues.DocumentKey(source.GetString()!.Trim()) is { } key)
                return JsonSerializer.Serialize(new { kind = "dataSource", source = AppBlockValues.Udi(key) });
        }
        catch (JsonException) { }
        return trimmed;
    }
}
