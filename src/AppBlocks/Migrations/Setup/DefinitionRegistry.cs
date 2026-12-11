namespace AurorisNet.AppBlocks.Setup;

/// <summary>Records site-owned definitions and the allowed blocks the installer applies to the site’s data types.</summary>
public sealed class DefinitionRegistry
{
    internal int ReadyPublished;
    internal HashSet<Guid> SiteOwnedDefinitions { get; } = [];
    private readonly List<BlockGridAllowance> allowances = [];

    /// <summary>Grid and list allowances in registration order.</summary>
    public IReadOnlyList<BlockGridAllowance> Allowances => allowances;

    /// <summary>
    /// Leaves a package's definition to the site once it is installed, for a host that keeps a version of its own, such as the Forms
    /// container grid with the site's allowed blocks, and imports it with its other definitions. The installer creates the definition
    /// when it is missing and never resets it, at startup or in a Reinstall, and the Definitions screen leaves it out of what it
    /// reports as changed.
    /// </summary>
    public DefinitionRegistry SiteOwnsDefinition(params Guid[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys) SiteOwnedDefinitions.Add(key);
        return this;
    }

    /// <summary>
    /// Allows element type <paramref name="elementTypeAlias"/> in the site's Block Grid data type named <paramref name="blockGridDataTypeName"/>,
    /// once its definitions are installed, so a package's block can be placed on the site's pages without an editor configuring the grid by
    /// hand. Without <paramref name="areaKey"/> the block goes at the grid's root and in any area; with it, in that area only, named by key or
    /// alias, which also lists the block when the area allows only certain blocks. An element the data type already lists is left as the site
    /// configured it (except wiring <paramref name="settingsElementTypeAlias"/> if missing), and nothing is changed when either is missing.
    /// <see cref="BlockGridAllowances"/> applies it.
    /// </summary>
    public DefinitionRegistry AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, int columnSpan = 12, int rowSpan = 1, string? areaKey = null,
        string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockGridDataTypeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementTypeAlias);
        ArgumentOutOfRangeException.ThrowIfLessThan(columnSpan, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowSpan, 1);
        allowances.Add(new(blockGridDataTypeName, elementTypeAlias, columnSpan, rowSpan,
            string.IsNullOrWhiteSpace(areaKey) ? null : areaKey,
            SettingsElementTypeAlias: string.IsNullOrWhiteSpace(settingsElementTypeAlias) ? null : settingsElementTypeAlias,
            ColumnSpanOptions: columnSpanOptions));
        return this;
    }

    /// <summary>Allows a block in a grid identified by its stable Umbraco data type key.</summary>
    public DefinitionRegistry AllowInBlockGrid(Guid dataTypeKey, string elementTypeAlias, int columnSpan = 12, int rowSpan = 1,
        string? areaKey = null, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        AllowInBlockGrid(dataTypeKey.ToString(), elementTypeAlias, columnSpan, rowSpan, areaKey, settingsElementTypeAlias, columnSpanOptions);
        allowances[^1] = allowances[^1] with { DataTypeKey = dataTypeKey };
        return this;
    }

    /// <summary>Allows a grouped block in a grid identified by its stable Umbraco data type key.</summary>
    public DefinitionRegistry AllowInBlockGrid(Guid dataTypeKey, string elementTypeAlias, string blockGroupName, int columnSpan = 12,
        bool restrictToGroupAreas = false, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        AllowInBlockGrid(dataTypeKey.ToString(), elementTypeAlias, blockGroupName, columnSpan, restrictToGroupAreas, settingsElementTypeAlias, columnSpanOptions);
        allowances[^1] = allowances[^1] with { DataTypeKey = dataTypeKey };
        return this;
    }

    /// <summary>Adds a page block to a named group so layout areas allowing that group can offer it.</summary>
    public DefinitionRegistry AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, string blockGroupName)
        => AllowInBlockGrid(blockGridDataTypeName, elementTypeAlias, blockGroupName, 12);

    /// <summary>Registers a grouped block with its initial grid width. A restricted block is offered only in areas that explicitly allow its group.</summary>
    public DefinitionRegistry AllowInBlockGrid(string blockGridDataTypeName, string elementTypeAlias, string blockGroupName,
        int columnSpan, bool restrictToGroupAreas = false, string? settingsElementTypeAlias = null, int[]? columnSpanOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockGridDataTypeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementTypeAlias);
        ArgumentException.ThrowIfNullOrWhiteSpace(blockGroupName);
        ArgumentOutOfRangeException.ThrowIfLessThan(columnSpan, 1);
        allowances.Add(new(blockGridDataTypeName, elementTypeAlias, columnSpan, 1, Area: null, Group: blockGroupName,
            RestrictToGroupAreas: restrictToGroupAreas,
            SettingsElementTypeAlias: string.IsNullOrWhiteSpace(settingsElementTypeAlias) ? null : settingsElementTypeAlias,
            ColumnSpanOptions: columnSpanOptions));
        return this;
    }

    /// <summary>
    /// Allows element type <paramref name="elementTypeAlias"/> in the site's Block List data type named <paramref name="blockListDataTypeName"/>,
    /// optionally wiring <paramref name="settingsElementTypeAlias"/>.
    /// </summary>
    public DefinitionRegistry AllowInBlockList(string blockListDataTypeName, string elementTypeAlias, string? settingsElementTypeAlias = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockListDataTypeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementTypeAlias);
        allowances.Add(new(blockListDataTypeName, elementTypeAlias,
            SettingsElementTypeAlias: string.IsNullOrWhiteSpace(settingsElementTypeAlias) ? null : settingsElementTypeAlias));
        return this;
    }

}
