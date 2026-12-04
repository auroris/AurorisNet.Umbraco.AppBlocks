using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.LayoutFormComponents;

/// <summary>
/// A block that only arranges other blocks: the page and form column layouts, the two regions and the fieldset. It binds to no
/// field, so a form renders it where it was saved and validates what it holds.
/// </summary>
internal sealed class LayoutBlock(string alias, string view) : IAppBlockPlugin
{
    private const string Views = "~/Views/Partials/ApplicationBlocks/";

    /// <summary>Page and form column layouts share one view, as do the two regions.</summary>
    public static IReadOnlyList<LayoutBlock> All { get; } = [
        .. BlockDefinitionKeys.ColumnLayoutAliases.Select(alias => new LayoutBlock(alias, Views + "Layout.cshtml")),
        new(BlockDefinitionKeys.RegionAlias, Views + "Region.cshtml"),
        new(BlockDefinitionKeys.FormRegionAlias, Views + "Region.cshtml"),
        new(AppBlocksAliases.AppFieldset, Views + "Fieldset.cshtml"),
    ];

    public string Alias => alias;
    public string ViewPath => view;
    public bool RequiresUser => false;
    public bool RequiresGridAllowance => false;
    public void Validate(JsonElement block, List<string> errors) { }
    public void Validate(AppBlockValidation block) { }
}
