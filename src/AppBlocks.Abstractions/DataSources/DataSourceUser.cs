using System.Security.Claims;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>The website Member account, with its own identity and Member Group names.</summary>
public sealed record DataSourceMemberAccount(string Key, string? Sid, string? Name, string? Email, IReadOnlyList<string> GroupNames);

/// <summary>The backoffice User account, with its own identity, User Groups and permissions on the calling page.</summary>
public sealed record DataSourceBackOfficeAccount(string Key, string? Sid, string? Name, string? Email,
    IReadOnlyList<string> GroupNames, IReadOnlyList<string> GroupAliases, bool CanEditPage)
{
    public bool CanPublishPage { get; init; }
    public bool CanDeletePage { get; init; }
}

/// <summary>
/// The current Umbraco Member, backoffice User, or both. The application decides how to use these account facts.
/// The top-level identity and Groups belong to the Member when both accounts are signed in.
/// </summary>
/// <param name="Key">The application's key for the account (<c>ApplicationAccessPolicy.UserKey</c>): the member GUID, or <c>backoffice:</c> and the user id.</param>
/// <param name="Sid">The external login provider's key; null when no external login is linked. It is not necessarily a Windows SID.</param>
/// <param name="Groups">Member Group names for a Member, or User Group names for a backoffice User.</param>
/// <param name="IsBackOfficeUser">True when a backoffice User is signed in, including alongside a Member.</param>
public sealed record DataSourceUser(string Key, string? Sid, string? Name, string? Email, IReadOnlyList<string> Groups, bool IsBackOfficeUser)
{
    private DataSourceBackOfficeAccount? AdditionalBackOfficeAccount { get; init; }

    /// <summary>
    /// Nobody: what a policy sees for an anonymous visitor using a public data source.
    /// It has no key, name, email or groups, and is neither a Member nor a backoffice User.
    /// </summary>
    public static DataSourceUser Anonymous { get; } = new("", null, null, null, [], false);

    public bool IsAnonymous => Key.Length == 0;
    public bool IsMember => !IsAnonymous && (!IsBackOfficeUser || AdditionalBackOfficeAccount is not null);
    /// <summary>The Member's own identity and groups; null without a valid Member account.</summary>
    public DataSourceMemberAccount? Member => IsMember ? new(Key, Sid, Name, Email, Groups) : null;
    /// <summary>The backoffice User's own identity and groups; null without a valid backoffice account.</summary>
    public DataSourceBackOfficeAccount? BackOfficeUser => !IsBackOfficeUser || IsAnonymous ? null
        : AdditionalBackOfficeAccount is { } account ? account with {
            GroupAliases = UserGroupAliases, CanEditPage = CanEditPage, CanPublishPage = CanPublishPage, CanDeletePage = CanDeletePage,
        } : new(Key, Sid, Name, Email, Groups, UserGroupAliases, CanEditPage) {
            CanPublishPage = CanPublishPage, CanDeletePage = CanDeletePage,
        };
    /// <summary>
    /// Whether this backoffice User has Umbraco's Update permission on the calling page, within their content start nodes.
    /// Resolve with a <see cref="FormExecutionContext"/> to supply that page. False without a backoffice account,
    /// or when no page is supplied. This does not itself grant permission to change application data.
    /// </summary>
    public bool CanEditPage { get; init; }
    /// <summary>
    /// Whether this backoffice User has Umbraco's Publish permission on the calling page, within their content start nodes.
    /// Uses the same page context and account requirements as <see cref="CanEditPage"/>; checked independently of edit permission.
    /// </summary>
    public bool CanPublishPage { get; init; }
    /// <summary>
    /// Whether this backoffice User has Umbraco's Delete permission on the calling page, within their content start nodes.
    /// Uses the same page context and account requirements as <see cref="CanEditPage"/>; checked independently of edit permission.
    /// </summary>
    public bool CanDeletePage { get; init; }
    /// <summary>Current Member Group names. Empty without a Member account.</summary>
    public IReadOnlyList<string> MemberGroupNames => IsMember ? Groups : [];
    /// <summary>Current User Group display names. Empty without a backoffice account.</summary>
    public IReadOnlyList<string> UserGroupNames => IsBackOfficeUser ? AdditionalBackOfficeAccount?.GroupNames ?? Groups : [];
    /// <summary>Current User Group aliases, such as "admin". Aliases can be deliberately changed in Umbraco. Empty without a backoffice account.</summary>
    public IReadOnlyList<string> UserGroupAliases { get; init; } = [];
    public IReadOnlyList<Guid> UserGroupKeys { get; init; } = [];
    public bool IsInPickedUserGroup(string selection) => Guid.TryParse(selection, out var key)
        ? IsBackOfficeUser && UserGroupKeys.Contains(key) : IsInUserGroup(selection);
    /// <summary>Checks a Member Group name, ignoring case. Does not accept a numeric ID or GUID.</summary>
    public bool IsInMemberGroup(string name) => IsMember && Groups.Contains(name, StringComparer.OrdinalIgnoreCase);
    /// <summary>Checks a backoffice User Group alias, ignoring case. Does not accept its display name, numeric ID or GUID.</summary>
    public bool IsInUserGroup(string alias) => IsBackOfficeUser && UserGroupAliases.Contains(alias, StringComparer.OrdinalIgnoreCase);

    /// <summary>Preserves the member identity and adds the independently authenticated backoffice identity and page permissions.</summary>
    public static DataSourceUser Combine(DataSourceUser member, DataSourceUser backOfficeUser) => member with {
        IsBackOfficeUser = true,
        AdditionalBackOfficeAccount = backOfficeUser.BackOfficeUser,
        UserGroupAliases = backOfficeUser.UserGroupAliases,
        UserGroupKeys = backOfficeUser.UserGroupKeys,
        CanEditPage = backOfficeUser.CanEditPage,
        CanPublishPage = backOfficeUser.CanPublishPage,
        CanDeletePage = backOfficeUser.CanDeletePage,
    };
}

/// <summary>Resolves authenticated Umbraco Member and backoffice accounts. Null means neither account is valid; authorization belongs to the application.</summary>
public interface IDataSourceUserResolver
{
    /// <summary>Resolves account facts without a calling page; all page permission properties are false.</summary>
    Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct);

    /// <summary>
    /// Resolves current account facts and page permissions for <see cref="FormExecutionContext.PageKey"/>.
    /// Custom resolvers should implement this overload to supply page permissions; existing implementations still resolve identity only.
    /// </summary>
    Task<DataSourceUser?> ResolveAsync(FormExecutionContext context, CancellationToken ct) => ResolveAsync(context.Member, ct);
}
