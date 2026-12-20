using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core.Security;
using static AurorisNet.AppBlocks.Tests.TestStubs;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The Member cookie's permanent account key, on a stand-in for Umbraco's member store. <c>MemberAuthorizationTests</c> runs the
/// same validation with a site's own cookie options.
/// </summary>
public sealed class MemberAccountTicketTests
{
    private const string MemberId = "42";
    private static readonly AuthenticationScheme Scheme = new("Identity.Application", null, typeof(CookieAuthenticationHandler));
    private readonly MemberIdentityUser member = new() { Key = Guid.NewGuid(), IsApproved = true, UserName = "member", Email = "member@example.test" };

    private DefaultHttpContext Request()
    {
        var members = Stub<IMemberManager>((method, args) => method.Name == "FindByIdAsync"
            ? Task.FromResult(Equals(args![0], MemberId) ? member : null) : throw new NotImplementedException(method.Name));
        return new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(members).BuildServiceProvider() };
    }

    private static ClaimsPrincipal Principal(string id, params string[] accountKeys)
    {
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], Scheme.Name);
        foreach (var key in accountKeys) identity.AddClaim(new Claim(ApplicationAccessPolicy.AccountKeyClaim, key));
        return new ClaimsPrincipal(identity);
    }

    private static string[] AccountKeys(ClaimsPrincipal? principal)
        => principal?.FindAll(ApplicationAccessPolicy.AccountKeyClaim).Select(claim => claim.Value).ToArray() ?? [];

    [Fact]
    public async Task Signing_in_gives_the_cookie_the_members_one_key_in_place_of_any_it_carried()
    {
        var hostSigningIn = 0;
        var options = new CookieAuthenticationOptions { Events = new CookieAuthenticationEvents { OnSigningIn = _ => { hostSigningIn++; return Task.CompletedTask; } } };
        MemberAccountTicket.Configure(options);
        async Task<ClaimsPrincipal> SignIn(ClaimsPrincipal principal)
        {
            var context = new CookieSigningInContext(Request(), Scheme, options, principal, new AuthenticationProperties(), new CookieOptions());
            await options.Events.SigningIn(context);
            return context.Principal!;
        }
        Assert.Equal([member.Key.ToString("D")], AccountKeys(await SignIn(Principal(MemberId))));
        // A key left from another account is replaced, so a cookie never carries two.
        var stale = Guid.NewGuid().ToString("D");
        Assert.Equal([member.Key.ToString("D")], AccountKeys(await SignIn(Principal(MemberId, stale, stale.ToUpperInvariant()))));
        // An id the member store does not know gains no key, so validation refuses the cookie it would make.
        Assert.Empty(AccountKeys(await SignIn(Principal("99"))));
        // The handler the host already had still runs.
        Assert.Equal(3, hostSigningIn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validation_accepts_only_the_members_own_key_and_keeps_it_when_the_principal_is_renewed(bool renewed)
    {
        // Identity's security-stamp validator replaces the principal with a fresh one for the same id, which has no account key yet.
        ClaimsPrincipal? fresh = null;
        var options = new CookieAuthenticationOptions { Events = new CookieAuthenticationEvents {
            OnValidatePrincipal = context => {
                if (renewed) context.ReplacePrincipal(fresh = Principal(context.Principal!.FindFirst(ClaimTypes.NameIdentifier)!.Value));
                return Task.CompletedTask;
            },
        } };
        MemberAccountTicket.Configure(options);
        async Task<ClaimsPrincipal?> Validate(ClaimsPrincipal principal)
        {
            var ticket = new AuthenticationTicket(principal, new AuthenticationProperties(), Scheme.Name);
            var context = new CookieValidatePrincipalContext(Request(), Scheme, options, ticket);
            await options.Events.ValidatePrincipal(context);
            return context.Principal;
        }
        var accepted = await Validate(Principal(MemberId, member.Key.ToString("D")));
        Assert.Equal([member.Key.ToString("D")], AccountKeys(accepted));
        if (renewed) Assert.Same(fresh, accepted);

        // No key, another account's key, text that is no key, and a key for an id the store does not know are all refused.
        Assert.Null(await Validate(Principal(MemberId)));
        Assert.Null(await Validate(Principal(MemberId, Guid.NewGuid().ToString("D"))));
        Assert.Null(await Validate(Principal(MemberId, "not-a-key")));
        Assert.Null(await Validate(Principal("99", member.Key.ToString("D"))));
    }

    [Fact]
    public async Task Validation_leaves_a_principal_the_host_already_rejected_rejected()
    {
        var options = new CookieAuthenticationOptions { Events = new CookieAuthenticationEvents {
            OnValidatePrincipal = context => { context.RejectPrincipal(); return Task.CompletedTask; },
        } };
        MemberAccountTicket.Configure(options);
        var ticket = new AuthenticationTicket(Principal(MemberId, member.Key.ToString("D")), new AuthenticationProperties(), Scheme.Name);
        var context = new CookieValidatePrincipalContext(Request(), Scheme, options, ticket);
        await options.Events.ValidatePrincipal(context);
        Assert.Null(context.Principal);
    }
}
