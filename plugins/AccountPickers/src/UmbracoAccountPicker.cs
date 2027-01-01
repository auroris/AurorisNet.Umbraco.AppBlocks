using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.AccountPickers;

public enum UmbracoAccountType { Members, BackofficeUsers, Both }

/// <summary>The Umbraco accounts a picker offers.</summary>
public sealed record UmbracoAccountScope(UmbracoAccountType AccountType) : IAccountPickerScope
{
    public string? MemberGroups { get; init; }
    public string? UserGroups { get; init; }
    public bool HideUsername { get; init; }
}

internal sealed class UmbracoAccountPicker(IMemberService members, IUserService users, AppBlocksText text,
    IMemberGroupService? memberGroups = null, IUserGroupService? userGroups = null) : IAccountPickerProvider
{
    private const int Limit = 20;
    private const string UserPrefix = ApplicationAccessPolicy.BackOfficeKeyPrefix;

    public async Task<AccountPickerSearch> SearchAsync(IAccountPickerScope scope, string? query, CancellationToken ct)
    {
        query = query?.Trim();
        if (query is not { Length: >= 2 and <= 256 }) throw new AccountPickerException(text["pickerQueryLength", "Enter between 2 and 256 characters."]);
        var accountScope = (UmbracoAccountScope)scope;
        var type = accountScope.AccountType;
        var items = new List<AccountPickerItem>();
        ct.ThrowIfCancellationRequested();
        if (type is UmbracoAccountType.Members or UmbracoAccountType.Both)
        {
            var allowedGroups = await AllowedMemberGroupsAsync(accountScope.MemberGroups);
            if (allowedGroups is null)
            {
                var page = await members.FilterAsync(new MemberFilter { Filter = query, IsApproved = true, IsLockedOut = false },
                    orderBy: "username", take: Limit);
                items.AddRange(page.Items.Select(m => Member(m, accountScope.HideUsername)));
            }
            else if (allowedGroups.Count > 0)
            {
                var found = new Dictionary<Guid, IMember>();
                foreach (var group in allowedGroups)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = await members.FilterAsync(new MemberFilter { Filter = query, MemberGroupName = group, IsApproved = true, IsLockedOut = false },
                        orderBy: "username", take: Limit);
                    foreach (var member in page.Items) found.TryAdd(member.Key, member);
                }
                items.AddRange(found.Values.Select(m => Member(m, accountScope.HideUsername)));
            }
        }
        if (type is UmbracoAccountType.BackofficeUsers or UmbracoAccountType.Both)
        {
            ct.ThrowIfCancellationRequested();
            var allowedUserGroups = await AllowedUserGroupAliasesAsync(accountScope.UserGroups);
            if (allowedUserGroups is null || allowedUserGroups.Length > 0)
            {
                var page = users.GetAll(0, Limit, out _, "username", Direction.Ascending,
                    userState: [UserState.Active, UserState.Inactive], userGroups: allowedUserGroups, filter: query);
                items.AddRange(page.Where(user => user.IsApproved && !user.IsLockedOut && MatchesUserGroups(user, accountScope.UserGroups))
                    .Select(u => Backoffice(u, accountScope.HideUsername)));
            }
        }
        return new(items.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Detail, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Key, StringComparer.Ordinal).Take(Limit).ToArray());
    }

    public async Task<AccountPickerSelection?> ResolveAsync(IAccountPickerScope scope, string key, FormExecutionContext? submission, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var accountScope = (UmbracoAccountScope)scope;
        var type = accountScope.AccountType;
        if (type != UmbracoAccountType.BackofficeUsers && Guid.TryParseExact(key, "D", out var id)
            && id.ToString("D") == key && members.GetById(id) is { IsApproved: true, IsLockedOut: false } member)
        {
            var allowedGroups = await AllowedMemberGroupsAsync(accountScope.MemberGroups);
            if (allowedGroups is not null && (allowedGroups.Count == 0
                || !members.GetAllRoles(member.Id).Any(role => allowedGroups.Contains(role, StringComparer.OrdinalIgnoreCase))))
                return null;
            return new(Member(member, accountScope.HideUsername));
        }
        if (type != UmbracoAccountType.Members && key.StartsWith(UserPrefix, StringComparison.Ordinal)
            && Guid.TryParseExact(key.AsSpan(UserPrefix.Length), "D", out var guid) && key == UserPrefix + guid.ToString("D")
            && await users.GetAsync(guid) is { IsApproved: true, IsLockedOut: false } user
            && MatchesUserGroups(user, accountScope.UserGroups))
            return new(Backoffice(user, accountScope.HideUsername));
        return null;
    }

    private async Task<IReadOnlyList<string>?> AllowedMemberGroupsAsync(string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return null;
        if (memberGroups is not null)
            return (await MemberGroupNames.ResolveAsync(memberGroups, picked)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Tokens(picked).Where(token => !int.TryParse(token, out _) && !Guid.TryParse(token, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<string[]?> AllowedUserGroupAliasesAsync(string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return null;
        var tokens = Tokens(picked);
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new List<Guid>();
        foreach (var token in tokens)
        {
            if (Guid.TryParse(token, out var key)) keys.Add(key);
            else aliases.Add(token);
        }
        if (keys.Count > 0)
        {
            if (userGroups is null) return aliases.Count > 0 ? [.. aliases] : null;
            foreach (var group in await userGroups.GetAsync(keys)) aliases.Add(group.Alias);
        }
        return [.. aliases];
    }

    private static bool MatchesUserGroups(IUser user, string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return true;
        var tokens = Tokens(picked);
        return user.Groups.Any(group => tokens.Any(token => Guid.TryParse(token, out var key)
            ? group.Key == key : group.Alias.Equals(token, StringComparison.OrdinalIgnoreCase)));
    }

    private static string[] Tokens(string picked) =>
        picked.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private AccountPickerItem Member(IMember person, bool hideUsername)
    {
        var kind = text["pickerMember", "Member"];
        var display = hideUsername ? (string.IsNullOrWhiteSpace(person.Name) ? kind : person.Name) : (person.Name ?? person.Username);
        return new(person.Key.ToString("D"), display, hideUsername ? kind : $"{kind} · {person.Username}");
    }

    private AccountPickerItem Backoffice(IUser user, bool hideUsername)
    {
        var kind = text["pickerUser", "Backoffice User"];
        var display = hideUsername ? (string.IsNullOrWhiteSpace(user.Name) ? kind : user.Name) : (user.Name ?? user.Username);
        return new(UserPrefix + user.Key.ToString("D"), display, hideUsername ? kind : $"{kind} · {user.Username}");
    }
}
