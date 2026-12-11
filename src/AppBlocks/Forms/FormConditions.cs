using System.Security.Claims;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>Applies published block conditions to an entire form and its bound fields.</summary>
public static class FormConditions
{
    public static Task<bool> MatchesAsync(this BlockConditions conditions, BlockGridItem item, string alias, IPublishedContent page,
        ClaimsPrincipal? visitor, string? culture = null, FormDefinition? form = null, Func<Task<FormRecord?>>? load = null, CancellationToken ct = default)
        => conditions.MatchesAsync(item, alias, page, visitor, culture, form?.Resource, load, ct);

    /// <summary>Evaluates a form's View Only setting, its Read Only list against its record, and enclosing layouts against the published page.</summary>
    public static async Task<bool> IsFormReadOnlyAsync(this BlockConditions conditions, FormDefinition form, ClaimsPrincipal visitor, Func<Task<FormRecord?>> load, CancellationToken ct)
        => form.Interface.Value<bool>("viewOnly")
            || await conditions.ReadOnlyOnPathAsync(form.Page, form.Ancestors, visitor, form.Culture, ct)
            || await conditions.MatchesAsync(form.Block, BlockConditions.ReadOnly, form.Page, visitor, form.Culture, form, load, ct);

    /// <summary>Scopes field binding, projection, validation and child blocks to this caller and record.
    /// Recomputes from the form's full published blocks so post-save state transitions stay accurate, and
    /// enforces the invariant that Security denial also implies Read Only. Only item comparisons need the record,
    /// which is loaded at most once.</summary>
    public static async Task<FormDefinition> ForFormAsync(this BlockConditions conditions, FormDefinition form, ClaimsPrincipal visitor, Func<Task<FormRecord?>> load,
        bool rendering, CancellationToken ct)
    {
        var denied = new HashSet<Guid>();
        var hidden = new HashSet<Guid>();
        var locked = new HashSet<Guid>();
        Task<FormRecord?>? record = null;
        Task<FormRecord?> Record() => record ??= load();
        var wholeForm = await conditions.IsFormReadOnlyAsync(form, visitor, Record, ct);
        if (wholeForm) locked.Add(form.Block.ContentKey);
        async Task Visit(BlockGridItem item, bool parentLocked)
        {
            if (!await conditions.MatchesAsync(item, BlockConditions.Security, form.Page, visitor, form.Culture, form, Record, ct))
            {
                foreach (var excluded in AppBlockContent.Flatten([item], form.Culture))
                {
                    denied.Add(excluded.ContentKey);
                    // Security also implies read only, so every write path sees one unified invariant.
                    locked.Add(excluded.ContentKey);
                }
                return;
            }
            if (rendering && !await conditions.MatchesAsync(item, BlockConditions.Visibility, form.Page, visitor, form.Culture, form, Record, ct)) hidden.Add(item.ContentKey);
            var itemLocked = parentLocked || await conditions.MatchesAsync(item, BlockConditions.ReadOnly, form.Page, visitor, form.Culture, form, Record, ct);
            if (itemLocked) locked.Add(item.ContentKey);
            foreach (var child in AppBlockContent.Children(item, form.Culture)) await Visit(child, itemLocked);
        }
        foreach (var child in form.Block.Areas.SelectMany(a => a)) await Visit(child, wholeForm);
        var allFields = form.AllFields;
        var allRules = form.AllRules;
        var excludedFields = allFields.Where(f => denied.Contains(f.ContentKey)).Select(f => f.Content.Value<string>("field")!).ToHashSet(StringComparer.Ordinal);
        var lockedFields = allFields.Where(f => locked.Contains(f.ContentKey)).Select(f => f.Content.Value<string>("field")!).ToHashSet(StringComparer.Ordinal);
        lockedFields.UnionWith(excludedFields);
        if (denied.Count > 0 || locked.Count > 0)
        {
            var blockPlugins = conditions.Plugins.DistinctBy(p => p.Alias).ToDictionary(p => p.Alias);
            foreach (var block in AppBlockContent.Flatten(form.Block.Areas.SelectMany(a => a), form.Culture))
            {
                if (!blockPlugins.TryGetValue(block.Content.ContentType.Alias, out var plugin)) continue;
                var fields = plugin.FieldsOf(block.Content);
                var writable = fields.Written;
                if (writable.Concat(fields.Mirrored).Any(excludedFields.Contains))
                {
                    denied.Add(block.ContentKey);
                    locked.Add(block.ContentKey);
                }
                if (!locked.Contains(block.ContentKey) && !writable.Any(lockedFields.Contains)) continue;
                // Only the picker checks an account against its provider. Its fields are locked whenever the picker is locked or omitted.
                locked.Add(block.ContentKey);
                lockedFields.UnionWith(writable);
            }
        }
        if (denied.Count == 0 && hidden.Count == 0 && locked.Count == 0
            && form.DeniedBlocks.Count == 0 && form.InvisibleBlocks.Count == 0 && form.ReadOnlyBlocks.Count == 0)
            return form;
        return form with {
            AllFields = allFields, AllRules = allRules,
            DeniedBlocks = denied, InvisibleBlocks = hidden, ExcludedFields = excludedFields,
            ReadOnlyBlocks = locked, ReadOnlyFields = lockedFields,
            Fields = allFields.Where(f => !denied.Contains(f.ContentKey)).ToArray(),
            Rules = allRules.Where(r => !excludedFields.Contains(r.Field)
                && (r.IsAccessRule || r.Conditions.All(c => !excludedFields.Contains(c.Field) && !excludedFields.Contains(c.OtherField)))).ToArray(),
        };
    }
}
