using System.Text.Json;
using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.AspNetCore.WebUtilities;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.PeoplePickerFormComponent;

internal sealed record AccountPickerControl(string Alias, string Endpoint, string Options, bool ShowCurrentName, bool ReadOnly,
    string FindLabel, string ManualLabel, bool UseMyDetails = false);

internal sealed record AccountPickerViewModel(AccountPickerControl? Control = null, string? Message = null);

internal sealed class AccountPickerPresenter(IEnumerable<IAppBlockPlugin> plugins, IConfiguration configuration, AppBlocksText text)
{
    private readonly ILookup<string, AccountPickerBlock> pickers = plugins.OfType<AccountPickerBlock>().ToLookup(p => p.Alias, StringComparer.Ordinal);

    public AccountPickerViewModel Prepare(AppBlockView view, HttpContext http)
    {
        if (view.Form is not { } form) return new();
        var alias = view.Block.Content.ContentType.Alias;
        var settings = pickers[alias].Single().ReadSettings(view.Block.Content);
        if (view.Anonymous && !settings.Permits(null))
            return new(Message: text["pickerSignIn", "Sign in to choose an account."]);

        var showCurrentName = settings.NameField.Length == 0 || form.Fields.Any(f =>
            f.Content.Value<string>("field") == settings.NameField && AppBlockField.IsHidden(f.Content));
        var endpoint = http.Request.PathBase + AppBlocksRoutes.Under(configuration, $"account-picker/{view.Page.Key}/{view.Block.ContentKey}");
        if (form.Culture is { } culture) endpoint = QueryHelpers.AddQueryString(endpoint, AppBlocksRoutes.CultureParameter, culture);
        if (http.Request.QueryString.HasValue)
            endpoint = QueryHelpers.AddQueryString(endpoint, "appPageQuery", http.Request.QueryString.Value);

        var options = JsonSerializer.Serialize(new { settings.IdentityField, settings.NameField, settings.AllowManualEntry, settings.AllowsEmpty,
            settings.FieldMappings, settings.PrefillMappings, settings.FallbackFields, settings.CompactUpperFields }, JsonSerializerOptions.Web);
        var findLabel = string.IsNullOrWhiteSpace(settings.Label) ? text["pickerFind", "Find account"] : settings.Label;
        var manualLabel = settings.AllowManualEntry ? text["pickerManual", "Enter manually"] : text["pickerClear", "Clear selection"];
        // Only someone signed in has an account of their own to choose.
        return new(new(alias, endpoint, options, showCurrentName, form.IsReadOnly(view.Block), findLabel, manualLabel, settings.UseMyDetails && !view.Anonymous));
    }
}
