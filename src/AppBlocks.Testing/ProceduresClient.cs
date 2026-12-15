using System.Net.Http.Json;

namespace AurorisNet.AppBlocks.Testing;

/// <summary>Calls a site's routed procedures. Use an authenticated client with a cookie container for signed-in POSTs.</summary>
public sealed class ProceduresClient(HttpClient client, string pathBase = "", string apiBasePath = "/api/data", string apiRoot = "/api")
{
    private string Path(string route) => Http.ApiRoot(pathBase, apiBasePath) + "/" + route.TrimStart('/');

    public Task<HttpResponseMessage> GetAsync(string route, string? query = null, CancellationToken ct = default)
        => client.GetAsync(Http.WithQuery(Path(route), query), ct);

    public Task<HttpResponseMessage> PostJsonAsync(string route, object body, ProcedureIdentity identity = ProcedureIdentity.Anonymous,
        CancellationToken ct = default) => PostAsync(route, JsonContent.Create(body), identity, ct);

    public Task<HttpResponseMessage> PostFormAsync(string route, IEnumerable<KeyValuePair<string, string>> fields,
        ProcedureIdentity identity = ProcedureIdentity.Anonymous, CancellationToken ct = default)
        => PostAsync(route, new FormUrlEncodedContent(fields), identity, ct);

    private async Task<HttpResponseMessage> PostAsync(string route, HttpContent content, ProcedureIdentity identity, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path(route)) { Content = content };
        if (identity != ProcedureIdentity.Anonymous)
        {
            var path = Http.ApiRoot(pathBase, apiRoot) + (identity == ProcedureIdentity.BackOffice ? "/procedures" : "") + "/antiforgery/token";
            using var response = await client.GetAsync(path, ct);
            var json = await Http.ReadJsonAsync(response);
            Http.EnsureSuccess(response, json);
            request.Headers.Add(Http.Text(json, "headerName") ?? throw new TestSiteException("Missing antiforgery header name."),
                Http.Text(json, "token") ?? throw new TestSiteException("Missing antiforgery token."));
        }
        return await client.SendAsync(request, ct);
    }
}

public enum ProcedureIdentity { Anonymous, Member, BackOffice }
