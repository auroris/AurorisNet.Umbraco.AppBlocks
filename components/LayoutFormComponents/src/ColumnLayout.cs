using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.Blocks;

namespace AurorisNet.AppBlocks.LayoutFormComponents;

internal sealed record ColumnLayout(string Alias, string Modifier, int Columns, IReadOnlyList<(BlockGridArea Area, int Span)> Areas)
{
    public static ColumnLayout Prepare(BlockGridItem item)
    {
        var alias = item.Content.ContentType.Alias;
        var twoColumns = alias is AppBlocksAliases.AppColumns or AppBlocksAliases.AppFormColumns;
        var modifier = alias switch {
            AppBlocksAliases.AppFullWidth or AppBlocksAliases.AppFormFullWidth => "full-width",
            _ when twoColumns => "two-columns",
            AppBlocksAliases.AppThreeColumns or AppBlocksAliases.AppFormThreeColumns => "three-columns",
            _ => alias,
        };
        var areas = item.Areas.Select(area => (Area: area, Span: area.ColumnSpan)).ToArray();
        if (twoColumns && areas.Length == 2)
        {
            // Invalid or absent splits use Umbraco's configured spans, including pages saved before splits existed.
            var parts = item.Settings?.Value<string>("split")?.Split('/', StringSplitOptions.TrimEntries);
            if (parts is [var first, var second] && int.TryParse(first, out var left) && int.TryParse(second, out var right)
                && left > 0 && right > 0 && left + right == (item.AreaGridColumns ?? 12))
            {
                areas[0].Span = left;
                areas[1].Span = right;
            }
            modifier += $" ah-layout--split-{areas[0].Span}-{areas[1].Span}";
        }
        return new(alias, modifier, item.AreaGridColumns ?? item.GridColumns ?? 12, areas);
    }
}
