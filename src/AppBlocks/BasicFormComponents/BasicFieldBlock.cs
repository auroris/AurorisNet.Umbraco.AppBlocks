using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.BasicFormComponents;

/// <summary>The control a basic field block renders inside its form's frame.</summary>
internal enum BasicControl { Input, TextArea, Color, Display }

internal sealed class BasicFieldPresentation(string id, BasicControl control, string inputType, string? linkTemplate)
    : AppFieldPresentation(linkTemplate is null ? id : null)
{
    public BasicControl Control { get; } = control;
    public string InputType { get; } = inputType;
    public string? LinkTemplate { get; } = linkTemplate;
}

/// <summary>
/// A field block that edits or shows one value of its form's record: a text box, text area, number, date, time, date and time,
/// checkbox, color or display value. Each accepts fields of one kind, which is also the kind the form inventory gives a field no
/// resource describes; a display value accepts any field and never writes it.
/// </summary>
internal sealed class BasicFieldBlock(string alias, BasicControl control, string valueKind, string inputType = "text") : IAppFieldBlock
{
    public const string View = "~/Views/Partials/ApplicationBlocks/BasicField.cshtml";

    public static IReadOnlyList<BasicFieldBlock> All { get; } = [
        new(AppBlocksAliases.AppText, BasicControl.Input, "text"),
        new(AppBlocksAliases.AppTextArea, BasicControl.TextArea, "text"),
        new(BlockDefinitionKeys.ColorAlias, BasicControl.Color, "text"),
        new(AppBlocksAliases.AppNumber, BasicControl.Input, "number", "number"),
        new(AppBlocksAliases.AppDate, BasicControl.Input, "date", "date"),
        new(AppBlocksAliases.AppTime, BasicControl.Input, "time", "time"),
        new(AppBlocksAliases.AppDateTime, BasicControl.Input, "datetime", "datetime-local"),
        new(AppBlocksAliases.AppCheckbox, BasicControl.Input, "checkbox", "checkbox"),
        new(AppBlocksAliases.AppDisplay, BasicControl.Display, "text"),
    ];

    public string Alias => alias;
    public string ViewPath => View;
    public bool RequiresUser => false;
    public bool RequiresGridAllowance => false;
    public AppFieldPresentation PrepareControl(string id, IPublishedElement block, string? culture, PathString pathBase)
        => new BasicFieldPresentation(id, control, inputType, control == BasicControl.Display ? BlockLinkTemplate.Read(block, culture, pathBase)?.Trim() : null);
    public string ValueKind => valueKind;
    public bool Writes => control != BasicControl.Display;

    public bool Accepts(FormField field, AppBlockSettings settings) => control == BasicControl.Display || field.Kind == valueKind;

    /// <summary>A color is empty or six hexadecimal digits after a #, which the native color input can show.</summary>
    public string? Check(JsonElement value)
        => control == BasicControl.Color && value.ValueKind != JsonValueKind.Null
            && (value.ValueKind != JsonValueKind.String || value.GetString() is { Length: > 0 } color
                && (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(char.IsAsciiHexDigit)))
            ? VisitorText.Text["fieldColor", "Enter a color in #RRGGBB format, such as #2a5d8f."] : null;

    /// <summary>A hidden field renders as a hidden input with no grid cell around it.</summary>
    public bool OccupiesCell(IPublishedElement block) => !AppBlockField.IsHidden(block);


    public void Validate(AppBlockValidation block)
    {
        if (block.Form is null) { block.Errors.Add("Fields and form actions must be placed inside a form."); return; }
        if (control == BasicControl.Display && block.Text(AppBlockField.LinkTemplateAlias).Trim() is { Length: > 0 } template) block.CheckLinkPage(template);
    }

    /// <summary>
    /// A link is built in the browser from the record the form loaded, which holds the form's own fields and no others, so each field
    /// a Display value's link template names must be bound on the form.
    /// </summary>
    public void ValidateForm(AppFormValidation form)
    {
        if (control != BasicControl.Display) return;
        foreach (var block in form.Blocks)
        {
            if (block.Text(AppBlockField.LinkTemplateAlias).Trim() is not { Length: > 0 } template) continue;
            var binding = block.Text("field");
            if (AppBlockField.LinkProblem(template) is { } unsafeLink) form.Error($"The link template of '{binding}' is not one a page may link to. {unsafeLink}", block);
            foreach (var name in AppBlockField.LinkFields(template).Where(name => form.Field(name) is null))
                form.Error($"The link template of '{binding}' names {{{name}}}, which is not a field on this form. Add a field block for it; it may be hidden.", block);
        }
    }
}

/// <summary>
/// A templated <c>mailto:</c> link inside a form. It builds recipients, subject and body from the form's loaded record and live edits,
/// so each field its templates name must be bound on the form. It binds no field of its own.
/// </summary>
internal sealed class EmailLinkBlock : IAppBlockPlugin
{
    public static EmailLinkBlock Instance { get; } = new();

    public string Alias => BlockDefinitionKeys.EmailLinkAlias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/EmailLink.cshtml";
    public bool RequiresUser => false;
    public bool RequiresGridAllowance => false;


    public void Validate(AppBlockValidation block)
    {
        if (block.Form is null) block.Errors.Add("Place the Email link block inside a form.");
    }

    public void ValidateForm(AppFormValidation form)
    {
        foreach (var block in form.Blocks)
        {
            if (string.IsNullOrWhiteSpace(block.Text("to")))
                form.Error("Enter a To address or template for the Email link block.", block);
            var referenced = new[] { "to", "cc", "bcc", "subject", "body", "linkText" }
                .SelectMany(property => AppBlockField.LinkFields(block.Text(property)))
                .Distinct(StringComparer.Ordinal);
            foreach (var name in referenced.Where(name => form.Field(name) is null))
                form.Error($"The Email link template names {{{name}}}, which is not a field on this form. Add a field block for it; it may be hidden.", block);
        }
    }
}
