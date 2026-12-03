using System.Data.Common;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks;

public sealed class AppBlocksBuilder
{
    public ConnectionRegistry ConnectionRegistry { get; } = new();
    public DefinitionRegistry DefinitionRegistry { get; } = new();
    public KeySegmentContentTypes KeySegmentContentTypes { get; } = new();

    public IEnumerable<string> ConnectionNames => ConnectionRegistry.ConnectionNames;

    /// <inheritdoc cref="ConnectionRegistry.RegisterConnections"/>
    public void RegisterConnections(Action<string, Func<IServiceProvider, DbConnection>, DatabaseDialect?> register)
        => ConnectionRegistry.RegisterConnections(register);

    /// <summary>
    /// Keeps a connection name that a companion opens through its own factory, from being
    /// saved on the Connections screen, where a saved connection would take the name over.
    /// </summary>
    public AppBlocksBuilder ReserveConnectionName(string name)
    {
        ConnectionRegistry.ReserveConnectionName(name);
        return this;
    }

    /// <summary>
    /// Gives the nodes of a companion's definition document type, such as a report definition, a URL segment of their own key, as data
    /// source nodes have, so a node named like a page can never take that page's URL.
    /// </summary>
    public AppBlocksBuilder AddKeySegmentContentType(string alias)
    {
        KeySegmentContentTypes.Add(alias);
        return this;
    }

    /// <summary>
    /// Leaves a package's definition to the site once it is installed, for a host that keeps a version of its own, such as the Forms
    /// container grid with the site's allowed blocks, and imports it with its other definitions. The installer creates the definition
    /// when it is missing and never resets it, at startup or in a Reinstall, and the Definitions screen leaves it out of what it
    /// reports as changed.
    /// </summary>
    public AppBlocksBuilder SiteOwnsDefinition(params Guid[] keys)
    {
        DefinitionRegistry.SiteOwnsDefinition(keys);
        return this;
    }

    /// <summary>
    /// Allows element type <paramref name="elementTypeAlias"/> in the site's Block Grid data type named <paramref name="blockGridDataTypeName"/>,
    /// once its definitions are installed, so a package's block can be placed on the site's pages without an editor configuring the grid by
    /// hand. Without <paramref name="areaKey"/> the block goes at the grid's root and in any area; with it, in that area only, named by key or
    /// alias, which also lists the block when the area allows only certain blocks. An element the data type already lists is left as the site
    /// configured it (except wiring <paramref name="settingsElementTypeAlias"/> if missing), and nothing is changed when either is missing.
    /// <see cref="Setup.BlockGridAllowances"/> applies it.
    /// </summary>
    public AppBlocksBuilder AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, int columnSpan = 12, int rowSpan = 1, string? areaKey = null,
        string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        DefinitionRegistry.AllowInBlockGrid(blockGridDataTypeName, elementTypeAlias, columnSpan, rowSpan, areaKey, settingsElementTypeAlias, columnSpanOptions);
        return this;
    }

    /// <summary>Allows a block in a grid identified by its stable Umbraco data type key.</summary>
    public AppBlocksBuilder AllowInBlockGrid(Guid dataTypeKey, string elementTypeAlias, int columnSpan = 12, int rowSpan = 1,
        string? areaKey = null, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        DefinitionRegistry.AllowInBlockGrid(dataTypeKey, elementTypeAlias, columnSpan, rowSpan, areaKey, settingsElementTypeAlias, columnSpanOptions);
        return this;
    }

    /// <summary>Allows a grouped block in a grid identified by its stable Umbraco data type key.</summary>
    public AppBlocksBuilder AllowInBlockGrid(Guid dataTypeKey, string elementTypeAlias, string blockGroupName, int columnSpan = 12,
        bool restrictToGroupAreas = false, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        DefinitionRegistry.AllowInBlockGrid(dataTypeKey, elementTypeAlias, blockGroupName, columnSpan, restrictToGroupAreas, settingsElementTypeAlias, columnSpanOptions);
        return this;
    }

    /// <summary>Adds a page block to a named group so layout areas allowing that group can offer it.</summary>
    public AppBlocksBuilder AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, string blockGroupName)
    {
        DefinitionRegistry.AllowInBlockGrid(blockGridDataTypeName, elementTypeAlias, blockGroupName);
        return this;
    }

    /// <summary>Registers a grouped block with its initial grid width. A restricted block is offered only in areas that explicitly allow its group.</summary>
    public AppBlocksBuilder AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, string blockGroupName,
        int columnSpan, bool restrictToGroupAreas = false, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        DefinitionRegistry.AllowInBlockGrid(blockGridDataTypeName, elementTypeAlias, blockGroupName, columnSpan, restrictToGroupAreas, settingsElementTypeAlias, columnSpanOptions);
        return this;
    }

    /// <summary>
    /// Allows element type <paramref name="elementTypeAlias"/> in the site's Block List data type named <paramref name="blockListDataTypeName"/>,
    /// optionally wiring <paramref name="settingsElementTypeAlias"/>.
    /// </summary>
    public AppBlocksBuilder AllowInBlockList(string blockListDataTypeName, string elementTypeAlias, string? settingsElementTypeAlias = null)
    {
        DefinitionRegistry.AllowInBlockList(blockListDataTypeName, elementTypeAlias, settingsElementTypeAlias);
        return this;
    }

    public AppBlocksBuilder AddConnection(string name, Func<IServiceProvider, DbConnection> factory, DatabaseDialect? dialect = null)
    {
        ConnectionRegistry.AddConnection(name, factory, dialect);
        return this;
    }

    /// <inheritdoc cref="ApplicationDatabase.AddApplicationDatabase"/>
    public AppBlocksBuilder AddApplicationDatabase(string name, ApplicationSchema? schema = null, string? defaultFile = null)
    {
        ConnectionRegistry.AddApplicationDatabase(name, schema, defaultFile);
        return this;
    }
}
