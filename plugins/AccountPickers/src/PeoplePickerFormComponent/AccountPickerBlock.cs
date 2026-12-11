using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.AccountPickers;

/// <summary>A form companion. Register its provider as a scoped, keyed IAccountPickerProvider under this block's alias.</summary>
public abstract class AccountPickerBlock : IAppBlockPlugin
{
    public abstract string Alias { get; }
    public virtual string ViewPath => "~/Views/Partials/ApplicationBlocks/AccountPicker.cshtml";
    public bool RequiresUser => false; // Form companions authorize lookup and submission themselves.
    public bool VariesByData => true;
    public abstract AccountPickerSettings ReadSettings(Func<string, string> value);

    public AccountPickerSettings ReadSettings(IPublishedElement element) =>
        ReadSettings(alias => element.GetProperty(alias)?.GetSourceValue()?.ToString()?.Trim() ?? "");

    public AccountPickerSettings ReadSettings(JsonElement block)
    {
        var values = block.TryGetProperty("values", out var properties) && properties.ValueKind == JsonValueKind.Array
            ? properties.EnumerateArray().ToDictionary(p => p.GetProperty("alias").GetString()!, p => p.GetProperty("value").ToString().Trim())
            : new Dictionary<string, string>();
        return ReadSettings(alias => values.GetValueOrDefault(alias, ""));
    }

    public AppBlockFields FieldsOf(IPublishedElement block)
    {
        try
        {
            var settings = ReadSettings(block);
            return new(settings.WritableFields().ToArray(), settings.FallbackFields.Values);
        }
        catch (AccountPickerException) { return AppBlockFields.None; }
    }

    public void Validate(AppBlockValidation block)
    {
        if (block.Form is null) { block.Errors.Add("Place the account picker inside its form."); return; }
        try { ReadSettings(key => block.Text(key).Trim()); }
        catch (AccountPickerException error) { block.Errors.Add(error.Message); }
    }

    public void ValidateForm(AppFormValidation form)
    {
        foreach (var block in form.Blocks)
        {
            AccountPickerSettings settings;
            try { settings = ReadSettings(key => block.Text(key).Trim()); }
            catch (AccountPickerException) { continue; } // Validate already reported its settings error.
            try
            {
                settings.CheckBindings(form.Claim,
                    field => form.Field(field) is { Alias: "appText", ReadOnly: false }
                        && form.Resource.Fields.Any(f => f.Key == field && f.Kind == "text" && !f.ReadOnly),
                    field => form.Field(field) is not null && form.Resource.Fields.Any(f => f.Key == field && f.Kind == "text" && f.ReadOnly));
            }
            catch (AccountPickerException error) { form.Error(error.Message, block); }
        }
    }

    public void Validate(JsonElement block, List<string> errors)
    {
        try { ReadSettings(block); }
        catch (AccountPickerException error) { errors.Add(error.Message); }
    }
}

public record AccountPickerSettings
{
    public string IdentityField { get; init; } = "";
    public string NameField { get; init; } = "";
    public string Label { get; init; } = "";
    public Dictionary<string, string> FieldMappings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PrefillMappings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FallbackFields { get; init; } = new(StringComparer.Ordinal);
    public string[] CompactUpperFields { get; init; } = [];
    public bool AllowManualEntry { get; init; }
    /// <summary>Whether the picker offers a Use my details button, which selects the signed-in visitor's own account.</summary>
    public bool UseMyDetails { get; init; }
    public virtual bool AllowsEmpty => true;
    public virtual bool Permits(DataSourceUser? user) => user is { IsAnonymous: false };

    /// <summary>
    /// The visitor's own key among this picker's accounts, which Use my details selects; null when the visitor has none here.
    /// The picker's provider still resolves and checks the key, as it does any other.
    /// </summary>
    public virtual string? OwnKey(DataSourceUser user) => null;

    /// <summary>The scope the provider searches for the picker on this page and block. Settings that are their own scope answer themselves.</summary>
    public virtual IAccountPickerScope Scope(Guid pageKey, Guid blockKey) =>
        this as IAccountPickerScope ?? throw new InvalidOperationException($"{GetType().Name} names no account picker scope.");

    public string? Normalize(string field, string? value) => CompactUpperFields.Contains(field)
        ? string.Concat((value ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant() : value;

    internal IEnumerable<string> WritableFields()
    {
        yield return IdentityField;
        if (NameField.Length > 0) yield return NameField;
        foreach (var field in FieldMappings.Values) yield return field;
        foreach (var field in PrefillMappings.Values) yield return field;
    }

    internal void CheckBindings(Func<string, bool> claim, Func<string, bool> writable, Func<string, bool> mirror)
    {
        foreach (var field in WritableFields())
            if (!claim(field) || !writable(field))
                throw new AccountPickerException($"The picker needs its own writable text field for '{field}' on this form.");
        foreach (var field in FallbackFields.Values)
            if (!claim(field) || !mirror(field))
                throw new AccountPickerException($"The picker needs a separate read-only text field for '{field}' on this form.");
    }
}

public sealed record AccountPickerDefinition(string Alias, Guid PageKey, Guid BlockKey, AccountPickerSettings Settings)
{
    /// <summary>The scope this picker's provider searches.</summary>
    internal IAccountPickerScope Scope => Settings.Scope(PageKey, BlockKey);
}
