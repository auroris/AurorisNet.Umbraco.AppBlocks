using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>What a test-only route does to give a client the session of an account without a password.</summary>
public static class TestLogin
{
    public static Task MemberAsync(HttpContext http, string id, string name) => http.SignInAsync(IdentityConstants.ApplicationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, name)], IdentityConstants.ApplicationScheme)));

    /// <summary>Umbraco refuses a backoffice cookie without the claims it issues itself, so its own factory makes the ticket.</summary>
    public static async Task BackOfficeUserAsync(HttpContext http, string key)
    {
        var user = (await http.RequestServices.GetRequiredService<IBackOfficeUserManager>().FindByIdAsync(key))!;
        var principal = await http.RequestServices.GetRequiredService<IUserClaimsPrincipalFactory<BackOfficeIdentityUser>>().CreateAsync(user);
        await http.SignInAsync(Constants.Security.BackOfficeAuthenticationType, principal);
    }
}
