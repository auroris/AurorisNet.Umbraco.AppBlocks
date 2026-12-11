using System.Security.Claims;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services.AuthorizationStatus;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>
/// Reads current account status and groups from Umbraco, once per request: the instance is scoped, and keeps what it read by the
/// principal's Member and backoffice identities and the calling page for as long as it lives, since an account's facts do not change
/// within one request. The next request reads them afresh. Both Members and backoffice Users must be approved and unlocked. User Group
/// membership never decides whether an identity can be resolved.
/// </summary>
public sealed class UmbracoDataSourceUsers(IMemberManager members, ApplicationAccessPolicy access, IExternalLoginWithKeyService logins,
    IContentPermissionService? permissions = null) : IDataSourceUserResolver
{
    /// <summary>Enough groups for any real account, few enough to stay far below a statement's parameter limit.</summary>
    public const int MaxGroups = 500;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string? Member, string? BackOffice, Guid Page), DataSourceUser?> resolved = new();

    public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => ResolveAsync(principal, Guid.Empty, ct);

    public Task<DataSourceUser?> ResolveAsync(FormExecutionContext context, CancellationToken ct) => ResolveAsync(context.Member, context.PageKey, ct);

    private async Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, Guid pageKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var memberIdentity = ApplicationAccessPolicy.MemberIdentity(principal);
        var backOfficeIdentity = ApplicationAccessPolicy.BackOfficeIdentity(principal);
        var key = (Id(memberIdentity), Id(backOfficeIdentity), pageKey);
        if (resolved.TryGetValue(key, out var known)) return known;
        var member = await ResolveMemberAsync(memberIdentity);
        var backOfficeUser = await ResolveBackOfficeAsync(backOfficeIdentity, pageKey);
        return resolved[key] = member is null ? backOfficeUser : backOfficeUser is null ? member : DataSourceUser.Combine(member, backOfficeUser);
    }

    private static string? Id(ClaimsIdentity? identity) => identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    private async Task<DataSourceUser?> ResolveBackOfficeAsync(ClaimsIdentity? identity, Guid pageKey)
    {
        if (identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value is { Length: > 0 } id)
        {
            var user = await access.ActiveUserAsync(new ClaimsPrincipal(identity));
            return user is null ? null
                : new("backoffice:" + user.Key.ToString("D"), Sid(user.Key), user.Username, user.Email,
                    Bounded(user.Groups.Select(g => g.Name ?? g.Alias)), IsBackOfficeUser: true) {
                    UserGroupAliases = Bounded(user.Groups.Select(g => g.Alias)),
                    UserGroupKeys = user.Groups.Select(g => g.Key).Distinct().ToArray(),
                    CanEditPage = await HasPagePermissionAsync(user, pageKey, ActionUpdate.ActionLetter),
                    CanPublishPage = await HasPagePermissionAsync(user, pageKey, ActionPublish.ActionLetter),
                    CanDeletePage = await HasPagePermissionAsync(user, pageKey, ActionDelete.ActionLetter),
                };
        }
        return null;
    }

    private async Task<bool> HasPagePermissionAsync(IUser user, Guid pageKey, string permission)
        => pageKey != Guid.Empty && permissions is not null
            && await permissions.AuthorizeAccessAsync(user, pageKey, permission) == ContentAuthorizationStatus.Success;

    private async Task<DataSourceUser?> ResolveMemberAsync(ClaimsIdentity? identity)
    {
        if (identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value is not { Length: > 0 } id) return null;
        var member = await members.FindByIdAsync(id);
        if (member is not { IsApproved: true, IsLockedOut: false }) return null;
        return new(member.Key.ToString("D"), Sid(member.Key), member.UserName, member.Email,
            Bounded(await members.GetRolesAsync(member)), IsBackOfficeUser: false);
    }

    private string? Sid(Guid key) => logins.GetExternalLogins(key).Select(login => login.ProviderKey).FirstOrDefault(sid => !string.IsNullOrWhiteSpace(sid));

    private static IReadOnlyList<string> Bounded(IEnumerable<string?> groups)
        => groups.OfType<string>().Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(MaxGroups).ToArray();
}

/// <summary>The operation a data source is asked to perform, as <see cref="IDataSourcePolicy"/> sees it.</summary>
public enum DataSourceAction { Initialize, Load, Create, Update, Delete, Query }

/// <summary>One operation, after the data source's own checks passed.</summary>
/// <param name="Current">The record as stored, by field alias in form values (Load, Update, Delete); null otherwise.</param>
/// <param name="Proposed">The record as it would be stored (Initialize's starting values, Create, Update); null otherwise.</param>
/// <param name="Connection">
/// The engine's open connection for Load, Create, Update, Delete and Query; null for Initialize, which opens nothing,
/// and for the check a report request makes before its own query. A policy may run its own commands on it to look at
/// other rows in the same snapshot, and must never close or dispose it.
/// </param>
/// <param name="Transaction">
/// The write transaction for Create, Update and Delete; null otherwise. A policy's commands set
/// <c>command.Transaction = request.Transaction</c>; it must never commit, roll back or dispose it.
/// </param>
public sealed record DataSourceRequest(string DataSource, DataSourceAction Action, DataSourceUser User, Forms.FormExecutionContext Context,
    string? Key, IReadOnlyDictionary<string, object?>? Current, IReadOnlyDictionary<string, object?>? Proposed,
    System.Data.Common.DbConnection? Connection = null, System.Data.Common.DbTransaction? Transaction = null)
{
    /// <summary>The key of the definition supplying the rows.</summary>
    public Guid DataSourceKey { get; init; }
}

/// <summary>
/// A rule in C# for what a predicate cannot say, such as "only the requester may cancel, and only while the order
/// is NEW". Every registered policy must allow an operation; a refusal returns 403 and nothing is written. Writes
/// call it inside their transaction with the row locked, so the current values it sees are the ones replaced, and
/// the request carries that connection and transaction so the policy can read other rows in the same snapshot.
/// </summary>
public interface IDataSourcePolicy
{
    ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct);
}

/// <summary>
/// A policy that governs only some requests, such as a plugin's own data sources. AppBlocks asks <see cref="Applies"/> first
/// and skips the policy for any request it answers false; for the others the policy decides as any policy does. A policy that
/// does not implement this interface is asked about every data source on every page.
/// </summary>
public interface IScopedDataSourcePolicy : IDataSourcePolicy
{
    /// <summary>Whether this policy decides the request. Answer from the request alone and quickly: it is asked for every operation.</summary>
    bool Applies(DataSourceRequest request);
}

/// <summary>
/// The requests a policy registered with <see cref="DataSourcePolicyExtensions.AddDataSourcePolicy{TPolicy}"/> governs: data sources
/// whose alias starts with <paramref name="AliasPrefix"/>, ignoring case, and, when <paramref name="Pages"/> is given, only operations
/// from those pages. Null for either matches everything.
/// </summary>
/// <remarks>
/// The page is the one the operation came from. An API endpoint call has no page, so a page-scoped policy never governs it;
/// scope by alias alone when the rule must hold wherever the data source is used.
/// </remarks>
public sealed record DataSourcePolicyScope(string? AliasPrefix = null, IReadOnlyCollection<Guid>? Pages = null)
{
    public bool Matches(DataSourceRequest request)
        => (string.IsNullOrEmpty(AliasPrefix) || request.DataSource.StartsWith(AliasPrefix, StringComparison.OrdinalIgnoreCase))
            && (Pages is null || Pages.Contains(request.Context.PageKey));
}

public static class DataSourcePolicyExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TPolicy"/> as an <see cref="IDataSourcePolicy"/> that AppBlocks asks only about the requests
    /// <paramref name="scope"/> matches, so the class needs no early return for everything that is not its own. The class is made per
    /// request scope, through dependency injection, and the scope disposes it. A registration of <typeparamref name="TPolicy"/> of the
    /// site's own, with another lifetime, is used instead.
    /// </summary>
    public static IServiceCollection AddDataSourcePolicy<TPolicy>(this IServiceCollection services, DataSourcePolicyScope scope) where TPolicy : class, IDataSourcePolicy
    {
        ArgumentNullException.ThrowIfNull(scope);
        // Made by the container rather than ActivatorUtilities, so a disposable policy is disposed with its scope.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<TPolicy>(services);
        services.AddScoped<IDataSourcePolicy>(provider => new ScopedPolicy(provider.GetRequiredService<TPolicy>(), scope));
        return services;
    }

    private sealed class ScopedPolicy(IDataSourcePolicy inner, DataSourcePolicyScope scope) : IScopedDataSourcePolicy
    {
        public bool Applies(DataSourceRequest request) => scope.Matches(request) && (inner is not IScopedDataSourcePolicy narrower || narrower.Applies(request));
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => inner.IsAllowedAsync(request, ct);
    }

    /// <summary>Whether every policy that governs the request allows it; a scoped policy whose scope does not match is skipped.</summary>
    public static async ValueTask<bool> AllowAsync(this IEnumerable<IDataSourcePolicy> policies, DataSourceRequest request, CancellationToken ct)
    {
        foreach (var policy in policies)
        {
            if (policy is IScopedDataSourcePolicy scoped && !scoped.Applies(request)) continue;
            if (!await policy.IsAllowedAsync(request, ct)) return false;
        }
        return true;
    }
}
