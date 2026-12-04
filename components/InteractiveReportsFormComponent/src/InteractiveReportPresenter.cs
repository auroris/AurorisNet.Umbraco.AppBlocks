using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.InteractiveReports;

internal sealed record InteractiveReportView(ReportWidget? Report);
internal sealed record ReportWidget(string Name, string Title, string Api, string Download, int? PageSize, string? Controls, string? EmptyMessage,
    string PanelAnchors, string? ParentParameter, string StateKey, string? PrintUrl, string? KeyColumn, string KeyParameter, bool Anonymous, string? SetupNote);

internal sealed class InteractiveReportPresenter(IVariationContextAccessor variation, IConfiguration configuration, PublishedReportCatalog catalog,
    IReportAccessPolicy access, AppPageAssets assets, AppBlocksText text, IAppDocumentLinks? documents = null, SavedViewStore? savedViews = null)
{
    public async Task<InteractiveReportView> PrepareAsync(AppBlockView view, HttpContext http)
    {
        var path = http.Request.PathBase;
        assets.AddStylesheet(path + "/App_Plugins/ApplicationBlocks/report.css");
        assets.AddStylesheet(path + "/App_Plugins/ApplicationBlocks/report-print.css");
        assets.AddModule(path + "/App_Plugins/ApplicationBlocks/reports.js");
        if (!view.Admitted) return new(null);
        var block = view.Block.Content;
        var name = ReportBlocks.Name(view.Page.Key, view.Block.ContentKey);
        var culture = variation.VariationContext?.Culture;
        var query = view.CultureQuery(variation);
        var pageCulture = query.Length > 0 ? culture : null;
        if (view.Anonymous)
        {
            var selection = block.Value<string>("dataSource", culture: pageCulture) ?? "";
            var source = await catalog.ResolveBlockSourceAsync(block.Key, selection, new List<string>());
            if (source is null || catalog.RequiresSignedInReader(source) || !await access.AuthorizeAsync(new InteractiveReportAuthorizationRequest {
                User = http.User, Action = InteractiveReportAction.ViewReport, RequestServices = http.RequestServices,
                Resource = new() { ReportName = name },
            }, http.RequestAborted)) return new(null);
        }
        string? Property(string alias) => block.Value<string>(alias) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
        var print = !view.Anonymous && block.Value<IPublishedContent>("paperReport") is { } paper ? documents?.Url(paper.Key, path) : null;
        var savedViewsOff = view.MemberId is not null && savedViews is not null && !await savedViews.ReadyAsync(http.RequestAborted);
        var relationship = ReportBlocks.TargetRelationship(block, view.Page, culture);
        return new(new ReportWidget(name, Property("heading") ?? text["reportTitle", "Report"],
            path.ToString() + InteractiveReportsSite.ReportsRouteFor(configuration) + query,
            path.ToString() + InteractiveReportsSite.DownloadRouteFor(configuration) + query,
            block.Value<int?>("pageSize") is > 0 and var size ? size : null, Property("controls"), block.Value<string>("emptyMessage"),
            ReportBlocks.LocalPanelAnchors(block, view.Page, pageCulture), relationship?.ParentPage?.Key == view.Page.Key ? relationship.ParentParameter : null,
            $"{view.MemberId}:{name}:{culture}", print, Property("keyColumn"), Property("keyParameter") ?? "id", view.Anonymous,
            savedViewsOff ? path + SavedViewsSetupNote.RouteFor(configuration) : null));
    }
}
