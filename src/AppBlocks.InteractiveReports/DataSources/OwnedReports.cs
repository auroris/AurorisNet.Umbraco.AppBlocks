using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <summary>Report definition nodes installed with the site's other owned content.</summary>
public static class OwnedReports
{
    public static OwnedNode FromDataSource(Guid key, string name, Guid parent, string alias, Guid source)
        => new(key, name, AppBlocksAliases.ReportDefinition, new Dictionary<string, object?> {
            ["alias"] = alias, ["dataSource"] = AppBlockValues.Udi(source), ["connection"] = null, ["sql"] = null,
        }, parent);

    public static OwnedNode FromSql(Guid key, string name, Guid parent, string alias, string connection, string sql)
        => new(key, name, AppBlocksAliases.ReportDefinition, new Dictionary<string, object?> {
            ["alias"] = alias, ["dataSource"] = null, ["connection"] = connection, ["sql"] = sql,
        }, parent);
}
