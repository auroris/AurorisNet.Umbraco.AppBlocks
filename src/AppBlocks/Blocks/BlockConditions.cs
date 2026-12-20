using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Publishing;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Server-side conditions on a published block. Both renderers and block endpoints use the same published values.</summary>
public sealed class BlockConditions(IDataSourceUserResolver users, IMemberGroupService memberGroups, IEnumerable<IAppBlockPlugin> plugins, IHttpContextAccessor http, IContentTypeService? contentTypes = null)
{
    public const string Visibility = "blockVisibility", Security = "blockSecurity", ReadOnly = "blockReadOnly";
    /// <summary>The block plugins registered for the request.</summary>
    public IEnumerable<IAppBlockPlugin> Plugins { get; } = plugins;

    private MemberGroupNames? groups;

    private static BlockListModel Conditions(IPublishedElement block, string alias)
        => block.GetProperty(alias)?.GetValue() as BlockListModel ?? BlockListModel.Empty;

    /// <summary>Returns the condition element type for a visibility, security or read-only property.</summary>
    public static string ConditionAlias(string property) => property switch {
        Visibility => "appVisibilityCondition", Security => "appSecurityCondition", ReadOnly => "appReadOnlyCondition",
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    /// <summary>Returns a constant condition result, or null when evaluation needs the caller or the record.</summary>
    public static bool? ConstantResult(string property, string? comparison) => (property, comparison) switch {
        (Visibility, "Always visible") or (Security, "Always rendered") or (ReadOnly, "Always read only") => true,
        (Visibility, "Never visible") or (Security, "Never rendered") or (ReadOnly, "Never read only") => false,
        _ => null,
    };

    private static bool? ConstantResult(string property, IPublishedElement condition) =>
        condition.ContentType.Alias == ConditionAlias(property) ? ConstantResult(property, condition.Value<string>("comparison")) : false;

    /// <summary>Whether evaluating this item's conditions depends on the request.</summary>
    public static bool VariesByRequest(BlockGridItem item) => RequiresNoStore(item);

    internal static bool RequiresNoStore(BlockGridItem item) =>
        Conditions(item.Content, Security).Any(entry => ConstantResult(Security, entry.Content) is null)
        || Conditions(item.Content, ReadOnly).Any(entry => ConstantResult(ReadOnly, entry.Content) is null)
        || Conditions(item.Content, Visibility).Any(entry => ConstantResult(Visibility, entry.Content) is null);

    internal static bool HasSecurity(BlockGridItem item) =>
        Conditions(item.Content, Security).Any(entry => ConstantResult(Security, entry.Content) != true);

    public async Task<bool> MatchesAsync(BlockGridItem item, string alias, IPublishedContent page, ClaimsPrincipal? visitor,
        string? culture = null, IFormResource? resource = null, Func<Task<FormRecord?>>? load = null, CancellationToken ct = default)
    {
        var conditions = Conditions(item.Content, alias);
        if (alias == ReadOnly)
        {
            // Editable by default; any matching or indeterminate Read Only condition locks the block.
            foreach (var entry in conditions)
                if (await EvaluateAsync(entry.Content, alias, page, visitor, culture, resource, load, ct) ?? true) return true;
            return false;
        }
        // Visible/rendered by default; every condition must pass, and an unavailable item or identity fails closed.
        foreach (var entry in conditions)
            if (await EvaluateAsync(entry.Content, alias, page, visitor, culture, resource, load, ct) != true) return false;
        return true;
    }

    private async Task<bool?> EvaluateAsync(IPublishedElement condition, string alias, IPublishedContent page, ClaimsPrincipal? visitor,
        string? culture, IFormResource? resource, Func<Task<FormRecord?>>? load, CancellationToken ct)
    {
        if (condition.ContentType.Alias != ConditionAlias(alias)) return null;
        var comparison = condition.Value<string>("comparison");
        if (ConstantResult(alias, comparison) is { } passes) return passes;
        if (alias is Security or ReadOnly or Visibility && http.HttpContext is { Response.HasStarted: false } context) context.KeepOutOfCaches();
        if (visitor is null) return null;
        if (!IsComparison(comparison)) return await VisitorMatchesAsync(condition, comparison, visitor, ct);
        var name = condition.Value<string>("item")?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var value = resource is null || Guid.TryParse(name, out _)
            ? PageValue(page, name, culture) : await FieldValueAsync(resource, name, load);
        return value is { } left ? Resolve(left.Kind, comparison!, left.Text, condition.Value<string>("literal") ?? "") : null;
    }

    private async Task<bool?> VisitorMatchesAsync(IPublishedElement condition, string? comparison, ClaimsPrincipal visitor, CancellationToken ct)
    {
        var user = await DataSourceQueries.ResolveReaderAsync(users, visitor, ct);
        if (user is null) return null;
        switch (comparison)
        {
            case "User is anonymous": return user.IsAnonymous;
            case "User is signed in": return !user.IsAnonymous;
            case "Backoffice user is in group": return user.IsInPickedUserGroup(condition.Value<string>("literal")?.Trim() ?? "");
            case "Member is in group":
            case "User is outside member groups":
                if (!user.IsMember) return comparison == "User is outside member groups";
                groups ??= new((await memberGroups.GetAllAsync()).ToArray());
                var picked = condition.GetProperty("memberGroups")?.GetValue()?.ToString() ?? "";
                if (groups.Resolve(picked) is not { Count: > 0 } names) return null;
                return names.Any(user.IsInMemberGroup) == (comparison == "Member is in group");
            default: return null;
        }
    }

    private (string Kind, string Text)? PageValue(IPublishedContent page, string name, string? culture)
    {
        if (Guid.TryParse(name, out var key))
        {
            var type = contentTypes?.Get(page.ContentType.Key)?.CompositionPropertyTypes.FirstOrDefault(p => p.Key == key);
            if (type is null) return null;
            name = type.Alias;
        }
        if (page.GetProperty(name) is not { } property) return null;
        var value = property.GetValue(culture);
        var kind = value switch {
            decimal or double or float or long or int or short or byte => "number",
            DateTime or DateTimeOffset => "datetime", DateOnly => "date", TimeOnly => "time", _ => "text",
        };
        return (kind, ItemText(value));
    }

    private static async Task<(string Kind, string Text)?> FieldValueAsync(IFormResource resource, string name, Func<Task<FormRecord?>>? load)
    {
        if (resource.Fields.FirstOrDefault(f => f.Key == name) is not { } field || load is null
            || await load() is not { } record) return null;
        if (record.Values.TryGetValue(name, out var value)) return (field.Kind, ItemText(value));
        return record.Key is null ? (field.Kind, "") : null;
    }

    private static string ItemText(object? value) => value switch {
        DateTimeOffset moment => moment.ToString("O", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        JsonElement { ValueKind: JsonValueKind.True } => "true", JsonElement { ValueKind: JsonValueKind.False } => "false",
        _ => BindVariableProviders.Text(value) ?? "",
    };

    /// <summary>Checks the published path to a page-level block, including its enclosing layouts and Forms container.</summary>
    public async Task<bool> AllowsPathAsync(IPublishedContent page, Guid key, ClaimsPrincipal? visitor, string? culture, CancellationToken ct)
    {
        var path = AppBlockContent.PathTo(AppBlockContent.Blocks(page, culture), key, culture);
        return path is not null && await AllowsPathAsync(page, path, visitor, culture, ct);
    }

    public async Task<bool> AllowsPathAsync(IPublishedContent page, IReadOnlyList<BlockGridItem> path, ClaimsPrincipal? visitor, string? culture, CancellationToken ct)
    {
        foreach (var item in path)
            if (!await MatchesAsync(item, Security, page, visitor, culture, ct: ct)) return false;
        return true;
    }

    /// <summary>Checks the read-only conditions on a published block and its enclosing layouts.</summary>
    public async Task<bool> ReadOnlyOnPathAsync(IPublishedContent page, IEnumerable<BlockGridItem> path, ClaimsPrincipal? visitor, string? culture, CancellationToken ct)
    {
        foreach (var item in path)
            if (await MatchesAsync(item, ReadOnly, page, visitor, culture, ct: ct)) return true;
        return false;
    }

    /// <summary>Whether the comparison evaluates a field or a page property.</summary>
    public static bool IsComparison(string? comparison) => comparison is "Is" or "Is not" or "Is empty" or "Has a value"
        or "Is greater than" or "Is at least" or "Is less than" or "Is at most";

    /// <summary>Compares two field values using their published kind and configured comparison.</summary>
    public static bool Compare(string kind, string comparison, string left, string right) => Resolve(kind, comparison, left, right) ?? false;

    /// <summary>
    /// The comparison's answer, or null when it has none: a number, date-time or time that cannot be read is in no order and is
    /// neither equal nor unequal to anything. A block condition treats null as it does a visitor or record it cannot resolve;
    /// <see cref="Compare"/> and field rules count it as not holding.
    /// </summary>
    internal static bool? Resolve(string kind, string comparison, string left, string right)
    {
        if (comparison == "Is empty") return string.IsNullOrWhiteSpace(left);
        if (comparison == "Has a value") return !string.IsNullOrWhiteSpace(left);
        int order;
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            if (comparison is not ("Is" or "Is not")) return false;
            order = string.CompareOrdinal(left.Trim(), right.Trim());
        }
        else if (kind == "number")
        {
            if (!decimal.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                || !decimal.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) return null;
            order = a.CompareTo(b);
        }
        else if (kind == "datetime")
        {
            if (!DateTimeOffset.TryParse(left, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var a)
                || !DateTimeOffset.TryParse(right, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var b)) return null;
            order = a.CompareTo(b);
        }
        else if (kind == "time")
        {
            if (!TimeOnly.TryParse(left, CultureInfo.InvariantCulture, out var a) || !TimeOnly.TryParse(right, CultureInfo.InvariantCulture, out var b)) return null;
            order = a.CompareTo(b);
        }
        else order = string.CompareOrdinal(left, right);
        return comparison switch {
            "Is" => order == 0, "Is not" => order != 0, "Is greater than" => order > 0, "Is at least" => order >= 0,
            "Is less than" => order < 0, "Is at most" => order <= 0, _ => false,
        };
    }
}
