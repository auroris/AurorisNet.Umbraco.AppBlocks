using System.Security.Claims;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>The form admission check used while rendering a page.</summary>
public static class FormAccess
{
    /// <summary>Checks the advertised action only. Individual records still authorize their own reads and writes.</summary>
    public static async Task<bool> OffersAsync(FormDefinition form, ClaimsPrincipal caller, FormEntryAction action,
        CancellationToken ct, BlockConditions? conditions = null, HttpContext? http = null,
        IReadOnlyDictionary<string, string>? parameters = null, ILogger? logger = null)
    {
        if (form.ViewOnly || FormResourceAccess.Refusal(form.Resource, caller) is not null) return false;
        if (conditions is not null && !await conditions.AllowsPathAsync(form.Page, form.Block.ContentKey, caller, form.Culture, ct)) return false;
        var offered = await form.Resource.OffersAsync(action, caller, ct);
        if (action == FormEntryAction.Lookup) return offered ?? true;
        if (offered == false) return false;

        // Create needs permission on the initial record. Open can lead to a readable record whose edit access is decided on load.
        async Task<FormResult> Initialize()
        {
            var context = new FormExecutionContext(caller, form.Page.Key, form.Block.ContentKey, form.Revision, Parameters: parameters);
            if (form.Relationship is { } relationship) {
                if (http is null) return FormResult.Denied();
                var resolved = await relationship.ResolveAsync(form, context, http.RequestServices, ct);
                if (resolved.Refusal is not null) return resolved.Refusal;
                context = context with { ParentScope = resolved.Scope };
            }
            return await form.LoadAsync(null, context, ct);
        }
        try
        {
            Task<FormResult>? initial = null;
            Task<FormResult> Load() => initial ??= Initialize();
            if (action == FormEntryAction.Create && conditions is not null && await conditions.IsFormReadOnlyAsync(form, caller, async () => (await Load()).Record, ct)) return false;
            if (offered == true) return true;
            var initialized = await Load();
            return action == FormEntryAction.Open ? initialized.Status == 200 : initialized.Record?.Capabilities.Create == true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger?.LogWarning(error, "Form resource {Resource} failed while checking form links.", form.Resource.Alias);
            return true;
        }
    }

    /// <summary>
    /// Whether a form's class refuses an anonymous visitor on the load the runtime is about to make, so the page can show the
    /// sign-in notice in place of a form that would only ever fail. A class that throws, or answers anything else, gets the form:
    /// the runtime's own load then reports what happened. The class is asked once more by that load, so its Initialize and Load must be safe to repeat.
    /// </summary>
    public static async Task<bool> RefusesAnonymousAsync(FormDefinition form, Guid pageKey, HttpContext http)
    {
        if (FormResourceAccess.Refusal(form.Resource, http.User) is not null) return true;
        return (await LoadForPageAsync(form, http.User, http, pageKey: pageKey))?.Status is 401 or 403;
    }

    public static async Task<FormResult?> LoadForPageAsync(FormDefinition form, ClaimsPrincipal visitor, HttpContext http, IQueryCollection? pageQuery = null, Guid? pageKey = null)
    {
        if (FormResourceAccess.Refusal(form.Resource, visitor) is { } refused) return new(refused);
        pageQuery ??= http.Request.Query;
        var query = pageQuery[form.KeyParameter];
        if (query.Count > 1 || query.Count == 1 && string.IsNullOrWhiteSpace(query[0])) return null;
        var context = new FormExecutionContext(visitor, pageKey ?? form.Page.Key, form.Block.ContentKey, form.Revision, Parameters: FormRequestValues.Parameters(pageQuery));
        try {
            if (form.Relationship is { } relation) {
                var resolved = await relation.ResolveAsync(form, context, http.RequestServices, http.RequestAborted);
                if (resolved.Refusal is { } refusal) return refusal;
                context = context with { ParentScope = resolved.Scope };
            }
            return await form.LoadAsync(query.Count == 0 ? null : query[0], context, http.RequestAborted);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AurorisNet.AppBlocks.ApplicationForms").LogWarning(error, "Form resource {Resource} failed while the page rendered for a visitor.", form.Resource.Alias);
            return null;
        }
    }
}
