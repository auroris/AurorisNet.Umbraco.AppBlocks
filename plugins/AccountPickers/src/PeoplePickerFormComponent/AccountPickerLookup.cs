using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.AccountPickers;

/// <summary>Use the published page and containing form for both searches and selection checks.</summary>
public sealed class AccountPickerLookup(AppBlockContent content, AppPageAccess access, IDataSourceUserResolver users,
    FormResourceRegistry resources, PublishedDataCatalog catalog, IEnumerable<IAppBlockPlugin> plugins)
{
    public async Task<IResult> GetAsync(HttpContext http, Guid pageKey, Guid blockKey, CancellationToken ct,
        string? expectedAlias = null, string keyParameter = "key", Func<AccountPickerItem, object>? project = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await content.PageAsync(pageKey) is not { } page) return Results.NotFound();
        if (await access.VisitorAsync(page) is not { } visitor) return Results.StatusCode(403);
        var culture = AppBlockContent.RequestCulture(http);
        var types = plugins.OfType<AccountPickerBlock>().ToArray();
        var forms = AppBlockContent.Flatten(AppBlockContent.Blocks(page, culture), culture)
            .Where(b => b.Content.ContentType.Alias == "appForm"
                && AppBlockContent.Flatten(b.Areas.SelectMany(a => a), culture).Any(child => child.ContentKey == blockKey
                    && types.Any(t => t.Alias == child.Content.ContentType.Alias && (expectedAlias is null || t.Alias == expectedAlias)))).ToArray();
        if (forms.Length != 1) return Results.NotFound();
        var form = await FormDefinition.ResolveAsync(page, forms[0].ContentKey, resources, catalog, culture, plugins);
        if (form is null) return Results.NotFound();
        var conditions = http.RequestServices.GetRequiredService<BlockConditions>();
        if (!await conditions.AllowsPathAsync(page, form.Block.ContentKey, visitor, culture, ct)) return Results.StatusCode(403);
        if (FormResourceAccess.Refusal(form.Resource, visitor) is { } refusal) return Results.StatusCode(refusal);
        // A form that only shows records, or a data source the visitor may only read, still shows the stored account's name below.
        var writable = await FormAccess.OffersAsync(form, visitor, FormEntryAction.Lookup, ct);
        var pageQuery = new QueryCollection(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(http.Request.Query["appPageQuery"]));
        Task<FormResult?>? loaded = null;
        async Task<FormRecord?> Record() => (await (loaded ??= FormAccess.LoadForPageAsync(form, visitor, http, pageQuery)))?.Record;
        form = await conditions.ForFormAsync(form, visitor, Record, false, ct);
        try
        {
            var picker = AccountPickerForm.Definitions(form, types, includeReadOnly: true).SingleOrDefault(p => p.BlockKey == blockKey);
            if (picker is null) return Results.NotFound();
            var context = new FormExecutionContext(visitor, pageKey, form.Block.ContentKey, form.Revision);
            var user = await users.ResolveAsync(context, ct);
            if (!picker.Settings.Permits(user)) return Results.StatusCode(403);
            var query = http.Request.Query;
            // own=1 asks for the caller's own account, which only a picker offering Use my details answers, and only on its own.
            var own = query.ContainsKey("own");
            if (query["s"].Count > 1 || query[keyParameter].Count > 1 || query.ContainsKey("s") && query.ContainsKey(keyParameter)
                || own && (query["own"] != "1" || query.ContainsKey("s") || query.ContainsKey(keyParameter) || !picker.Settings.UseMyDetails))
                return Results.BadRequest();
            var current = await Record();
            var canEdit = writable && !form.IsReadOnly(blockKey) && current is not null
                && (current.Key is null ? current.Capabilities.Create : current.Capabilities.Update);
            if (!canEdit)
            {
                // Selecting is all Use my details does.
                if (own) return Results.StatusCode(403);
                // A read-only or view-only key-only picker still displays the loaded record's selected account name, and searches nothing.
                if (query[keyParameter].Count != 1 || current is null
                    || !current.Values.TryGetValue(picker.Settings.IdentityField, out var selectedKey)
                    || BlockOwnerAccess.Text(selectedKey) is not { } expected || query[keyParameter][0] != expected)
                    return Results.StatusCode(403);
            }
            var provider = http.RequestServices.GetRequiredKeyedService<IAccountPickerProvider>(picker.Alias);
            project ??= item => item;
            if (own)
            {
                var ownKey = user is null ? null : picker.Settings.OwnKey(user);
                var mine = ownKey is null ? null : await provider.ResolveAsync(picker.Scope, ownKey, null, ct);
                return mine is null || mine.Person.Key != ownKey
                    ? Results.UnprocessableEntity(new { message = VisitorText.Text["pickerOwnUnavailable", "Your account is not available in this picker."] })
                    : Results.Ok(new { person = project(mine.Person), mine.Cached });
            }
            if (query.TryGetValue(keyParameter, out var key))
            {
                var selected = await provider.ResolveAsync(picker.Scope, key.ToString(), null, ct);
                return selected is null || selected.Person.Key != key.ToString()
                    ? Results.UnprocessableEntity(new { message = VisitorText.Text["pickerSelectionGone", "This selection is no longer available in this picker."] })
                    : Results.Ok(new { person = project(selected.Person), selected.Cached });
            }
            var found = await provider.SearchAsync(picker.Scope, query["s"], ct);
            return Results.Ok(new { items = found.Items.Select(project), found.Cached });
        }
        catch (AccountPickerException error)
        {
            return Results.Json(new { message = error.Message }, statusCode: error.Unavailable ? 503 : 422);
        }
    }
}
