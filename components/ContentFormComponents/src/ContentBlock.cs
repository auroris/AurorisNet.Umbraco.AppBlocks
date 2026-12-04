using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.ContentFormComponents;

/// <summary>
/// A block that carries content rather than data. Rich text and raw HTML render where they sit, CSS and JavaScript once for the
/// whole page, in its head and at the end of its body. None binds to a form's resource, so a form renders it where it was saved.
/// </summary>
internal sealed class ContentBlock(string alias, string view, bool occupiesCell) : IAppBlockPlugin
{
    private const string Views = "~/Views/Partials/ApplicationBlocks/";

    /// <summary>Raw HTML supplies its own elements, and CSS and JavaScript show nothing where they sit, so only rich text takes a grid cell.</summary>
    public static IReadOnlyList<ContentBlock> All { get; } = [
        new(BlockDefinitionKeys.RichTextAlias, Views + "RichText.cshtml", occupiesCell: true),
        new(BlockDefinitionKeys.HtmlAlias, Views + "Html.cshtml", occupiesCell: false),
        new(BlockDefinitionKeys.CssAlias, Views + "Css.cshtml", occupiesCell: false),
        new(BlockDefinitionKeys.ScriptAlias, Views + "Script.cshtml", occupiesCell: false),
    ];

    public string Alias => alias;
    public string ViewPath => view;
    public bool RequiresUser => false;
    public bool RequiresGridAllowance => false;
    public bool OccupiesCell(IPublishedElement block) => occupiesCell;
    public void Validate(JsonElement block, List<string> errors) { }
    public void Validate(AppBlockValidation block) { }
}
