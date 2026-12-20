using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <param name="Parameters">The block's Parameters value, or for a report that follows another that report's, as the page holds it now.</param>
public sealed record ReportSourcePreviewRequest(string DataSource, string? Parameters = null);

/// <summary>
/// Turns a block's unpublished source, which may be a table or SQL against a registered connection, into a short-lived report to
/// configure its starting view. Publishing that source needs an AppBlocks administrator, so previewing it does too; a report
/// administrator who is not one may read reports but not choose what they run.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("appblocks")]
[ApiExplorerSettings(GroupName = "AppBlocks")]
public sealed class ReportSourcePreviewController(PublishedReportCatalog definitions, ReportSourcePreviews previews,
    ListOfValuesService? lists = null, SiteTimeZoneStore? zones = null) : ManagementApiControllerBase
{
    [HttpPost("report-preview")]
    [Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
    public async Task<IActionResult> Create(ReportSourcePreviewRequest request)
    {
        Response.Headers.CacheControl = "no-store";
        var errors = new List<string>();
        var key = Guid.NewGuid();
        var selection = request.DataSource?.Trim() ?? "";
        var source = await definitions.ResolveBlockSourceAsync(key, selection, errors);
        // The declarations, their choices and the zone, as a request for the published block gets them.
        IReadOnlyList<ReportParameterDeclaration> declared;
        try { declared = ReportParameterDeclarations.Read(request.Parameters); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        { return Problem("Could not read the report parameters: " + error.Message, statusCode: 422); }
        var parameters = ReportParameterDeclarations.Specs(declared, errors);
        if (parameters is not null && lists is not null && await ReportParameterDeclarations.AddChoicesAsync(declared, parameters, lists,
            new(User, Guid.Empty, key, ""), _ => { }, HttpContext.RequestAborted) is { } problem) errors.Add("Could not load parameter choices: " + problem + ".");
        var report = errors.Count == 0 ? definitions.ReadSourceReport(key, source, selection, errors, parameters: parameters) : null;
        if (report is null) return Problem(string.Join(" ", errors), statusCode: 422);
        if (report.Definition.Parameters is { Count: > 0 }) report.Definition.TimeZone = zones?.SiteTimeZone?.Id;
        return Ok(new { name = previews.Add(report, User) });
    }
}
