using System.Text.Json;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Definitions;
using InteractiveReport.Core.Model;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.InteractiveReports.Blocks;

/// <summary>Retains normal configured reports and resolves published block instances on demand.</summary>
public sealed class ConfiguredReportStore(IReportDefinitionStore value) { public IReportDefinitionStore Value { get; } = value; }

public sealed class AppReportDefinitionStore(ConfiguredReportStore configured, ReportDefinitionCompiler compiler, PublishedReportCatalog catalog,
    DataSourceReportBindings bindings, ConnectionCatalog? managed = null, ReportSourcePreviews? previews = null,
    IHttpContextAccessor? http = null, SavedViewStore? savedViews = null, IReportBlockSource? blocks = null, SiteTimeZoneStore? zones = null)
    : IReportDefinitionStore, IReportDefinitionAuthorizationStore
{
    private bool CallerIsAnonymous => http?.HttpContext is { } context && context.User.Identity?.IsAuthenticated != true;

    public async ValueTask<ReportDefinitionAuthorization?> FindAuthorization(string name, CancellationToken ct = default)
    {
        // A preview runs a source only an AppBlocks administrator may choose, so reading it asks the same of its owner, now.
        if (name.StartsWith(ReportSourcePreviews.Prefix, StringComparison.Ordinal))
            return previews?.Find(name, http?.HttpContext?.User) is null ? null
                : new(name, new ReportAuthorization { Policy = AppBlocksAuthorization.AdministratorPolicy });
        if (AppBlockContent.ParseBlockName(name, out _, out _))
            return blocks is null ? null : await blocks.FindAuthorization(name, ct);
        await catalog.LoadAsync();
        if (catalog.IsUnavailableReport(name)) return null;
        if (catalog.ReportNodes.TryGetValue(name, out var node)) return new(node.Alias, node.Definition.Authorization);
        return configured.Value is IReportDefinitionAuthorizationStore authorization
            ? await authorization.FindAuthorization(name, ct)
            : await configured.Value.Find(name, ct) is { } normal ? new(normal.Name, normal.Authorization) : null;
    }

    /// <summary>
    /// A report's definition, without saving among its features while the saved-view table cannot be used, or for an anonymous
    /// visitor to a block, whose saved views would have no owner. The engine's own administration listing keeps its answer.
    /// </summary>
    public async ValueTask<ReportDefinition?> Find(string name, CancellationToken ct = default)
    {
        var (definition, shared) = await FindDefinition(name, ct);
        if (definition is null) return null;
        // The administration listing queries the saved-view table directly, before any ordinary report
        // has needed the store. Give an empty site's store the same opportunity to initialize it.
        if (name.Equals("__saved-reports", StringComparison.OrdinalIgnoreCase) && savedViews is not null)
            await savedViews.ReadyAsync(ct);
        if (CallerIsAnonymous && AppBlockContent.ParseBlockName(name, out _, out _)
            || savedViews is not null && !name.StartsWith("__", StringComparison.Ordinal) && !await savedViews.ReadyAsync(ct))
        {
            // A configured report can be the store's own instance, which every request reads: this request's answer is a copy.
            if (shared) definition = Copy(definition);
            definition.Features = ReportFeatures.Resolve(definition).Where(feature => feature != ReportFeatures.SavedReports).ToList();
        }
        return definition;
    }

    /// <summary>The definition, and whether it may be an instance other requests read too, which this request must not change.</summary>
    private async ValueTask<(ReportDefinition? Definition, bool Shared)> FindDefinition(string name, CancellationToken ct)
    {
        if (name.StartsWith(ReportSourcePreviews.Prefix, StringComparison.Ordinal))
        {
            if (previews?.Find(name, http?.HttpContext?.User) is not { DataSource: { } previewSource } preview) return (null, false);
            var definition = Copy(preview.Definition);
            await bindings.BindAsync(definition, previewSource, ct);
            definition.SourceName = name;
            definition.Authorization = new ReportAuthorization { Policy = AppBlocksAuthorization.AdministratorPolicy };
            return (compiler.CompileManaged(name, definition, managed), false);
        }
        if (AppBlockContent.ParseBlockName(name, out _, out _))
            return (blocks is null ? null : await blocks.Find(name, ct), false);
        await catalog.LoadAsync();
        if (catalog.IsUnavailableReport(name)) return (null, false);
        if (!catalog.ReportNodes.TryGetValue(name, out var node)) return (await configured.Value.Find(name, ct), true);
        var published = Copy(node.Definition);
        // Read on each request, so a change on Settings → AppBlocks → Time zone applies at once.
        if (published.Parameters is { Count: > 0 }) published.TimeZone = zones?.SiteTimeZone?.Id;
        if (node.DataSource is { } nodeSource) await bindings.BindAsync(published, nodeSource, ct);
        return (compiler.CompileManaged(node.Alias, published, managed), false);
    }

    private static ReportDefinition Copy(ReportDefinition source) => JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(source, IrJson.Options), IrJson.Options)!;
}
