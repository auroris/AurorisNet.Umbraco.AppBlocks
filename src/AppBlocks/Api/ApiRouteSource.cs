using System.Security.Claims;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Api;

public interface IApiRouteSource
{
    ValueTask<IReadOnlyList<ApiRoute>> RoutesAsync(CancellationToken ct);
}

public sealed record ApiRoute(string Method, ApiRouteTemplate Template, string SourceKind, string Alias, Func<ApiCall, Task<IResult>> Handle);
public sealed record ApiCall(HttpContext Http, ClaimsPrincipal Principal, IReadOnlyDictionary<string, string> RouteValues);

internal sealed class PublishedApiRoutes(ApiEndpointCatalog catalog, ApiEndpointRunner runner) : IApiRouteSource
{
    public async ValueTask<IReadOnlyList<ApiRoute>> RoutesAsync(CancellationToken ct)
    {
        await catalog.LoadAsync();
        return catalog.Endpoints.Select(endpoint => new ApiRoute(HttpMethods.Get, endpoint.Route, "endpoint", endpoint.Alias, async call =>
        {
            if (endpoint.Unavailable) return Results.Json(ApiEndpointRunner.Problem(503).Body, statusCode: 503);
            var result = await runner.RunAsync(endpoint, call.Principal, call.RouteValues,
                FormRequestValues.Parameters(call.Http.Request.Query), call.Http.RequestAborted);
            return Results.Json(result.Body, statusCode: result.Status);
        })).ToArray();
    }
}
