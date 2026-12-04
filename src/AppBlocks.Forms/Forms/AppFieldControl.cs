using AurorisNet.AppBlocks.Blocks;
using Microsoft.AspNetCore.Html;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>
/// What a form hands a field block's view: the field it binds and what the form decided about it. The form renders the frame, the
/// label, required mark, help text and error line, around the view, which writes the field's control and nothing of the frame.
/// </summary>
public sealed class AppFieldControl
{
    /// <summary>The block as the grid renders it, with its page and form.</summary>
    public required AppBlockView View { get; init; }

    /// <summary>The registered block that renders this control.</summary>
    public required IAppFieldBlock FieldBlock { get; init; }

    /// <summary>The resource field the block binds.</summary>
    public required FormField Field { get; init; }

    /// <summary>The control's element id. The frame's label is <c>{Id}-label</c>, its help <c>{Id}-help</c> and its error line <c>{Id}-error</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The field's key, which the control writes as its <c>name</c> and <c>data-field</c>.</summary>
    public required string Binding { get; init; }

    /// <summary>The kind the page runtime reads, as <see cref="IAppFieldBlock.Kind"/> answers it.</summary>
    public required string Kind { get; init; }

    /// <summary>The block's label, or the field's when the block has none.</summary>
    public required string Label { get; init; }

    public string? Placeholder { get; init; }

    /// <summary>Whether the form never writes the field: its link field, a read-only field, a read-only block or a block that does not write.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Whether a Security or Read Only condition locked the field for this caller.</summary>
    public bool Locked { get; init; }

    public bool Required { get; init; }

    /// <summary>Whether a value holds several items, as <see cref="IAppFieldBlock.StoresMultipleValues"/> answers it.</summary>
    public bool Multiple { get; init; }

    /// <summary>The <c>data-default</c> attribute with the default the server resolved, or nothing when the block has none.</summary>
    public IHtmlContent DefaultAttribute { get; init; } = HtmlString.Empty;

    /// <summary>The culture the page renders in, when it varies.</summary>
    public string? Culture { get; init; }

    /// <summary>The field pack's presentation, prepared before the form writes the frame.</summary>
    public required AppFieldPresentation Presentation { get; init; }

    /// <summary>The element the frame's label points at, or null when the control has no label target.</summary>
    public string? LabelFor => Presentation.LabelFor;

    /// <summary>The form the field belongs to.</summary>
    public FormDefinition Form => View.Form!;

    /// <summary>The block's published properties.</summary>
    public IPublishedElement Content => View.Block.Content;
}
