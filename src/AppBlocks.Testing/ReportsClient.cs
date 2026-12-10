using System.Net.Http.Json;
using System.Text.Json;

namespace AurorisNet.AppBlocks.Testing;

/// <summary>
/// Reads reports through <c>/api/reports</c> and downloads them through <c>/api/download</c>, as the
/// report viewer does. A report block's name is <c>ReportBlocks.Name(page, block)</c>; a
/// published report definition's is its alias.
/// </summary>
public sealed class ReportsClient(HttpClient client, string pathBase, string apiRoot = "api")
{
    private readonly string root = Http.ApiRoot(pathBase, apiRoot);
    private readonly string previewUrl = Http.ApiRoot(pathBase, "umbraco/management/api/v1/appblocks/report-preview");

    /// <summary>Creates a backoffice report preview and returns its name in the response.</summary>
    /// <param name="parameters">The block's Parameters value, as a block list's JSON; null for none.</param>
    public Task<HttpResponseMessage> PreviewAsync(string dataSource, string? parameters = null, CancellationToken ct = default)
        => client.PostAsJsonAsync(previewUrl, new { dataSource, parameters }, ct);

    public Task<HttpResponseMessage> SchemaAsync(string report, string? query = null)
        => client.GetAsync(Http.WithQuery($"{root}/reports/{Uri.EscapeDataString(report)}/schema", query));

    /// <summary>Runs a report document, such as one with chosen <c>parameters</c>, and answers <c>{ rows, document, ... }</c>.</summary>
    public Task<HttpResponseMessage> QueryAsync(string report, object document, string? query = null)
        => client.PostAsJsonAsync(Http.WithQuery($"{root}/reports/{Uri.EscapeDataString(report)}/query", query), document);

    /// <summary>The rows of the report's default view, <c>result.rows</c>; a refusal throws with the response.</summary>
    public async Task<JsonElement> RowsAsync(string report, string? query = null)
    {
        using var response = await client.GetAsync(Http.WithQuery($"{root}/reports/{Uri.EscapeDataString(report)}/default", query));
        if (!response.IsSuccessStatusCode)
            throw new TestSiteException($"Report {report} returned {(int)response.StatusCode} {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var body = await Http.ReadJsonAsync(response);
        return Http.Object(body, "result") is var result && result.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows : throw new TestSiteException($"Report {report} answered without result.rows: {body.GetRawText()}");
    }

    /// <summary>Downloads the report in a format such as <c>csv</c>, for the query state a viewer holds, such as <c>result.document</c>.</summary>
    public Task<HttpResponseMessage> DownloadAsync(string report, string format, JsonElement document, string? query = null)
        => client.PostAsJsonAsync(Http.WithQuery($"{root}/download/{Uri.EscapeDataString(report)}/{Uri.EscapeDataString(format)}", query), document);
}
