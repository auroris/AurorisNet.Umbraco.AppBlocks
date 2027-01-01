using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using System.Security.Claims;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

public static class DataSourceReportParameters
{
    public static Dictionary<string, string>? From(HttpContext? http)
    {
        if (http is null) return null;
        IEnumerable<KeyValuePair<string, StringValues>> parameters = http.Request.Query.Where(p => !p.Key.Equals(AppBlockContent.CultureParameter, StringComparison.OrdinalIgnoreCase));
        // Keep page parameters separate from the adapter's own pageSize, search and export parameters.
        if (http.Request.Query.TryGetValue("appPageQuery", out var pageQuery) && pageQuery.Count == 1)
            parameters = QueryHelpers.ParseQuery(pageQuery.ToString());
        return parameters.Where(p => p.Value.Count == 1)
            .ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Request-owned values: report SQL carries parameters, never interpolated user or URL data.</summary>
public sealed class DataSourceReportBindings(DataSourceRuntime runtime, IDataSourceUserResolver users, IHttpContextAccessor http, BindVariableProviders? providers = null,
    DataSourceQueries? queries = null)
{
    internal const string Prefix = "appblocks:data-source:";
    private readonly Dictionary<string, object?> values = new(StringComparer.Ordinal);
    internal object? Get(string token) => values.GetValueOrDefault(token);

    /// <param name="page">The page a block report renders on, and <paramref name="block"/> its block, for the providers of <c>:APP.</c> values; a configured or previewed report has neither, and its providers see empty keys.</param>
    public async Task<ReportDefinition> BindAsync(ReportDefinition report, DataSourceDefinition source, CancellationToken ct, Guid page = default, Guid block = default, string? linkField = null, string? parentKey = null)
    {
        var prepared = runtime.PrepareQuery(source, PublishedReportCatalog.RowRestrictionMarker) ?? throw new DataSourceException($"The report's data source '{source.Alias}' is not available.");
        var principal = http.HttpContext?.User ?? new ClaimsPrincipal();
        var user = await DataSourceQueries.ResolveReaderAsync(users, principal, ct) ?? throw new UnauthorizedAccessException();
        var query = DataSourceReportParameters.From(http.HttpContext);
        var context = new FormExecutionContext(principal, page, block, runtime.Plan(source).Plan?.ContractVersion ?? "unavailable", Parameters: query);
        if (ProcedureCallSpec.IsProcedure(source.Source))
        {
            if (queries is null) throw new DataSourceException("Procedure authorization is unavailable.");
            await queries.AuthorizeAsync(source, context, ct);
        }
        var app = providers is null ? null : await providers.ResolveAsync(context, ct);
        var command = prepared.Bind(user, query, app, linkField, parentKey);
        report.Sql = command.Sql;
        report.Connection = source.Connection;
        // Rows with equal sort values keep one order from page to page.
        if (report.KeyColumns is null && source.KeyColumns.Count > 0) report.KeyColumns = [.. source.KeyColumns];
        report.ContextParams = new(StringComparer.OrdinalIgnoreCase);
        var sourceToken = Prefix + context.DefinitionVersion + ":" + block.ToString("N") + ":";
        foreach (var parameter in command.Parameters)
        {
            // Stable specifications preserve the adapter's schema cache; the values themselves live only in this request.
            var token = sourceToken + parameter.Key;
            values[token] = parameter.Value;
            report.ContextParams[parameter.Key] = new ContextParamSpec { Claim = token };
        }
        return report;
    }
}

public sealed record OriginalContextParameters(IContextParameterResolver Resolver);

/// <summary>Preserves the host's resolver for configured reports and resolves only this request's data-source bindings.</summary>
public sealed class DataSourceContextParameters(OriginalContextParameters original, IHttpContextAccessor http) : IContextParameterResolver
{
    public ValueTask<object?> Resolve(string name, ContextParamSpec spec, ClaimsPrincipal? user, CancellationToken ct = default)
    {
        if (spec.Claim?.StartsWith(DataSourceReportBindings.Prefix, StringComparison.Ordinal) != true)
            return original.Resolver.Resolve(name, spec, user, ct);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(http.HttpContext?.RequestServices.GetRequiredService<DataSourceReportBindings>().Get(spec.Claim));
    }
}

public sealed class DataSourceReportAccess(PublishedReportCatalog catalog, DataSourceQueries queries, IHttpContextAccessor http,
    IReportBlockSource? blocks = null, ReportSourcePreviews? previews = null)
{
    public static async Task<bool> MayAccessSavedViewAsync(InteractiveReportAuthorizationRequest request, CancellationToken ct)
    {
        var name = request.Resource.SourceReportName ?? request.Resource.ReportName;
        if (request.Action is not (InteractiveReportAction.ListSavedReports or InteractiveReportAction.ReadSavedReport
            or InteractiveReportAction.UpdateSavedReport or InteractiveReportAction.DeleteSavedReport or InteractiveReportAction.CreateSavedReport)
            || !AppBlockContent.ParseBlockName(name, out _, out _)) return true;
        var access = request.RequestServices.GetService<DataSourceReportAccess>();
        return access is not null && await access.RestrictAsync(new InteractiveReportRowRestrictionRequest
        {
            User = request.User, UserId = null, ReportName = name, RequestServices = request.RequestServices
        }, ct) == RowRestriction.Unrestricted;
    }

    public async ValueTask<RowRestriction> RestrictAsync(InteractiveReportRowRestrictionRequest request, CancellationToken ct)
    {
        var alias = request.SourceReportName ?? request.ReportName;
        DataSourceDefinition? source;
        if (alias.StartsWith(ReportSourcePreviews.Prefix, StringComparison.Ordinal))
        {
            source = previews?.Find(alias, request.User)?.DataSource;
            if (source is null) return RowRestriction.Deny;
        }
        else if (AppBlockContent.ParseBlockName(alias, out _, out _))
        {
            source = blocks is null ? null : await blocks.ResolveSourceAsync(alias);
            if (source is null) return RowRestriction.Deny;
        }
        else { await catalog.LoadAsync(); source = catalog.SourceForReport(alias); }
        if (source is null) return RowRestriction.NotApplicable;
        AppBlockContent.ParseBlockName(request.ReportName, out var page, out var block);
        var parameters = DataSourceReportParameters.From(http.HttpContext);
        var context = new FormExecutionContext(request.User, page, block, source.ComputeFingerprint(), Parameters: parameters);
        try
        {
            await queries.AuthorizeAsync(source, context, ct);
            return RowRestriction.Unrestricted;
        }
        catch (UnauthorizedAccessException) { return RowRestriction.Deny; }
        catch (ProcedureAccessException) { return RowRestriction.Deny; }
        catch (ProcedureUnavailableException) { return RowRestriction.Deny; }
        catch (ProcedureBindingException) { return RowRestriction.Deny; }
    }
}
