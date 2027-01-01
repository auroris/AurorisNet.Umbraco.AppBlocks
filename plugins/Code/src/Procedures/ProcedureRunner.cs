using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Procedures;

/// <summary>All entry points use the same caller, policy and transaction checks.</summary>
internal sealed class ProcedureRunner(ProcedureCatalog catalog, CodeCompilation compilation, CompiledTypes compiled,
    CSharpProcedureExecutor csharp, DatabaseProcedureExecutor database, IApplicationConnectionFactory connections,
    ApplicationAccessPolicy access, IDataSourceUserResolver users, IMemberGroupService groups, IHttpContextAccessor accessor,
    IAntiforgery antiforgery, IOptions<AntiforgeryOptions> csrf, IOptions<ProcedureOptions> options, IServiceProvider services,
    ILogger<ProcedureRunner> logger) : IProcedureInvoker
{
    internal static IResult Problem(int status, string? title = null, string? field = null, string? message = null)
    {
        title ??= Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);
        return status is 400 or 422
            ? Results.Json(new { status, title, errors = new Dictionary<string, string[]> { [field ?? ""] = [message ?? title] } }, statusCode: status)
            : Results.Json(new { status, title }, statusCode: status);
    }

    internal async Task<IResult> RunAsync(ApiCall call, ProcedureEntry entry)
    {
        var http = call.Http;
        var ct = http.RequestAborted;
        var p = entry.Definition;
        if (!entry.Available) return Problem(503);
        var user = await DataSourceQueries.ResolveReaderAsync(users, call.Principal, ct);
        if (user is null) return Problem(403);
        var principal = ResolvedPrincipal(call.Principal, user);
        var denied = user.IsAnonymous ? 401 : 403;
        try
        {
            await AdmitAsync(p, user);
            if (p.Method == ProcedureMethod.Post)
            {
                if (http.Request.ContentLength > options.Value.MaxBodyBytes) return Problem(413);
                if (!user.IsAnonymous)
                {
                    if (csrf.Value.HeaderName is not { } header || !http.Request.Headers.TryGetValue(header, out var token)
                        || token.Count != 1 || string.IsNullOrWhiteSpace(token[0])) return Problem(400);
                    var identity = user.IsMember ? ApplicationAccessPolicy.MemberIdentity(call.Principal) : ApplicationAccessPolicy.BackOfficeIdentity(call.Principal);
                    if (identity is null) return Problem(403);
                    var original = http.User;
                    try
                    {
                        http.User = new ClaimsPrincipal(identity);
                        await antiforgery.ValidateRequestAsync(http);
                    }
                    finally { http.User = original; }
                }
            }
            BoundParameters input;
            try { input = await ParameterBinder.BindAsync(p, call, options.Value.MaxBodyBytes, ct); }
            catch (Exception error) when (error is JsonException or InvalidDataException or FormatException) { return Problem(400); }
            http.User = principal;
            var result = await ExecuteAsync(entry, user, principal, http.Request.Method, input, call.RouteValues, http, null, false, ct);
            return Shape(p, result);
        }
        catch (BadHttpRequestException e) { return Problem(e.StatusCode); }
        catch (AntiforgeryValidationException) { return Problem(400); }
        catch (ProcedureBindingException e) { return Results.Json(new { status = 400, title = "Bad Request", errors = e.Errors }, statusCode: 400); }
        catch (ProcedureAccessException) { return Problem(denied); }
        catch (ProcedureUnavailableException) { return Problem(503); }
        catch (ProcedureRefusal e) { return Problem(422, e.Message, e.Field); }
        catch (ProcedureLimitException e) { return Problem(422, e.Message); }
        catch (Exception e) when (DatabaseProcedureExecutor.IsTimeout(e)) { return Problem(503); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // An error's message can quote a value it was given, so only the Debug entry holds it.
            logger.LogError("Procedure {Name} at {Route} failed: {Failure}", p.Name, p.Route, FailureDetail(error));
            logger.LogDebug(error, "Procedure {Name} at {Route} failed with this message.", p.Name, p.Route);
            return Problem(500);
        }
    }

    /// <summary>The kind, database error code and stack trace of an error and of what caused it, without their messages.</summary>
    internal static string FailureDetail(Exception error)
    {
        var text = new StringBuilder();
        for (var cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause != error) text.AppendLine().Append("Caused by ");
            text.Append(cause.GetType().FullName);
            if (DatabaseProcedureExecutor.ErrorCode(cause) is { } code) text.Append(" (").Append(code).Append(')');
            if (cause.StackTrace is { } stack) text.AppendLine().Append(stack);
        }
        return text.ToString();
    }

    private static ClaimsPrincipal ResolvedPrincipal(ClaimsPrincipal principal, DataSourceUser user)
    {
        if (user.IsAnonymous) return new ClaimsPrincipal(new ClaimsIdentity());
        var member = ApplicationAccessPolicy.MemberIdentity(principal);
        var backOffice = ApplicationAccessPolicy.BackOfficeIdentity(principal);
        if (member == null && backOffice == null) return principal;
        var resolved = new ClaimsPrincipal();
        if (user.IsMember && member != null) resolved.AddIdentity(member);
        if (user.IsBackOfficeUser && backOffice != null) resolved.AddIdentity(backOffice);
        return resolved;
    }

    private async Task AdmitAsync(ProcedureDefinition p, DataSourceUser user, bool test = false)
    {
        var allowed = p.Callers switch
        {
            null => p.Route == null,
            ProcedureCallers.Anonymous => true,
            ProcedureCallers.SignedIn => user.IsMember || user.IsBackOfficeUser && (access.IncludeBackOfficeOnWebsite || test),
            ProcedureCallers.MemberGroups => user.IsMember && p.MemberGroups.Any(user.IsInMemberGroup),
            _ => false,
        };
        if (allowed && p.Callers == ProcedureCallers.MemberGroups)
        {
            var names = (await groups.GetAllAsync()).Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            allowed = p.MemberGroups.All(names.Contains);
        }
        if (!allowed) throw new ProcedureAccessException("The procedure refused access.");
    }

    private async Task<ProcedureResult> ExecuteAsync(ProcedureEntry entry, DataSourceUser user, ClaimsPrincipal principal,
        string method, BoundParameters input, IReadOnlyDictionary<string, string> route, HttpContext? http,
        ProcedureInvocation? source, bool authorizeOnly, CancellationToken ct)
    {
        var p = entry.Definition;
        var generation = compilation.Serving;
        using var lease = generation.Acquire();
        var active = await catalog.LoadAsync(ct);
        if (!entry.Available || active.Generation != generation.Number || active.Fingerprint != generation.Fingerprint
            || active.Find(p.Name)?.Revision != entry.Revision)
            throw new ProcedureUnavailableException("The procedure changed. Reload before retrying.");
        var values = input.Values;
        ProcedureBindingException? errors = null;
        foreach (var parameter in p.Parameters)
        {
            if (parameter.Source == ParameterSource.Context)
            {
                values.Remove(parameter.Name);
                if (ProcedureValidator.Groups(parameter.Name)) values[parameter.Name] = ProcedureContext.GroupList(user);
            }
            else if (parameter.Direction == ProcedureDirection.Out) values.Remove(parameter.Name);
            else if (p.Location == ProcedureLocation.Database)
            {
                if (!values.TryGetValue(parameter.Name, out var value))
                {
                    if (parameter.Required && source?.Deferred != true)
                        ProcedureBindingException.Add(ref errors, parameter.Name, "A value is required.");
                    continue;
                }
                try { values[parameter.Name] = DatabaseProcedureExecutor.ConvertValue(value, parameter.StoreType ?? parameter.Kind); }
                catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException)
                { ProcedureBindingException.Add(ref errors, parameter.Name, "Enter a valid value."); }
            }
        }
        if (errors != null) throw errors;

        CSharpProcedureExecutor.BoundCall? bound = null;
        if (p.Location == ProcedureLocation.CSharp && !authorizeOnly)
        {
            bound = CSharpProcedureExecutor.BindArguments(p, generation, values, input.Body);
            foreach (var (key, value) in bound.PolicyArguments) values[key] = value;
        }
        var policyContext = new ProcedurePolicyContext(p.Name, source?.Operation ?? method, source?.DataSourceAlias, user, principal,
            values.AsReadOnly(), http, source?.Deferred == true)
            { Form = source?.Context, Key = source?.Key, Scope = source?.Scope };
        var policies = compiled.Create<IProcedurePolicy>(generation);
        if (compilation.UncompiledPolicy(typeof(IProcedurePolicy)) is not null)
            throw new ProcedureUnavailableException("A procedure policy in the C# folder is not compiled.");
        if (policies.Count != generation.Of(typeof(IProcedurePolicy)).Count || policies.Any(policy => policy.GetType().Assembly != generation.Assembly))
            throw new ProcedureUnavailableException("A compiled procedure policy could not be resolved.");
        foreach (var policy in services.GetServices<IProcedurePolicy>().Concat(policies))
            if (!await policy.IsAllowedAsync(policyContext, ct)) throw new ProcedureAccessException("The procedure refused access.");
        if (authorizeOnly) return new([], new Dictionary<string, object?>(), false);

        async Task<ProcedureConnection> Open(string? name, CancellationToken token)
        {
            name ??= source?.Connection ?? ConnectionCatalog.ApplicationConnection;
            var timeout = options.Value.CommandTimeoutSeconds;
            var dialect = SqlDialect.For(connections.Dialect(name)) ?? throw new InvalidOperationException("Unknown connection dialect.");
            if (source?.DbConnection is { } borrowed && name.Equals(source.Connection, StringComparison.OrdinalIgnoreCase))
                return new(borrowed, source.Transaction, false, timeout, dialect.ConfigureCommand);
            if (source?.Transaction != null) throw new InvalidOperationException("A save cannot use another connection.");
            var db = connections.CreateConnection(name);
            try { await db.OpenAsync(token); return new(db, null, true, timeout, dialect.ConfigureCommand); }
            catch { await db.DisposeAsync(); throw; }
        }

        if (p.Location == ProcedureLocation.Database)
            return await database.ExecuteAsync(p, values, source?.DbConnection, source?.Transaction, p.MaximumRows, ct);
        var context = new ProcedureContext(p.Name, principal, user, method, route, http, input.Body, Open)
        {
            DataSourceAlias = source?.DataSourceAlias, Operation = source?.Operation, Form = source?.Context,
            Key = source?.Key, Scope = source?.Scope,
        };
        var deferred = false;
        try
        {
            var result = await csharp.ExecuteAsync(bound!, generation, context, p.MaximumRows, ct);
            if (result.Custom == null) return result;
            deferred = true;
            return result with { Custom = new OwnedResult(result.Custom, context) };
        }
        finally { if (!deferred) await context.DisposeAsync(); }
    }

    private sealed class OwnedResult(IResult result, ProcedureContext context) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            await using (context) await result.ExecuteAsync(httpContext);
        }
    }

    internal static (int Status, object? Body) ShapePreview(ProcedureDefinition p, ProcedureResult result)
    {
        var rows = !result.HasRowSet && result.Outputs.Count > 0 ? [result.Outputs] : result.Rows;
        var shape = p.Response;
        if (shape == ProcedureResponse.Auto)
        {
            if (p.Location == ProcedureLocation.CSharp)
                shape = result.IsSequence ? ProcedureResponse.Collection : result.HasRowSet || result.Scalar != null ? ProcedureResponse.Single : ProcedureResponse.None;
            else if (p.Method == ProcedureMethod.Get || p.ObjectKind == "FUNCTION") shape = ProcedureResponse.Collection;
            else shape = !result.HasRowSet && rows.Count == 0 ? ProcedureResponse.None : rows.Count == 1 ? ProcedureResponse.Single : ProcedureResponse.Collection;
        }
        object Item(IReadOnlyDictionary<string, object?> row) => p.Location == ProcedureLocation.Database ? ApiEndpointRunner.ProcedureItem(row) : row;
        return shape switch
        {
            ProcedureResponse.None => (204, null),
            ProcedureResponse.Collection when result.Scalar != null => (200, new { items = new[] { result.Scalar } }),
            ProcedureResponse.Collection => (200, new { items = rows.Select(Item).ToArray() }),
            _ when result.Scalar != null => (200, result.Scalar),
            _ when rows.Count == 0 => (404, new { status = 404, title = "Not Found" }),
            _ => (200, Item(rows[0])),
        };
    }

    internal static IResult Shape(ProcedureDefinition p, ProcedureResult result)
    {
        if (result.Custom != null) return result.Custom;
        var (status, body) = ShapePreview(p, result);
        return status == 204 ? Results.NoContent() : status == 404 ? Problem(404) : Results.Json(body, statusCode: status);
    }

    internal async Task<ProcedureResult> TestAsync(ProcedureEntry entry, DataSourceUser user, ClaimsPrincipal principal,
        JsonElement arguments, CancellationToken ct)
    {
        await AdmitAsync(entry.Definition, user, test: true);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in arguments.EnumerateObject())
                if (!values.TryAdd(property.Name, entry.Definition.Location == ProcedureLocation.Database ? ParameterBinder.DatabaseValue(property.Value) : property.Value))
                    throw new ProcedureBindingException(property.Name, "Send each value once.");
            foreach (var p in entry.Definition.Parameters.Where(p => ProcedureValidator.Body(p.Name)))
                values[p.Name] = arguments.GetRawText();
        }
        else if (arguments.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            throw new ProcedureBindingException("", "Send arguments as a JSON object.");
        return await ExecuteAsync(entry, user, principal, "TEST", new(values, arguments.ValueKind == JsonValueKind.Object ? arguments : null),
            new Dictionary<string, string>(), null, null, false, ct);
    }

    public Task AuthorizeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
        => InvokeSourceAsync(invocation, true, cancellationToken);
    public Task<DataSources.ProcedureResult> InvokeAsync(ProcedureInvocation invocation, CancellationToken cancellationToken = default)
        => InvokeSourceAsync(invocation, false, cancellationToken);

    private async Task<DataSources.ProcedureResult> InvokeSourceAsync(ProcedureInvocation call, bool authorizeOnly, CancellationToken ct)
    {
        var entry = (await catalog.LoadAsync(ct)).Find(call.Name);
        if (entry is not { Available: true } || call.Revision != null && entry.Revision != call.Revision)
            throw new ProcedureUnavailableException("The procedure is unavailable or changed.");
        if (entry.HttpOnly) throw new ProcedureUnavailableException("The procedure can only be called over HTTP.");
        var p = entry.Definition;
        if (p.Location == ProcedureLocation.Database && !call.Connection.Equals(p.Connection ?? ConnectionCatalog.ApplicationConnection, StringComparison.OrdinalIgnoreCase))
            throw new ProcedureUnavailableException("The procedure requires a different connection.");
        await AdmitAsync(p, call.Caller);
        try
        {
            var input = new BoundParameters(new(call.Arguments, StringComparer.OrdinalIgnoreCase), null);
            var result = await ExecuteAsync(entry, call.Caller, ResolvedPrincipal(call.User, call.Caller), "DATASOURCE", input, new Dictionary<string, string>(),
                accessor.HttpContext, call, authorizeOnly, ct);
            return new(result.Rows, result.Outputs, result.Scalar);
        }
        catch (ProcedureLimitException e) { throw new ProcedureRowLimitException(e.Message); }
        catch (ProcedureBindingException e) { throw new DataSources.ProcedureBindingException(e.Message); }
        catch (Exception e) when (DatabaseProcedureExecutor.IsTimeout(e)) { throw new ProcedureTimeoutException("Procedure timed out."); }
    }
}
