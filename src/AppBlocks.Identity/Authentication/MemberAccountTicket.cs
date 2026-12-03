using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Umbraco.Cms.Core.Security;

namespace AurorisNet.AppBlocks.Authentication;

/// <summary>Umbraco keeps the numeric Identity subject. Application records use the member's permanent key.</summary>
public static class MemberAccountTicket
{
    /// <summary>Adds the member’s permanent key to its cookie and validates the key when the cookie is used.</summary>
    public static void Configure(CookieAuthenticationOptions options)
    {
        var signingIn = options.Events.OnSigningIn;
        var validate = options.Events.OnValidatePrincipal;
        options.Events.OnSigningIn = async context =>
        {
            await signingIn(context);
            if (context.Principal?.Identity is not ClaimsIdentity identity ||
                identity.FindFirst(ClaimTypes.NameIdentifier)?.Value is not { } id) return;
            var member = await context.HttpContext.RequestServices.GetRequiredService<IMemberManager>().FindByIdAsync(id);
            if (member is null) return;
            foreach (var old in identity.FindAll(ApplicationAccessPolicy.AccountKeyClaim).ToArray()) identity.RemoveClaim(old);
            identity.AddClaim(new Claim(ApplicationAccessPolicy.AccountKeyClaim, member.Key.ToString("D")));
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var key = context.Principal?.FindFirst(ApplicationAccessPolicy.AccountKeyClaim)?.Value;
            await validate(context);
            if (context.Principal?.Identity is not ClaimsIdentity identity) return;
            var id = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (id is not null && Guid.TryParse(key, out var expected))
            {
                var member = await context.HttpContext.RequestServices.GetRequiredService<IMemberManager>().FindByIdAsync(id);
                if (member?.Key == expected)
                {
                    // Identity's periodic security-stamp renewal can supply a fresh native principal.
                    if (!identity.HasClaim(claim => claim.Type == ApplicationAccessPolicy.AccountKeyClaim))
                        identity.AddClaim(new Claim(ApplicationAccessPolicy.AccountKeyClaim, expected.ToString("D")));
                    return;
                }
            }
            context.RejectPrincipal();
        };
    }
}
