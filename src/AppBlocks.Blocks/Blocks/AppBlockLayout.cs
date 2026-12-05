using Umbraco.Cms.Core.Models.Blocks;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Placement of individual blocks in a shared grid.</summary>
public static class AppBlockLayout
{
    /// <summary>
    /// The span of a block in a grid <paramref name="columns"/> wide. A field's width, when set, replaces the
    /// span the backoffice gives the block, and is capped at the grid, so a width chosen for a twelve-column
    /// fieldset still fits a field placed straight into a six-column area.
    /// </summary>
    public static int ItemSpan(BlockGridItem item, int columns) => ItemSpan(item.ColumnSpan, AppBlockField.Width(item.Content), columns);

    public static int ItemSpan(int columnSpan, int? width, int columns) => width is { } set ? Math.Clamp(set, 1, Math.Max(columns, 1)) : columnSpan;

    /// <summary>
    /// Whether the grid wraps this block in a layout item. A block answers for itself through <see cref="IAppBlockPlugin.OccupiesCell"/>:
    /// hidden fields need none, raw HTML supplies its own elements, and assets and invisible anti-spam blocks show nothing.
    /// </summary>
    public static bool OccupiesCell(BlockGridItem item) => OccupiesCell(item, []);

    public static bool OccupiesCell(BlockGridItem item, IEnumerable<IAppBlockPlugin> plugins)
        => plugins.FirstOrDefault(plugin => plugin.Alias == item.Content.ContentType.Alias)?.OccupiesCell(item.Content) ?? true;
}
