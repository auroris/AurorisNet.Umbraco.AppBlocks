using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Authentication;

/// <summary>
/// Backoffice authentication helpers. The application decides how to use the resulting identity: nothing here admits anyone
/// to a page or grants an application permission, and a page Umbraco's Public Access protects stays protected unless the
/// host registers an <see cref="IProtectedPageAdmission"/>.
/// </summary>
public sealed class ApplicationAccessPolicy(IUserService users, IOptions<AdministratorOptions>? administrators = null, IOptions<WebsiteIdentityOptions>? website = null)
{
    public bool IncludeBackOfficeOnWebsite => website?.Value.IncludeBackOfficeUsers == true;

    /// <summary>The website member ticket, optionally accompanied by a backoffice ticket on sites that explicitly use both.</summary>
    public async Task<ClaimsPrincipal?> WebsitePrincipalAsync(HttpContext context)
    {
        var member = (await context.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal;
        if (!IncludeBackOfficeOnWebsite || await BackOfficeTicketAsync(context) is not { } user) return member;
        return member is null ? user : new ClaimsPrincipal(member.Identities.Concat(user.Identities));
    }

    /// <summary>Whether the primary identity is a backoffice User. Combined principals keep their Member first for ownership keys.</summary>
    public static bool IsBackOfficeIdentity(ClaimsPrincipal user) => user.Identity?.AuthenticationType
        is Constants.Security.BackOfficeAuthenticationType or Constants.Security.BackOfficeExposedAuthenticationType;

    public static ClaimsIdentity? MemberIdentity(ClaimsPrincipal principal) => principal.Identities.FirstOrDefault(identity =>
        identity.IsAuthenticated && identity.AuthenticationType == IdentityConstants.ApplicationScheme);

    public static ClaimsIdentity? BackOfficeIdentity(ClaimsPrincipal principal) => principal.Identities.FirstOrDefault(identity =>
        identity.IsAuthenticated && identity.AuthenticationType is Constants.Security.BackOfficeAuthenticationType or Constants.Security.BackOfficeExposedAuthenticationType);

    /// <summary>
    /// Whether the backoffice User is in Umbraco's Administrators, appBlocksAdministrator or one of <see cref="AdministratorOptions.AdministratorGroups"/>,
    /// for the backoffice's own management screens; no application permission follows from it.
    /// </summary>
    public bool IsBackOfficeAdministrator(IUser? user)
    {
        var others = administrators?.Value.AdministratorGroups ?? [];
        return user is { IsApproved: true, IsLockedOut: false } && user.Groups.Any(group => group.Alias.Equals(Constants.Security.AdminGroupAlias, StringComparison.OrdinalIgnoreCase)
            || group.Alias.Equals("appBlocksAdministrator", StringComparison.OrdinalIgnoreCase)
            || others.Any(alias => group.Alias.Equals(alias?.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The User with this id, whatever their standing, for a check that knows only a node's writer.</summary>
    internal IUser? UserById(int id) => users.GetUserById(id);

    public async Task<bool> IsBackOfficeAdministratorAsync(ClaimsPrincipal principal)
        => IsBackOfficeAdministrator(await ActiveUserAsync(principal));

    public async Task<ClaimsPrincipal?> BackOfficeAdministratorAsync(HttpContext context)
    {
        var principal = await BackOfficeUserAsync(context);
        return principal is not null && await IsBackOfficeAdministratorAsync(principal) ? principal : null;
    }

    /// <summary>Authenticates a current backoffice User, without requiring a particular User Group.</summary>
    public async Task<ClaimsPrincipal?> BackOfficeUserAsync(HttpContext context)
    {
        var principal = await BackOfficeTicketAsync(context);
        return principal is not null && await ActiveUserAsync(principal) is not null ? principal : null;
    }

    /// <summary>Whether the request carries a valid backoffice ticket at all, whatever the account's current standing.</summary>
    public async Task<bool> HasBackOfficeTicketAsync(HttpContext context)
        => await ReadBackOfficeTicketAsync(context) is not null;

    /// <summary>Probes Umbraco's website-facing and classic backoffice cookies, without deciding the account's current standing.</summary>
    public static async Task<ClaimsPrincipal?> BackOfficeTicketAsync(HttpContext context)
    {
        var principal = await ReadBackOfficeTicketAsync(context);
        if (principal is null) return null;
        var identity = BackOfficeIdentity(principal)!;
        var subject = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(subject, out var key))
        {
            if (!int.TryParse(subject, out var id)
                || context.RequestServices.GetRequiredService<IUserService>().GetUserById(id) is not { } user) return null;
            key = user.Key;
        }
        var accountKey = key.ToString("D");
        if (identity.FindFirst(AccountKeyClaim)?.Value != accountKey)
        {
            foreach (var old in identity.FindAll(AccountKeyClaim).ToArray()) identity.RemoveClaim(old);
            identity.AddClaim(new Claim(AccountKeyClaim, accountKey));
        }
        return principal;
    }

    private static async Task<ClaimsPrincipal?> ReadBackOfficeTicketAsync(HttpContext context)
    {
        foreach (var scheme in new[] { Constants.Security.BackOfficeExposedAuthenticationType, Constants.Security.BackOfficeAuthenticationType })
        {
            var result = await context.AuthenticateAsync(scheme);
            if (result.Succeeded && result.Principal is { Identity.IsAuthenticated: true } principal && IsBackOfficeIdentity(principal))
                return principal;
        }
        return null;
    }

    // Keep Umbraco's own Identity subject available to the sign-in manager. Application
    // owners use the member GUID from the ticket or the backoffice user's namespaced key.
    public const string BackOfficeKeyPrefix = "backoffice:";
    public const string AccountKeyClaim = "urn:appblocks:account-key";

    public static string UserKey(ClaimsPrincipal user)
    {
        if (MemberIdentity(user) is { } member) return member.FindFirst(AccountKeyClaim)?.Value ?? "";
        if (BackOfficeIdentity(user) is { } backOffice)
        {
            if (Guid.TryParse(backOffice.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var key)
                || Guid.TryParse(backOffice.FindFirst(AccountKeyClaim)?.Value, out key)) return BackOfficeKeyPrefix + key.ToString("D");
            return "";
        }
        return user.Identities.FirstOrDefault(identity => identity.IsAuthenticated)?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "";
    }

    /// <summary>
    /// The approved, not locked-out User a backoffice principal names, read from the store so its
    /// current standing and groups count rather than the ticket's claims.
    /// </summary>
    public async Task<IUser?> ActiveUserAsync(ClaimsPrincipal principal)
    {
        if (BackOfficeIdentity(principal) is not { } identity) return null;
        var id = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var user = Guid.TryParse(id, out var key) ? await users.GetAsync(key)
            : int.TryParse(id, out var legacyId) ? users.GetUserById(legacyId) : null;
        return user is { IsApproved: true, IsLockedOut: false } ? user : null;
    }
}
