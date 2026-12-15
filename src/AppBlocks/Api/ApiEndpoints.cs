using System.Data.Common;
using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;

namespace AurorisNet.AppBlocks.Api;

/// <summary>An endpoint's answer: its status and the JSON body, the rows or a problem of <c>status</c> and <c>title</c>.</summary>
public sealed record ApiEndpointResult(int Status, object Body);

/// <summary>
/// Runs an endpoint for one caller. There is no page, so Umbraco Public Access has nothing to say: the read goes through
/// <see cref="DataSourceQueries"/> like a list of values does, and the source's access, row restriction, policies and backing class decide.
/// </summary>
public sealed class ApiEndpointRunner(DataSourceQueries queries, ILogger<ApiEndpointRunner> logger)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> RowLimitWarnings = new();

    /// <param name="route">The route parameter values, which win over query parameters of the same name.</param>
    /// <param name="query">The query string's parameters, bounded as <see cref="FormRequestValues.Parameters"/> bounds them.</param>
    public Task<ApiEndpointResult> RunAsync(ApiEndpointDefinition endpoint, ClaimsPrincipal principal, IReadOnlyDictionary<string, string> route,
        IReadOnlyDictionary<string, string> query, CancellationToken ct)
    {
        return RunAsync(endpoint, principal, route, query, ct, diagnostics: false);
    }

    internal async Task<ApiEndpointResult> RunAsync(ApiEndpointDefinition endpoint, ClaimsPrincipal principal, IReadOnlyDictionary<string, string> route,
        IReadOnlyDictionary<string, string> query, CancellationToken ct, bool diagnostics)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in query)
            if (endpoint.QueryParameters.Contains(name, StringComparer.OrdinalIgnoreCase)) parameters[name] = value;
        foreach (var (name, value) in route) parameters[name] = value;
        var context = new FormExecutionContext(principal, Guid.Empty, Guid.Empty, endpoint.Source.ComputeFingerprint(), Parameters: parameters);
        try
        {
            // A single item reads two rows at most and keeps the first, so a second row is no error.
            var single = endpoint.Shape == ApiEndpointShape.Single;
            var result = await queries.QueryOrderedAsync(endpoint.Source, context, single ? 2 : endpoint.MaximumRows, endpoint.Order, firstRows: single, ct);
            var items = result.Rows.Select(row => Item(result.Columns, row, endpoint.Source.DateTimes)).ToArray();
            if (!single) return new(200, new { items });
            return items.Length > 0 ? new(200, items[0]) : Problem(404);
        }
        catch (UnauthorizedAccessException) { return Problem(principal.Identities.Any(identity => identity.IsAuthenticated) ? 403 : 401); }
        catch (ProcedureAccessException) { return Problem(principal.Identities.Any(i => i.IsAuthenticated) ? 403 : 401); }
        catch (Exception error) when (error is ProcedureTimeoutException or ProcedureUnavailableException) { return Problem(503); }
        catch (Procedures.ProcedureRefusal refusal) { return new(422, new { status = 422, title = refusal.Message }); }
        catch (ProcedureBindingException) { return Problem(400); }
        catch (ProcedureRowLimitException) { return Problem(422); }
        catch (DataSourceRowLimitException error)
        {
            var now = Environment.TickCount64;
            if (RowLimitWarnings.TryAdd(endpoint.Key, now) ||
                RowLimitWarnings.TryGetValue(endpoint.Key, out var last) && now - last >= 60_000 && RowLimitWarnings.TryUpdate(endpoint.Key, now, last))
                logger.LogWarning("API endpoint {Alias} ({Route}) exceeded its limit of {MaximumRows} rows.", endpoint.Alias, endpoint.Route, endpoint.MaximumRows);
            return new(422, new { status = 422, title = "The result exceeds the row limit.", detail = diagnostics ? error.Message : null });
        }
        catch (Exception error) when (error is DataSourceException or DbException)
        {
            logger.LogError(error, "API endpoint {Alias} ({Route}) failed.", endpoint.Alias, endpoint.Route);
            return diagnostics ? new(500, new { status = 500, title = "Internal Server Error", detail = error.GetBaseException().Message }) : Problem(500);
        }
    }

    /// <summary>One row by field alias, in the JSON types the forms use, with numbers as JSON numbers.</summary>
    private static Dictionary<string, object?> Item(IReadOnlyList<DataSourceQueryColumn> columns, IReadOnlyDictionary<string, object?> row, DataSourceDateTimes dateTimes)
    {
        var item = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var raw = row.GetValueOrDefault(column.Name);
            // A number the database returns stays a number where the schema could not say (SQLite reports a SELECT's columns as text).
            var kind = column.Kind == FieldKinds.Text && raw is long or int or short or byte or decimal or double or float ? FieldKinds.Number : column.Kind;
            var value = FieldValues.FromDatabase(raw, kind, dateTimes) ?? raw;
            item[column.Field] = value switch { null => null, decimal number => number, bool flag => flag, _ => FieldValues.ToJson(value) };
        }
        return item;
    }

    /// <summary>Shape a routine result using the same column aliases and conversion as an endpoint.</summary>
    public static IReadOnlyDictionary<string, object?> ProcedureItem(IReadOnlyDictionary<string, object?> row)
    {
        var columns = row.Select(pair => new DataSourceQueryColumn(pair.Key, DataSourcePlanner.FieldAlias(pair.Key.TrimStart('@')), pair.Value switch
        {
            bool => FieldKinds.Checkbox, DateOnly => FieldKinds.Date, TimeOnly => FieldKinds.Time,
            DateTime or DateTimeOffset => FieldKinds.DateTime, _ => FieldKinds.Text,
        })).ToArray();
        var result = Item(columns, row, DataSourceDateTimes.ServerLocal);
        foreach (var column in columns)
            if (row[column.Name] is System.Text.Json.JsonElement json) result[column.Field] = json;
        return result;
    }

    /// <summary>A problem body that names nothing about the endpoint, its SQL or its database; those go to the log.</summary>
    public static ApiEndpointResult Problem(int status) => new(status, new {
        status,
        title = status switch {
            400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
            422 => "Unprocessable Entity", 503 => "Service Unavailable", _ => "Internal Server Error",
        },
    });
}

/// <summary>
/// The API endpoints' one route: <c>AppBlocks:ApiBasePath</c> (by default <c>/api/data</c>) and anything below it, matched against the
/// published endpoints and optional route providers at request time.
/// </summary>
public static class ApiEndpointRoutes
{
    public const string BasePathSetting = "AppBlocks:ApiBasePath";
    public const string DefaultBasePath = "/api/data";

    /// <summary>The configured base path with one leading slash and none trailing.</summary>
    public static string BasePath(IConfiguration? configuration)
    {
        var configured = configuration?[BasePathSetting]?.Trim().Trim('/');
        return string.IsNullOrEmpty(configured) ? DefaultBasePath : "/" + configured;
    }

    /// <summary>Maps the routes that dispatch requests to published API endpoint definitions.</summary>
    public static void MapApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var basePath = BasePath(endpoints.ServiceProvider.GetService<IConfiguration>());
        // Matching against the published templates happens in the handler, on the request path, so every path below the base gets a JSON answer.
        endpoints.Map(basePath + "/{**path}", (Delegate)((HttpContext http) => HandleAsync(http, basePath)));
    }

    private static async Task<IResult> HandleAsync(HttpContext http, string basePath)
    {
        http.Response.Headers.CacheControl = "no-store";
        var services = http.RequestServices;
        var path = http.Request.Path.Value ?? "";
        var segments = ApiRouteTemplate.SplitPath(path.Length > basePath.Length ? path[(basePath.Length + 1)..] : "");
        var matches = new List<(ApiRoute Route, IReadOnlyDictionary<string, string> Values)>();
        foreach (var source in services.GetServices<IApiRouteSource>())
            foreach (var route in await source.RoutesAsync(http.RequestAborted))
                if (route.Template.Match(segments) is { } values) matches.Add((route, values));
        if (matches.Count == 0) return Json(ApiEndpointRunner.Problem(404));
        var candidates = matches.Where(m => m.Route.Method.Equals(http.Request.Method, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0)
        {
            http.Response.Headers.Allow = string.Join(", ", matches.Select(m => m.Route.Method).Distinct().Order(StringComparer.Ordinal));
            return Json(ApiEndpointRunner.Problem(405));
        }
        candidates.Sort((a, b) => ApiRouteTemplate.Precedence(a.Route.Template, b.Route.Template));
        var found = candidates[0];
        var duplicates = candidates.Where(m => m.Route.Template.Overlaps(found.Route.Template)).ToList();
        if (duplicates.Count > 1)
        {
            var published = duplicates.Where(m => m.Route.SourceKind == "endpoint").ToList();
            if (published.Count != 1) return Json(ApiEndpointRunner.Problem(503));
            found = published[0];
        }
        var principal = await services.GetRequiredService<ApplicationAccessPolicy>().WebsitePrincipalAsync(http) ?? AppPageAccess.Anonymous;
        return await found.Route.Handle(new ApiCall(http, principal, found.Values));
    }

    private static IResult Json(ApiEndpointResult result) => Results.Json(result.Body, statusCode: result.Status);

}

public static class ApiEndpointExtensions
{
    /// <summary>Registers the published API endpoints: their catalogue, the runner, and the check publishing makes.</summary>
    public static IUmbracoBuilder AddApiEndpoints(this IUmbracoBuilder builder)
    {
        builder.Services.AddOptions<ApiEndpointOptions>().Bind(builder.Config.GetSection(ApiEndpointOptions.Section))
            .Validate(options => options.MaxRouteSegments >= 1, "AppBlocks:ApiEndpoints:MaxRouteSegments must be at least 1.")
            .ValidateOnStart();
        builder.Services.AddScoped<ApiEndpointCatalog>();
        builder.Services.AddScoped<ApiEndpointRunner>();
        builder.Services.AddScoped<IApiRouteSource, PublishedApiRoutes>();
        builder.AddNotificationAsyncHandler<ContentPublishingNotification, ApiEndpointValidator>();
        return builder;
    }
}
