using System.Text.Json;
using AurorisNet.AppBlocks.BasicFormComponents;
using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The blocks that AddAppBlocks registers from its default packs, for a validator or a form built without a site. The content and
/// layout blocks are stand-ins that answer what publishing asks of the real ones; the field blocks are the field packs' own, because
/// they decide what their fields accept. Each pack's own tests render the real ones.
/// </summary>
public static class ShippedBlocks
{
    public static IReadOnlyList<IAppBlockPlugin> ContentAndLayout { get; } = [.. new[] {
            BlockDefinitionKeys.RichTextAlias, BlockDefinitionKeys.HtmlAlias, BlockDefinitionKeys.CssAlias, BlockDefinitionKeys.ScriptAlias,
            BlockDefinitionKeys.RegionAlias, BlockDefinitionKeys.FormRegionAlias, AppBlocksAliases.AppFieldset,
        }.Concat(BlockDefinitionKeys.ColumnLayoutAliases).Select(alias => new StandIn(alias))];

    /// <summary>The field blocks and the Email link block of the two field packs, in the order AddAppBlocks registers them.</summary>
    public static IReadOnlyList<IAppBlockPlugin> Fields { get; } = [.. BasicFormComponentsExtensions.Blocks, .. BasicListFormComponentsExtensions.Blocks];

    /// <summary>Every block a default pack registers, as a site built with AddAppBlocks has them.</summary>
    public static IReadOnlyList<IAppBlockPlugin> All { get; } = [.. ContentAndLayout, .. Fields];

    public static IServiceCollection AddShippedBlocks(this IServiceCollection services)
    {
        foreach (var block in All) services.AddSingleton(block);
        return services;
    }

    private sealed class StandIn(string alias) : IAppBlockPlugin
    {
        public string Alias => alias;
        public string ViewPath => "~/Views/Partials/ApplicationBlocks/" + alias + ".cshtml";
        public bool RequiresUser => false;
        public bool RequiresGridAllowance => false;
        public void Validate(JsonElement block, List<string> errors) { }
    }
}
