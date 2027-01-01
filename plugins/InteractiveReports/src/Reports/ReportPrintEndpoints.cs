using AurorisNet.AppBlocks.Blocks;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.DocumentOutput;
using InteractiveReport.AspNetCore;
using InteractiveReport.Client.FileDownload;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

internal static class ReportPrintEndpoints
{
    /// <summary>
    /// The paper sizes the Print dialog offers, in order, the first chosen to start with: names from <see cref="DocumentPageSize.Names"/>.
    /// A4, Letter and Legal when the setting names none of them. A print request may still name any of those papers.
    /// </summary>
    internal const string PaperSizesSetting = "AppBlocks:InteractiveReports:PaperSizes";
    private static readonly string[] DefaultPaperSizes = ["A4", "Letter", "Legal"];

    internal sealed record PrepareRequest(ReportState? Document, Guid DestinationId, string Scope = "all", string PageSize = "A4", bool Landscape = false);
    internal sealed record SubmitRequest(string? Token);
    private sealed record RenderedReport(ReportResult Result, string Title, string Html);

    internal static void MapReportPrinting(this IEndpointRouteBuilder endpoints, string prefix)
    {
        var configuration = endpoints.ServiceProvider.GetService<IConfiguration>();
        var limit = configuration?.GetValue<long?>("AppBlocks:Forms:MaxBodySize") ?? AurorisNet.AppBlocks.Forms.FormEndpoints.DefaultMaxBodySize;
        var group = endpoints.MapGroup(prefix + "/{name}/print").WithMetadata(new RequestSizeLimitAttribute(limit));
        group.AddEndpointFilter(VisitorText.ForRequest);
        group.AddEndpointFilter(async (context, next) => {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.User.Identity?.IsAuthenticated != true || Owner(http, "") is null) return Results.Unauthorized();
            if (HttpMethods.IsPost(http.Request.Method))
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Problem(VisitorText.Text["printRefresh", "Refresh the page before printing."], 400); }
            }
            return await next(context);
        });
        group.MapGet("/options", Options);
        group.MapPost("/preview", Prepare).Accepts<PrepareRequest>("application/json");
        group.MapPost("/submit", Submit).Accepts<SubmitRequest>("application/json");
    }

    private static IReadOnlyList<DocumentDestination> Destinations(HttpContext http) => http.RequestServices
        .GetService<IDocumentOutputService>()?.GetDestinations().Where(d => d.Output is DocumentOutputKind.Pdf or DocumentOutputKind.Printer).ToArray() ?? [];

    internal static async Task<IResult> Options(string name, HttpContext http, [FromServices] IInteractiveReportServer server, CancellationToken ct)
    {
        var schema = await server.GetSchema(name, InteractiveReportHttpRequest.Context(http), ct);
        if (schema.Failure is not null) return InteractiveReportHttpResult.Failure(schema.Failure, http);
        var destinations = schema.Value!.Features.Contains(ReportFeatures.Download) ? Destinations(http) : [];
        return Results.Json(new {
            destinations = destinations.Select(d => new { d.Id, d.Name, output = d.Output.ToString().ToLowerInvariant(), d.Printer }),
            paperSizes = PaperSizes(http.RequestServices.GetRequiredService<IConfiguration>()),
            antiforgeryToken = destinations.Count == 0 ? null : http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http).RequestToken,
        });
    }

    internal static IReadOnlyList<string> PaperSizes(IConfiguration configuration)
    {
        var sizes = (configuration.GetSection(PaperSizesSetting).Get<string[]>() ?? []).Select(Paper).OfType<string>().Distinct().ToArray();
        return sizes.Length > 0 ? sizes : DefaultPaperSizes;
    }

    /// <summary>A paper name as <see cref="DocumentPageSize.Names"/> spells it, or null for one that is not there.</summary>
    private static string? Paper(string? name) => DocumentPageSize.Names.FirstOrDefault(paper => paper.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));

    internal static async Task<IResult> Prepare(string name, HttpContext http, [FromServices] IInteractiveReportServer server,
        [FromServices] ReportPrintPreviews previews, CancellationToken ct)
    {
        PrepareRequest? request;
        try { request = await JsonSerializer.DeserializeAsync<PrepareRequest>(http.Request.Body, IrJson.Options, ct); }
        catch (JsonException) { return Problem(VisitorText.Text["printInvalidSettings", "Invalid print settings."], 400); }
        if (request?.Document is null || request.Scope is not ("all" or "page") || Paper(request.PageSize) is not { } paper)
            return Problem(VisitorText.Text["printChooseSettings", "Choose a report, row scope, and supported paper size."], 400);
        if (request.Scope == "page" && request.Document.Page is not { Index: > 0, Size: > 0 })
            return Problem(VisitorText.Text["printNotPaged", "This report is not paged. Choose all matching rows."], 400);
        var destination = Destinations(http).FirstOrDefault(d => d.Id == request.DestinationId);
        if (destination is null) return Problem(VisitorText.Text["printDestinationUnavailable", "This print destination is no longer available."], 409);
        var (rendered, error) = await Render(name, request.Document, request.Scope, paper, request.Landscape, http, server, ct);
        if (error is not null) return error;
        // The document is submitted by a later request, so the culture it formats in is this one's.
        var document = new DocumentRequest(rendered!.Html, InteractiveReportHttpRequest.SafeFileName(rendered.Title, ".pdf"),
            new DocumentRenderOptions { PageSize = new(paper), Landscape = request.Landscape,
                Margins = new(), JavaScript = false, Locale = DocumentRenderOptions.LocaleName(System.Globalization.CultureInfo.CurrentCulture),
                TimeZone = http.RequestServices.GetRequiredService<SiteTimeZoneStore>().SiteTimeZone?.Id ?? DocumentRenderOptions.ServerTimeZone });
        var token = previews.Add(new(Owner(http, name)!, destination, document, rendered.Result));
        return Results.Json(new { token, html = rendered.Html, rows = rendered.Result.Rows.Count, totalRows = rendered.Result.TotalRows });
    }

    private static async Task<(RenderedReport? Document, IResult? Error)> Render(string name, ReportState state,
        string scope, string pageSize, bool landscape, HttpContext http, IInteractiveReportServer server, CancellationToken ct)
    {
        if (scope == "all") state.Page = new PageRequest { Index = 1, Size = 0 };
        var query = await server.QueryForPrint(name, state, InteractiveReportHttpRequest.Context(http), ct);
        if (query.Failure is not null) return (null, InteractiveReportHttpResult.Failure(query.Failure, http));
        if (query.Truncated) return (null, Problem(VisitorText.Text["printExportLimit", "This report exceeds the export limit. Narrow the filters and try again."], 422));
        var schema = await server.GetSchema(name, InteractiveReportHttpRequest.Context(http), ct);
        if (schema.Failure is not null) return (null, InteractiveReportHttpResult.Failure(schema.Failure, http));
        string html;
        try { html = HtmlReportPresentation.Render(schema.Value!.Title, query.Value!, scope, pageSize, landscape, ParameterLine(schema.Value, query.Value!.Document, query.Value.AsOfOffsetMinutes),
            // The language the request's visitor texts, the parameter line among them, are in.
            System.Globalization.CultureInfo.CurrentUICulture); }
        catch (HtmlReportSizeLimitException) { return (null, Problem(VisitorText.Text["printHtmlLimit", "This HTML document is too large. Narrow the filters and try again."], 422)); }
        return (new(query.Value!, schema.Value.Title, html), null);
    }

    /// <summary>
    /// Each parameter that has a value, by its label: a choice by its label rather than its stored code, a period as its two dates.
    /// Then the cutoff on the report zone's clock, as <see cref="CutoffTime"/> gives it. Null for a report without parameters.
    /// </summary>
    internal static string? ParameterLine(InteractiveReportSchema schema, ReportState? document, int? asOfOffsetMinutes = null)
    {
        if (schema.Parameters.Count == 0) return null;
        var values = document?.Parameters is { } chosen ? new Dictionary<string, JsonElement>(chosen, StringComparer.OrdinalIgnoreCase) : [];
        var parts = new List<string>();
        foreach (var parameter in schema.Parameters)
        {
            if (!values.TryGetValue(parameter.Name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            var text = value.ValueKind switch {
                JsonValueKind.Object => VisitorText.Format("printPeriod", "{0} to {1}", Text(value, "from"), Text(value, "to")),
                JsonValueKind.String => parameter.Choices?.FirstOrDefault(choice => choice.Value == value.GetString())?.Label ?? value.GetString()!,
                _ => value.GetRawText(),
            };
            parts.Add(VisitorText.Format("printParameter", "{0}: {1}", parameter.Label, text));
        }
        if (document?.AsOf is { } asOf && DateTimeOffset.TryParse(asOf, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var cutoff))
        {
            var (time, zone) = CutoffTime(cutoff, schema.TimeZone, asOfOffsetMinutes);
            parts.Add(VisitorText.Format("printDataThrough", "Data through {0} ({1})", time, zone));
        }
        return string.Join(" · ", parts);

        static string Text(JsonElement period, string part) => period.TryGetProperty(part, out var date) && date.ValueKind == JsonValueKind.String ? date.GetString()! : "";
    }

    /// <summary>
    /// The cutoff on the report zone's clock and the zone to label it with, as the report's parameter bar shows it.
    /// With the server's offset at the cutoff, the cutoff is shifted by it, so the zone's name need not be found here.
    /// Without it, a zone this server finds converts the cutoff, and any other leaves it in UTC, labeled UTC.
    /// </summary>
    internal static (string Time, string Zone) CutoffTime(DateTimeOffset cutoff, string? timeZone, int? offsetMinutes)
    {
        const int MaxOffsetMinutes = 14 * 60;
        if (offsetMinutes is { } minutes && Math.Abs(minutes) <= MaxOffsetMinutes && !string.IsNullOrWhiteSpace(timeZone))
            return (Clock(cutoff.UtcDateTime.AddMinutes(minutes)), timeZone);
        return !string.IsNullOrWhiteSpace(timeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? (Clock(TimeZoneInfo.ConvertTime(cutoff, zone).DateTime), timeZone)
            : (Clock(cutoff.UtcDateTime), "UTC");

        static string Clock(DateTime time) => time.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static async Task<IResult> Submit(string name, HttpContext http, [FromServices] IInteractiveReportServer server,
        [FromServices] ReportPrintPreviews previews, CancellationToken ct)
    {
        SubmitRequest? request;
        try { request = await http.Request.ReadFromJsonAsync<SubmitRequest>(ct); }
        catch (JsonException) { return Problem(VisitorText.Text["printInvalidRequest", "Invalid print request."], 400); }
        var preview = request?.Token is { Length: 32 } token ? previews.Find(token, Owner(http, name)!) : null;
        if (preview is null) return Problem(VisitorText.Text["printExpired", "The print preview has expired. Generate a new preview."], 409);
        // Re-check page, source, and report access before releasing the stored document.
        var query = await server.QueryForPrint(name, preview.State, InteractiveReportHttpRequest.Context(http), ct);
        if (query.Failure is not null) return InteractiveReportHttpResult.Failure(query.Failure, http);
        if (query.Truncated || ReportPrintPreviews.DataFingerprint(query.Value!) != preview.Fingerprint)
            return Problem(VisitorText.Text["printDataChanged", "The report data changed. Generate a new preview before printing."], 409);
        if (!Destinations(http).Contains(preview.Destination)) return Problem(VisitorText.Text["printDestinationChanged", "The print destination changed. Generate a new preview."], 409);
        if (!preview.Consume()) return Problem(VisitorText.Text["printAlreadySubmitted", "This preview has already been submitted. Check the printer before creating another print job."], 409);
        try
        {
            var result = await http.RequestServices.GetRequiredService<IDocumentOutputService>()
                .SubmitAsync(preview.Destination.Id, preview.Document, ct);
            ReportActivity.LogPrint(http, name, preview.Destination.Name);
            if (result is DocumentPrintResult print)
            {
                using (print) return Results.Json(new { status = "submitted", print.JobId, print.Printer, print.PageCount });
            }
            if (result is DocumentFileResult file) return new OwnedFile(file);
            result.Dispose();
            return Problem(VisitorText.Text["printResultUnsupported", "The print service returned an unsupported result."], 502);
        }
        catch (DocumentPrintException ex)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AurorisNet.AppBlocks.ReportPrinting").LogWarning(ex, "Report print submission failed");
            return Results.Json(new { title = ex.MayHavePrinted
                ? VisitorText.Text["printMayHavePrinted", "The printer may have received this job. Check the printer or queue before submitting again."]
                : VisitorText.Text["printSubmissionFailed", "The print job could not be submitted. Check the destination before trying again."], mayHavePrinted = ex.MayHavePrinted }, statusCode: 502);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AurorisNet.AppBlocks.ReportPrinting").LogWarning(ex, "Report document delivery failed");
            return Problem(preview.Destination.Output == DocumentOutputKind.Printer
                ? VisitorText.Text["printOutcomeUnknown", "The printer outcome is unknown. Check the printer or queue before submitting again."]
                : VisitorText.Text["printDeliveryFailed", "The document could not be delivered. Generate a new preview to try again."], 502);
        }
    }

    private static string? Owner(HttpContext http, string name) => http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } id
        ? JsonSerializer.Serialize(new[] { http.User.Identity?.AuthenticationType, id, name, http.Request.QueryString.Value }) : null;
    /// <summary>A problem answer whose title is the visitor's message, with the status the failure calls for.</summary>
    private static IResult Problem(string message, int status) => Results.Problem(title: message, statusCode: status);
    private sealed class OwnedFile(DocumentFileResult file) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            await using (file)
            {
                http.Response.Headers["X-AppBlocks-Html-Fallback"] = file.IsHtmlFallback ? "true" : "false";
                await Results.Stream(file.Content, file.ContentType, file.FileName).ExecuteAsync(http);
            }
        }
    }
}
