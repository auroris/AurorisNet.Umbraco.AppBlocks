using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <summary>Who may read a report definition, using the choices in the Umbraco editor.</summary>
public enum ReportAccess { SignedInAccounts, SpecificGroups, Administrators }

/// <summary>Editor properties shared by reports backed by a published data source and reports backed by SQL.</summary>
public sealed record ReportDefinitionSpec(string Alias, string Title, ReportAccess Access)
{
    public IReadOnlyList<Guid> AccessGroups { get; init; } = [];
    public IReadOnlyList<string> Controls { get; init; } = [];
    public int? MaxRows { get; init; }
    public int? DefaultPageSize { get; init; }
    public int? MaxPageSize { get; init; }
}

/// <summary>Report definition nodes installed with the site's other owned content.</summary>
public static class OwnedReports
{
    public static OwnedNode FromDataSource(Guid key, string name, Guid parent, ReportDefinitionSpec report, Guid source)
        => Node(key, name, parent, report, AppBlockValues.Udi(source), null, null);

    public static OwnedNode FromSql(Guid key, string name, Guid parent, ReportDefinitionSpec report, string connection, string sql)
        => Node(key, name, parent, report, null, connection, sql);

    private static OwnedNode Node(Guid key, string name, Guid parent, ReportDefinitionSpec report, string? source, string? connection, string? sql)
    {
        var access = report.Access switch {
            ReportAccess.SignedInAccounts when report.AccessGroups.Count == 0 => "Signed-in accounts",
            ReportAccess.SignedInAccounts => throw new ArgumentException("Use SpecificGroups access to restrict this report to member groups.", nameof(report)),
            ReportAccess.SpecificGroups when report.AccessGroups.Count > 0 && !report.AccessGroups.Contains(Guid.Empty) => PublishedReportCatalog.SpecificGroups,
            ReportAccess.SpecificGroups => throw new ArgumentException("Select at least one member group for this report.", nameof(report)),
            ReportAccess.Administrators when report.AccessGroups.Count == 0 => PublishedReportCatalog.Administrators,
            ReportAccess.Administrators => throw new ArgumentException("Report administrators access does not take member groups.", nameof(report)),
            _ => throw new ArgumentOutOfRangeException(nameof(report), report.Access, "Unknown report access."),
        };
        return new(key, name, AppBlocksAliases.ReportDefinition, new Dictionary<string, object?> {
            ["alias"] = report.Alias, ["title"] = report.Title, ["access"] = access,
            ["accessGroups"] = string.Join(",", report.AccessGroups), ["controls"] = string.Join(" ", report.Controls),
            ["defaultPageSize"] = report.DefaultPageSize, ["maxPageSize"] = report.MaxPageSize,
            ["options"] = report.MaxRows is { } maxRows ? JsonSerializer.Serialize(new { maxRows }) : null,
            ["dataSource"] = source, ["connection"] = connection, ["sql"] = sql,
        }, parent);
    }

    /// <summary>Builds the JSON for an appReport block's starting view over the definition's base table.</summary>
    public static string StartingView(IReadOnlyList<string>? columns = null, IReadOnlyDictionary<string, string>? labels = null,
        IReadOnlyList<SortRule>? sorts = null, IReadOnlyList<FilterRule>? filters = null)
    {
        var operations = new List<TableComposable>();
        if (columns is { Count: > 0 }) operations.Add(new() { Kind = "select", Columns = [.. columns] });
        if (labels is { Count: > 0 }) operations.Add(new() { Kind = "labels", Labels = new(labels) });
        if (sorts is { Count: > 0 }) operations.Add(new() { Kind = "sort", Sorts = [.. sorts] });
        if (filters is { Count: > 0 }) operations.Add(new() { Kind = "filter", Filters = [.. filters] });
        var state = new ReportState {
            ActiveTable = "base",
            Tables = new() { ["base"] = new ReportTable { From = "definition", Composables = operations } },
        };
        return JsonSerializer.Serialize(state, IrJson.Options);
    }
}
