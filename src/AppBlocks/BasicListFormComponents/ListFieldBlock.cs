using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.BasicListFormComponents;

/// <summary>The control a list field block renders inside its form's frame.</summary>
internal enum ListControl { Select, SearchSelect, Shuttle }

/// <summary>
/// A field block that offers choices: the field's own, or those of a published list of values. A Shuttle holds an ordered selection
/// as one line of CSV, and a Searchable select does so when it allows several values; a Searchable select may also accept text the
/// person types.
/// </summary>
internal sealed class ListFieldBlock(string alias, ListControl control) : IAppFieldBlock
{
    public const string View = "~/Views/Partials/ApplicationBlocks/ListField.cshtml";

    public static IReadOnlyList<ListFieldBlock> All { get; } = [
        new(AppBlocksAliases.AppSelect, ListControl.Select),
        new(BlockDefinitionKeys.SearchSelectAlias, ListControl.SearchSelect),
        new(BlockDefinitionKeys.ShuttleAlias, ListControl.Shuttle),
    ];

    public string Alias => alias;
    public string ViewPath => View;
    public bool RequiresUser => false;
    public bool RequiresGridAllowance => false;
    public AppFieldPresentation PrepareControl(string id, IPublishedElement block, string? culture, PathString pathBase) => new ListFieldPresentation(control switch {
        ListControl.SearchSelect => id + "-picker",
        ListControl.Shuttle => id + "-available",
        _ => id,
    }, control, AppBlockSettings.Of(block));

    public bool OffersChoices => true;

    public bool StoresMultipleValues(AppBlockSettings settings)
        => control == ListControl.Shuttle || control == ListControl.SearchSelect && settings.Flag(AppBlockField.MultipleAlias);

    public bool AllowsFreeText(AppBlockSettings settings) => control == ListControl.SearchSelect && settings.Flag(AppBlockField.FreeTextAlias);

    public string Kind(FormField field, AppBlockSettings settings) => control == ListControl.Shuttle ? "shuttle" : StoresMultipleValues(settings) ? "csv" : field.Kind;

    /// <summary>
    /// Several values are a line of text, so they need a text field; free text needs a text field, or a number field for one value;
    /// otherwise the choices come from a list of values, which may bind a number field, or from the field's own choices.
    /// </summary>
    public bool Accepts(FormField field, AppBlockSettings settings)
    {
        var hasListOfValues = !string.IsNullOrWhiteSpace(settings.Text("listOfValues"));
        if (AllowsFreeText(settings)) return field.Kind == "text" || !StoresMultipleValues(settings) && field.Kind == "number";
        if (StoresMultipleValues(settings)) return field.Kind == "text" && (hasListOfValues || field.Choices is { Count: > 0 });
        return hasListOfValues ? field.Kind is "text" or "number" : field.Kind == "text" && field.Choices is { Count: > 0 };
    }

    /// <summary>A hidden field renders as a hidden input with no grid cell around it.</summary>
    public bool OccupiesCell(IPublishedElement block) => !AppBlockField.IsHidden(block);


    public void Validate(AppBlockValidation block)
    {
        if (block.Form is null) { block.Errors.Add("Fields and form actions must be placed inside a form."); return; }
        if (control == ListControl.SearchSelect && block.Text(AppBlockField.MaxOptionsAlias).Trim() is { Length: > 0 } maxOptions
            && (!int.TryParse(maxOptions, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var maxCount) || maxCount < 0))
            block.Errors.Add($"The maximum visible choices for '{block.Text("field")}' must be a whole number of 0 or more.");
    }

    /// <summary>
    /// Maximum matching choices shown in a Searchable select dropdown: <see cref="AppBlockField.DefaultMaxOptions"/> when unset,
    /// <see langword="null"/> when explicitly 0 (show all loaded choices), or the configured positive count.
    /// </summary>
    public static int? MaxOptions(IPublishedElement block)
    {
        var raw = block.GetProperty(AppBlockField.MaxOptionsAlias)?.GetSourceValue()?.ToString()?.Trim();
        if (string.IsNullOrEmpty(raw)) return AppBlockField.DefaultMaxOptions;
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var count) && count >= 0
            ? count == 0 ? null : count
            : AppBlockField.DefaultMaxOptions;
    }
}
