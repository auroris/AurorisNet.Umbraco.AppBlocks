using System.Text.Json;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>
/// A block that binds one field of its form's resource through its <c>field</c> property, such as a text box or a select. The form
/// renders the field's frame, its label, required mark, help text and error line, and renders the block's view inside it with an
/// <c>AppFieldControl</c> as its model. The members below answer what the form engine asks of a field block when it resolves,
/// validates and saves a form, so a field pack carries its own rules.
/// </summary>
public interface IAppFieldBlock : IAppBlockPlugin
{
    /// <summary>Prepares the visible control before the form writes its label. A simple control uses the supplied id.</summary>
    AppFieldPresentation PrepareControl(string id, IPublishedElement block, string? culture, PathString pathBase) => new(id);

    /// <summary>Whether the block can bind <paramref name="field"/> with these settings, such as a number box a number field.</summary>
    bool Accepts(FormField field, AppBlockSettings settings);

    /// <summary>Whether a value submitted through the block may change the record. A block that only shows its field answers false.</summary>
    bool Writes => true;

    /// <summary>Whether the block offers choices: the field's own, or those of the list of values its <c>listOfValues</c> property names.</summary>
    bool OffersChoices => false;

    /// <summary>Whether a value holds several items, written as one line of CSV.</summary>
    bool StoresMultipleValues(AppBlockSettings settings) => false;

    /// <summary>Whether a value may be text the person typed in place of one of the choices.</summary>
    bool AllowsFreeText(AppBlockSettings settings) => false;

    /// <summary>
    /// Why a submitted value is refused beyond the checks its field's kind makes, or null to accept it. The form makes this check
    /// first, so a refused value reports this message alone.
    /// </summary>
    string? Check(JsonElement value) => null;

    /// <summary>The kind the page runtime reads from the field's <c>data-kind</c> attribute: the field's kind, or <c>csv</c> for several values.</summary>
    string Kind(FormField field, AppBlockSettings settings) => StoresMultipleValues(settings) ? "csv" : field.Kind;

    /// <summary>The kind of value the block edits when no resource describes its field, as the form inventory lists it.</summary>
    string ValueKind => "text";
}

/// <summary>The label target agreed by the form and its control. A field pack can also carry control-specific view data here.</summary>
public class AppFieldPresentation(string? labelFor)
{
    /// <summary>The id of the labelable element, or null when the control supplies its own accessible name.</summary>
    public string? LabelFor { get; } = labelFor;
}

/// <summary>
/// The saved properties of one block, read the same way from a published element and from a block value being validated before it
/// is published.
/// </summary>
public abstract class AppBlockSettings
{
    /// <summary>The text of a property, or an empty string when it is unset.</summary>
    public abstract string Text(string alias);

    /// <summary>Whether a true/false property is set.</summary>
    public abstract bool Flag(string alias);

    /// <summary>The settings of a published block.</summary>
    public static AppBlockSettings Of(IPublishedElement block) => new Published(block);

    /// <summary>The settings of a block in a saved block value, as publishing validates it.</summary>
    public static AppBlockSettings Of(BlockItemData block) => new Saved(block);

    private sealed class Published(IPublishedElement block) : AppBlockSettings
    {
        public override string Text(string alias) => block.Value<string>(alias) ?? "";
        public override bool Flag(string alias) => block.Value<bool>(alias);
    }

    private sealed class Saved(BlockItemData block) : AppBlockSettings
    {
        public override string Text(string alias) => BlockValueSets.Text(block, alias);
        public override bool Flag(string alias) => Text(alias) is "true" or "True" or "1";
    }
}
