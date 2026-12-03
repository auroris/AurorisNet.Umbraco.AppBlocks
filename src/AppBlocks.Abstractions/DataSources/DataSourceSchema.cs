namespace AurorisNet.AppBlocks.DataSources;

/// <summary>Aliases of the data source document types and their properties, shared by the export, the reader and the docs.</summary>
public static class DataSourceSchema
{
    /// <summary>The root that holds data sources: no template, allowed at root, never routed.</summary>
    public const string RootAlias = AurorisNet.AppBlocks.Blocks.AppBlocksAliases.DataSources;
    /// <summary>A data source that reads and writes one table or SELECT through a registered connection.</summary>
    public const string SqlAlias = AurorisNet.AppBlocks.Blocks.AppBlocksAliases.SqlDataSource;
}
