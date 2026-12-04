using System.Collections.Concurrent;
using System.Collections.Frozen;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Forms;

internal sealed class PublishedFormBlocks(IContentTypeService? contentTypes)
{
    // The form's own blocks that no pack registers. Content, layout and field blocks answer RequiresGridAllowance false instead.
    internal static readonly FrozenSet<string> CoreAliases = new[] { "appActions",
        BlockDefinitionKeys.TabularAlias }.ToFrozenSet(StringComparer.Ordinal);
    // Reinstall preserves a site's renamed element when another type has claimed its original alias.
    private static readonly FrozenSet<Guid> CoreKeys = CoreAliases.Select(BlockDefinitionKeys.Key).ToFrozenSet();
    private readonly ConcurrentDictionary<string, BlockValue> grids = new(StringComparer.Ordinal);

    // Publishing validates the layout items in a form's own areas. A site-owned block elsewhere on the
    // page, including content inside a plugin's own property editor, belongs to its own renderer.
    public string? Problem(IPublishedContent page, IReadOnlyList<BlockGridItem> path, string? culture, IEnumerable<IAppBlockPlugin> plugins)
    {
        var form = path[^1];
        var installed = plugins.ToArray();
        var available = installed.Select(plugin => plugin.Alias).ToHashSet(StringComparer.Ordinal);
        // Shipped blocks that need no grid allowance, such as content and layouts, are known by their shipped keys too.
        var shipped = installed.Where(plugin => !plugin.RequiresGridAllowance).Select(plugin => plugin.Alias).ToHashSet(StringComparer.Ordinal);
        var shippedKeys = CoreKeys.Concat(shipped.Select(BlockDefinitionKeys.Key)).ToHashSet();
        var children = form.Areas.SelectMany(area => area).SelectMany(AreaItems).ToArray();
        bool Supported(string alias) => CoreAliases.Contains(alias) || available.Contains(alias);
        foreach (var child in children)
        {
            var alias = child.Content.ContentType.Alias;
            if (!shippedKeys.Contains(child.Content.ContentType.Key) && !Supported(alias))
                return $"The form contains an unsupported block ({alias}). Check its installed plugins.";
        }

        // A removed element type or grid allowance disappears from Umbraco's converted grid. Use its
        // native saved layout to distinguish a missing form control from an intentionally empty area.
        var pathKeys = path.Select(item => item.ContentKey).ToHashSet();
        var childKeys = children.Select(item => item.ContentKey).ToHashSet();
        foreach (var owner in path.SkipLast(1).Reverse().Select(item => item.Content).Append(page))
        foreach (var property in owner.Properties.Where(p => p.PropertyType.EditorAlias == "Umbraco.BlockGrid"))
        {
            if (property.GetValue(culture) is not BlockGridModel grid || !grid.Any(item => pathKeys.Contains(item.ContentKey))
                || property.GetSourceValue(culture)?.ToString() is not { Length: > 0 } source) continue;
            var value = grids.GetOrAdd(source, BlockValueSets.Parse);
            var layout = BlockValueSets.Layout(value).SelectMany(LayoutItems).FirstOrDefault(item => item.ContentKey == form.ContentKey);
            if (layout is null) continue;
            var missing = BlockValueSets.Children(layout).SelectMany(LayoutItems).Where(item => !childKeys.Contains(item.ContentKey)).ToArray();
            if (missing.Length == 0) return null;
            var data = value.ContentData.ToDictionary(item => item.Key);
            var configured = property.PropertyType.DataType.ConfigurationAs<BlockGridConfiguration>()?.Blocks;
            foreach (var item in missing)
            {
                if (!data.TryGetValue(item.ContentKey, out var block))
                    return $"The saved form layout refers to missing block data ({item.ContentKey}).";
                if (shippedKeys.Contains(block.ContentTypeKey)) continue;
                if (contentTypes?.Get(block.ContentTypeKey)?.Alias is not { } alias || !Supported(alias))
                    return $"The form requires an unavailable block type ({block.ContentTypeKey}). Check its installed plugins.";
                // Built-in content, fields and layouts follow the grid's native rendering. A plugin
                // may enforce submission rules through its rendered blocks, so its allowance matters.
                if (!CoreAliases.Contains(alias) && !shipped.Contains(alias) && configured?.Any(type => type.ContentElementTypeKey == block.ContentTypeKey) != true)
                    return $"The form contains a saved {alias} block that this grid no longer allows.";
                // A configured, supported block can be unpublished in this particular culture. Umbraco decides its exposure.
            }
            return null;
        }
        return null;
    }

    private static IEnumerable<BlockGridItem> AreaItems(BlockGridItem item) =>
        item.Areas.SelectMany(area => area).SelectMany(AreaItems).Prepend(item);

    private static IEnumerable<IBlockLayoutItem> LayoutItems(IBlockLayoutItem item) =>
        BlockValueSets.Children(item).SelectMany(LayoutItems).Prepend(item);
}
