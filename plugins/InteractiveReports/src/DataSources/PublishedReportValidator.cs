using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Blocks;
using AurorisNet.AppBlocks.Authentication;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

public sealed class PublishedReportValidator(PublishedReportCatalog catalog, IBackOfficeSecurityAccessor? security = null, ApplicationAccessPolicy? access = null)
    : INotificationAsyncHandler<ContentPublishingNotification>
{
    public async Task HandleAsync(ContentPublishingNotification notification, CancellationToken cancellationToken)
    {
        var nodes = notification.PublishedEntities.Where(n => n.ContentType.Alias == PublishedReportCatalog.ReportAlias).ToArray();
        if (nodes.Length == 0) return;
        if (nodes.Select(node => access.Refusal(security, node, "Only AppBlocks administrators may publish report definitions.")).FirstOrDefault(r => r is not null) is { } refusal)
        {
            notification.CancelOperation(new EventMessage("Report definition", refusal, EventMessageType.Error));
            return;
        }
        await catalog.LoadAsync();
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            var errors = new List<string>();
            if (catalog.ReadReport(node.Key, node.Name ?? "Report", alias => node.GetValue(alias), errors) is { } report
                && catalog.ReportOwner(report.Alias) is { } owner && owner != node.Key)
                errors.Add("Another published report already uses this alias.");
            if (!aliases.Add((node.GetValue("alias")?.ToString() ?? "").Trim())) errors.Add("Two reports in this publish operation have the same alias.");
            if (errors.Count > 0) notification.CancelOperation(new EventMessage("Report definition", node.Name + ": " + string.Join(" ", errors), EventMessageType.Error));
        }
    }
}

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
