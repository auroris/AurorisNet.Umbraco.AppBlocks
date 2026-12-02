using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>Editor properties for a package-owned SQL data source. Group keys are Umbraco member group keys.</summary>
public sealed record SqlDataSourceSpec(string Alias, string Connection, string Source, DataSourceAccess Access)
{
    public IReadOnlyList<string> KeyColumns { get; init; } = [];
    public IReadOnlyList<Guid> ReadGroups { get; init; } = [];
    public IReadOnlyList<Guid> WriteGroups { get; init; } = [];
    public string? RowRestriction { get; init; }
    public bool AllowInsert { get; init; }
    public bool AllowUpdate { get; init; }
    public bool AllowDelete { get; init; }
    public bool AllowAnonymousWrites { get; init; }
    public DataSourceConcurrency Concurrency { get; init; }
    public DataSourceDateTimes DateTimes { get; init; }
    public string? Handler { get; init; }
    public string? Mapping { get; init; }
    public string? InsertDefaults { get; init; }
}

/// <summary>Constructs the property values Umbraco stores for package-owned nodes.</summary>
public static class OwnedNodes
{
    public static OwnedNode SqlDataSource(Guid key, string name, Guid parent, SqlDataSourceSpec spec)
        => new(key, name, AppBlocksAliases.SqlDataSource, new Dictionary<string, object?> {
            ["alias"] = spec.Alias, ["connection"] = spec.Connection, ["source"] = spec.Source,
            ["keyColumns"] = string.Join(",", spec.KeyColumns), ["access"] = StoredAccess(spec.Access),
            ["readGroups"] = string.Join(",", spec.ReadGroups), ["writeGroups"] = string.Join(",", spec.WriteGroups),
            ["rowRestriction"] = spec.RowRestriction, ["allowInsert"] = spec.AllowInsert ? 1 : 0,
            ["allowUpdate"] = spec.AllowUpdate ? 1 : 0, ["allowDelete"] = spec.AllowDelete ? 1 : 0,
            ["allowAnonymousWrites"] = spec.AllowAnonymousWrites ? 1 : 0, ["concurrencyMode"] = spec.Concurrency.ToString(),
            ["dateTimeMode"] = spec.DateTimes.ToString(), ["handler"] = spec.Handler, ["mapping"] = spec.Mapping, ["insertDefaults"] = spec.InsertDefaults,
        }, parent);

    public static OwnedNode ListOfValues(Guid key, string name, Guid parent, string alias, Guid source, string displayColumn, string valueColumn, int maximumRows = 1000)
        => new(key, name, AppBlocksAliases.ListOfValues, new Dictionary<string, object?> {
            ["alias"] = alias, ["dataSource"] = AppBlockValues.Udi(source), ["displayColumn"] = displayColumn,
            ["valueColumn"] = valueColumn, ["maximumRows"] = maximumRows,
        }, parent);

    public static OwnedNode ApiEndpoint(Guid key, string name, Guid parent, string alias, string route, Guid source,
        ApiEndpointShape shape = ApiEndpointShape.Collection, string? orderBy = null, IReadOnlyList<string>? queryParameters = null)
        => new(key, name, AppBlocksAliases.ApiEndpoint, new Dictionary<string, object?> {
            ["alias"] = alias, ["route"] = route, ["dataSource"] = AppBlockValues.Udi(source), ["shape"] = shape.ToString(),
            ["connection"] = null, ["sql"] = null, ["rowRestriction"] = null, ["access"] = null, ["readGroups"] = null,
            ["orderBy"] = orderBy, ["queryParameters"] = string.Join(",", queryParameters ?? []),
        }, parent);
    /// <summary>An endpoint that runs its own SQL with the selected access and member groups.</summary>
    public static OwnedNode SqlApiEndpoint(Guid key, string name, Guid parent, string alias, string route, string connection,
        string sql, DataSourceAccess access, IReadOnlyList<Guid>? readGroups = null, string? rowRestriction = null,
        ApiEndpointShape shape = ApiEndpointShape.Collection, string? orderBy = null, IReadOnlyList<string>? queryParameters = null)
        => new(key, name, AppBlocksAliases.ApiEndpoint, new Dictionary<string, object?> {
            ["alias"] = alias, ["route"] = route, ["dataSource"] = null, ["connection"] = connection, ["sql"] = sql,
            ["shape"] = shape.ToString(), ["orderBy"] = orderBy, ["queryParameters"] = string.Join(",", queryParameters ?? []),
            ["access"] = StoredAccess(access), ["readGroups"] = string.Join(",", readGroups ?? []), ["rowRestriction"] = rowRestriction,
        }, parent);

    private static string StoredAccess(DataSourceAccess access) => access switch {
        DataSourceAccess.Public => "Public", DataSourceAccess.NotPublic => "Not public",
        DataSourceAccess.SpecificGroups => "Specific groups", _ => throw new ArgumentOutOfRangeException(nameof(access)),
    };
}
