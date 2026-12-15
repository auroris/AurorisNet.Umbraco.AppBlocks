using System.Text.Json;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <param name="MemberGroups">The Member groups that may open the report, as the picker stores them (ids or keys, separated by commas), or
/// null when any signed-in account may.</param>
public sealed record PublishedReport(Guid Key, string Alias, ReportDefinition Definition, DataSourceDefinition? DataSource, string? MemberGroups = null);

/// <summary>
/// Published definitions take precedence over the configured seed. Assembled once in each request scope from
/// nodes read and compiled once per published version of the node and of the data source it reads.
/// </summary>
public sealed class PublishedReportCatalog(IUmbracoContextFactory contexts, IDocumentNavigationQueryService navigation,
    DataSourceCatalog sources, PublishedDataCatalog data, IOptionsMonitor<InteractiveReportOptions> configured, IConfiguration configuration,
    DataSourceRuntime runtime, ReportDefinitionCompiler compiler, PublishedDefinitionWarnings warnings,
    ILogger<PublishedReportCatalog> logger, AurorisNet.AppBlocks.Connections.ConnectionCatalog? managed = null,
    IOptionsSnapshot<AppBlocksOptions>? options = null)
{
    public const string ReportAlias = AurorisNet.AppBlocks.Blocks.AppBlocksAliases.ReportDefinition;
    /// <summary>The Access choice of a report definition that admits only the Member groups it picks.</summary>
    public const string SpecificGroups = "Specific groups";
    /// <summary>The Access choice of a report definition that admits only report administrators.</summary>
    public const string Administrators = "Report administrators";
    internal const string RowRestrictionMarker = "{{RowRestriction}}";
    private Dictionary<string, PublishedReport>? nodes;
    private Dictionary<Guid, PublishedReport>? nodesByKey;
    private Dictionary<string, ReportDefinition>? reports;
    private readonly HashSet<string> unavailableReports = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> reportOwners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DataSourceReadQuery?> queries = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportDefinition> Reports => reports ?? throw new NotLoadedException(typeof(PublishedReportCatalog));
    private Task? loading;
    public Task LoadAsync() => loading ??= LoadCoreAsync();
    public IReadOnlyDictionary<string, PublishedReport> ReportNodes => nodes ?? throw new NotLoadedException(typeof(PublishedReportCatalog));
    public PublishedReport? FindReportByKey(Guid key) { _ = ReportNodes; return nodesByKey?.GetValueOrDefault(key); }
    public bool IsUnavailableReport(string alias) { _ = Reports; return unavailableReports.Contains(alias); }
    public Guid? ReportOwner(string alias) { _ = Reports; return reportOwners.TryGetValue(alias.Trim(), out var key) ? key : null; }
    public DataSourceDefinition? SourceForReport(string name) => ReportNodes.GetValueOrDefault(name)?.DataSource;

    /// <summary>A block's source, with the published data sources loaded first when it selects one, so no request waits on a thread.</summary>
    public async Task<DataSourceDefinition?> ResolveBlockSourceAsync(Guid key, string selection, ICollection<string> errors)
    {
        if (ReportBlockSource.IsPublishedDataSource(selection)) await EnsureSourcesLoadedAsync();
        return ResolveBlockSource(key, selection, errors);
    }

    /// <summary>
    /// A block's source, for a caller that cannot await, which is a report block's publish check (<see cref="AurorisNet.AppBlocks.Blocks.IAppBlockPlugin.Validate(JsonElement, List{string})"/>):
    /// the validator has loaded the data sources before it asks, so synchronous lookup is available. Other callers use
    /// <see cref="ResolveBlockSourceAsync"/>.
    /// </summary>
    public DataSourceDefinition? ResolveBlockSource(Guid key, string selection, ICollection<string> errors)
    {
        var allowSystem = options?.Value.AllowSystemConnectionsInReportBlocks
            ?? configuration.GetSection(AppBlocksOptions.Section).GetValue<bool>(nameof(AppBlocksOptions.AllowSystemConnectionsInReportBlocks));
        return ReportBlockSource.Read(key, selection, name =>
            (allowSystem || !AurorisNet.AppBlocks.Connections.ConnectionCatalog.IsSystemConnection(name))
            && managed?.List().Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == true, errors,
            alias =>
            {
                if (sources is null || data is null) return null;
                return data.ResolveSource(alias);
            });
    }

    internal Task EnsureSourcesLoadedAsync() => sources?.LoadAsync() ?? Task.CompletedTask;

    /// <summary>Whether access requires an account, the source binds the caller, or its schema cannot be read to tell.</summary>
    public bool RequiresSignedInReader(DataSourceDefinition source) => !DataSourceQueries.CanRead(source, DataSourceUser.Anonymous)
        || QueryOf(source).Query is not { BindsUser: false };

    /// <summary>Builds the report used to preview a selected source or display it with presentation settings.</summary>
    /// <param name="parameters">The report block's parameter declarations (<see cref="ReportParameterDeclarations.Specs"/>); null for none.</param>
    public PublishedReport? ReadSourceReport(Guid key, DataSourceDefinition? source, string selection, ICollection<string> errors,
        string title = "", string? defaultPageSize = null, string? controls = null, IReadOnlyDictionary<string, ReportParameterSpec>? parameters = null)
    {
        if (source is null)
        {
            if (errors.Count == 0) errors.Add("Select a report table or SQL query.");
            return null;
        }
        return ReadReport(key, title, property => property switch {
            "alias" => "appblocks-block-" + key.ToString("N"), "title" => title, "defaultPageSize" => defaultPageSize,
            "dataSource" => selection, "controls" => controls, _ => null,
        }, errors, source, parameters);
    }

    /// <summary>A published report's columns when its data source's schema gives them; null for SQL that only a query would reveal.</summary>
    public IReadOnlyList<string>? ReportColumns(string alias) => ReportNodes.TryGetValue(alias, out var node) && node.DataSource is { } source
        ? SourceColumns(source) : null;

    public IReadOnlyList<string>? SourceColumns(DataSourceDefinition source) => QueryOf(source).Query is { } plan
        ? plan.Columns : null;

    /// <param name="parameters">A report block's parameter declarations, which a node declares in its options instead.</param>
    public PublishedReport? ReadReport(Guid key, string name, Func<string, object?> value, ICollection<string> errors,
        DataSourceDefinition? blockSource = null, IReadOnlyDictionary<string, ReportParameterSpec>? parameters = null)
    {
        var start = errors.Count;
        var alias = Text(value, "alias");
        if (!DataSourceDefinition.IsAlias(alias)) errors.Add("Enter a report alias starting with a letter, using letters, digits, '.', '-' or '_'.");
        ReportDefinition report;
        try { report = JsonSerializer.Deserialize<ReportDefinition>(Text(value, "options") is { Length: > 0 } json ? json : "{}", IrJson.Options) ?? new(); }
        catch (JsonException error) { errors.Add("Report options are not valid JSON: " + error.Message); return null; }
        // Connections are registered in code. Options cannot smuggle connection strings into content.
        if (!string.IsNullOrEmpty(report.DataSource) || !string.IsNullOrEmpty(report.Provider)) errors.Add("Use a registered connection; report options cannot contain database connection strings or providers.");
        // Context parameters bind server-owned values: a data source's bind variables supply them, never content.
        if (report.ContextParams is { Count: > 0 }) errors.Add("Report options cannot contain contextParams; a data source's row restriction binds the signed-in person.");
        // A report with parameters reads its dates in the site's zone, which each request sets, and no other report gets one.
        if (report.TimeZone is not null) errors.Add("Report options cannot contain timeZone; the site's time zone applies.");
        if (report.Authorization is not null && !(alias == RecentPagesReport.Name && report.Authorization is { Policy: RecentPagesReport.Policy, AllowAnonymous: false }))
            errors.Add("Report options cannot contain authorization; choose who may read the report on the Access tab instead.");
        if (parameters is not null) report.Parameters = new(parameters);
        // The source name and authorization are the server's too: a node cannot borrow another report's access decisions or inject authorization rules via options JSON.
        report.DataSource = null; report.Provider = null; report.ContextParams = null; report.SourceName = null; report.Authorization = null;
        report.Name = alias;
        if (Text(value, "title") is { Length: > 0 } title) report.Title = title;
        if (Text(value, "controls") is { Length: > 0 } controls)
            report.Features = controls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // The names report blocks accept too: Interactive Reports' feature tokens.
        if (report.Features?.FirstOrDefault(control => ReportFeatures.Canonical(control) is null) is { } unknown)
            errors.Add($"'{unknown}' is not a control name. Use {string.Join(", ", ReportFeatures.All)}.");
        ReadSize("defaultPageSize", size => report.DefaultPageSize = size);
        ReadSize("maxPageSize", size => report.MaxPageSize = size);
        if (report.DefaultPageSize < 1 || report.MaxPageSize < 1) errors.Add("Page sizes must be positive whole numbers.");
        else if (report.DefaultPageSize > report.MaxPageSize)
            errors.Add($"The default page size ({report.DefaultPageSize}) cannot be larger than the maximum page size ({report.MaxPageSize}).");
        DataSourceDefinition? source = null;
        if (Text(value, "dataSource") is { Length: > 0 } selection)
        {
            source = blockSource ?? data.ResolveSource(selection);
            if (source is null) errors.Add($"Published SQL data source {selection} was not found.");
            else if (QueryOf(source).Query is not { } plan) errors.Add($"Data source {source.Alias} cannot be queried by a report. Select a table-valued function, view or SELECT source.");
            else
            {
                report.Connection = source.Connection;
                ReportParameterDeclarations.CheckReportNames(source, report.Parameters, errors);
                var command = plan.Preview();
                report.Sql = command.Sql;
                report.ContextParams = command.Parameters.ToDictionary(p => p.Key, _ => new ContextParamSpec { Claim = "appblocks-preview" });
            }
        }
        else
        {
            report.Connection = Text(value, "connection"); report.Sql = Text(value, "sql");
            if (report.Connection.Length == 0 || report.Sql.Length == 0) errors.Add("Select a data source, or enter both a registered connection and SQL.");
            else if (AurorisNet.AppBlocks.Connections.ConnectionCatalog.IsSystemConnection(report.Connection))
                errors.Add("Inline report SQL requires an application connection.");
            // Only a callback in code decides {{RowRestriction}}; without one, Interactive Reports refuses the report when it runs.
            else if (report.Sql.Contains(RowRestrictionMarker, StringComparison.Ordinal) && !HasRowRestrictionCallback(alias))
                errors.Add("Inline SQL can use {{RowRestriction}} only where a row-access callback in code decides it, and none decides this report. Select a data source instead, whose row restriction and read groups apply to every request.");
            report.Sql = RecentPagesReport.PrepareNodeSql(alias, report.Sql, configuration);
        }
        // Access: Signed-in accounts, the default; Specific groups, which needs a group to admit anyone; or Report administrators.
        string? memberGroups = null;
        var access = Text(value, "access");
        if (access == SpecificGroups)
        {
            memberGroups = Text(value, "accessGroups");
            if (memberGroups.Length == 0) errors.Add("Select at least one Member group for Specific groups access.");
        }
        else if (access == Administrators) report.Authorization = new() { Policy = ReportAdministratorRequirement.Policy };
        else if (access.Length > 0 && access != "Signed-in accounts")
            errors.Add($"'{access}' is not a report access choice. Use Signed-in accounts, {SpecificGroups} or {Administrators}.");
        if (alias == RecentPagesReport.Name && report.Authorization is null && memberGroups is null)
            report.Authorization = new() { Policy = RecentPagesReport.Policy };
        if (errors.Count != start) return null;
        var virtualPath = configuration["Umbraco:CMS:Hosting:ApplicationVirtualPath"]?.Trim('/') ?? "";
        ReportLinksUnderVirtualPath.Apply(report, virtualPath.Length == 0 ? "" : "/" + virtualPath);
        try { AurorisNet.AppBlocks.InteractiveReports.Connections.ManagedReportCompiler.CompileManaged(compiler, alias, report, managed); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { errors.Add(error.Message); }
        return errors.Count == start ? new(key, alias, report, source, memberGroups) : null;

        void ReadSize(string property, Action<int> set)
        {
            if (Text(value, property) is not { Length: > 0 } raw) return;
            if (int.TryParse(raw, out var size) && size > 0) set(size); else errors.Add($"{property} must be a positive whole number.");
        }
    }

    /// <summary>
    /// Whether a callback in code decides a report's {{RowRestriction}}: one of the package's own, or the one a site
    /// registered for a configured report that uses the marker, which also decides a node overriding that alias.
    /// </summary>
    private bool HasRowRestrictionCallback(string alias) => RecentPagesReport.DecidesRowRestriction(alias)
        || configured.CurrentValue.Reports.Any(seed => seed.Key == alias && seed.Value.Sql?.Contains(RowRestrictionMarker, StringComparison.Ordinal) == true);

    /// <summary>
    /// What a node reads besides itself, for the definition cache: the data source's published definition and
    /// whether its schema could be read, so republishing, unpublishing or recovering the source reads the node again.
    /// </summary>
    private string SourceVersion(DataSourceDefinition? source)
    {
        if (source is null) return "";
        var (fingerprint, entry) = QueryOf(source);
        return entry is null ? fingerprint + ":unavailable" : fingerprint;
    }

    /// <summary>One prepared query per source and scope, so a cached definition and the version it is cached under agree.</summary>
    private (string Fingerprint, DataSourceReadQuery? Query) QueryOf(DataSourceDefinition source)
    {
        var fingerprint = source.ComputeFingerprint() + ":" + (managed?.Revision(source.Connection) ?? "") + ":" + runtime.ProcedureRevision(source);
        if (!queries.TryGetValue(fingerprint, out var entry)) queries[fingerprint] = entry = runtime.PrepareQuery(source, RowRestrictionMarker);
        return (fingerprint, entry);
    }

    /// <summary>A definition that does not read is logged as it is read, which is once per version, not per request.</summary>
    private T? Logged<T>(IPublishedContent node, Func<List<string>, T?> read) where T : class
    {
        var errors = new List<string>();
        var definition = read(errors);
        if (errors.Count > 0) logger.LogWarning("Published definition {Name} ({Key}) was ignored: {Errors}", node.Name, node.Key, string.Join(" ", errors));
        return definition;
    }

    private async Task LoadCoreAsync()
    {
        await sources.LoadAsync();
        reports = new(configured.CurrentValue.Reports, StringComparer.OrdinalIgnoreCase);
        nodes = new(StringComparer.OrdinalIgnoreCase);
        nodesByKey = [];
        using var reference = contexts.EnsureUmbracoContext();
        if (reference.UmbracoContext.Content is not { } cache) return;
        await foreach (var node in PublishedDefinitionNodes.OfType(cache, navigation, ReportAlias))
        {
            Func<string, object?> value = property => node.GetProperty(property)?.GetValue();
            var alias = Text(value, "alias");
            var ownsAlias = reportOwners.TryAdd(alias, node.Key);
            if (!ownsAlias) warnings.Hidden(node, alias);
            var selected = Text(value, "dataSource") is { Length: > 0 } selection ? data.ResolveSource(selection) : null;
            var report = runtime.Definition(node.Key, node.UpdateDate, () => Logged(node, errors => ReadReport(node.Key, node.Name, value, errors)), SourceVersion(selected));
            if (report is not null) nodesByKey.TryAdd(report.Key, report);
            if (!ownsAlias) continue;
            // An unavailable override cannot expose the configured seed's potentially broader dataset.
            if (report is null) { reports.Remove(alias); unavailableReports.Add(alias); }
            else if (nodes.TryAdd(report.Alias, report))
            {
                if (configured.CurrentValue.Reports.TryGetValue(report.Alias, out var seed))
                {
                    warnings.Replaced(report.Alias);
                    // Preserve the configured report's authorization so a content node cannot downgrade a built-in admin report.
                    // The cached report is shared by every request, so this request's catalog takes a copy that carries it.
                    if (seed.Authorization is not null && report.Definition.Authorization?.Policy != ReportAdministratorRequirement.Policy)
                    {
                        report = WithAuthorizationOf(report, seed);
                        nodes[report.Alias] = report;
                        nodesByKey[report.Key] = report;
                    }
                }
                reports[report.Alias] = report.Definition;
            }
        }
    }

    private static string Text(Func<string, object?> value, string property) => value(property)?.ToString()?.Trim() ?? "";

    /// <summary>A copy of a cached report with the authorization of <paramref name="seed"/>, leaving the cached definition as every other request reads it.</summary>
    internal static PublishedReport WithAuthorizationOf(PublishedReport report, ReportDefinition seed)
    {
        var definition = JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(report.Definition, IrJson.Options), IrJson.Options)!;
        definition.Authorization = seed.Authorization;
        return report with { Definition = definition };
    }
}

