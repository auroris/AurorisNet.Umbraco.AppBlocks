using System.Reflection;
using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

public sealed class IdentityTests
{
    private static ClaimsPrincipal Principal(string scheme, string id = "42") => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id)], scheme));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backoffice_tickets_use_the_users_guid_as_the_application_account_key(bool legacyId)
    {
        var key = Guid.NewGuid();
        var subject = legacyId ? "42" : key.ToString("B").ToUpperInvariant();
        var principal = Principal(Constants.Security.BackOfficeExposedAuthenticationType, subject);
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaim(new Claim(ApplicationAccessPolicy.AccountKeyClaim, subject));
        if (legacyId) Assert.Empty(ApplicationAccessPolicy.UserKey(principal));

        IUser? user = Stub<IUser>((method, _) => method.Name == "get_Key" ? key : throw new NotImplementedException(method.Name));
        var users = Stub<IUserService>((method, args) => legacyId && method.Name == "GetUserById" && Equals(args![0], 42)
            ? user : throw new NotImplementedException(method.Name));
        var authentication = Stub<IAuthenticationService>((method, args) => method.Name == "AuthenticateAsync"
            && Equals(args![1], identity.AuthenticationType) ? Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, identity.AuthenticationType!)))
            : throw new NotImplementedException(method.Name));
        using var services = new ServiceCollection().AddSingleton(users).AddSingleton(authentication).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };

        Assert.Same(principal, await ApplicationAccessPolicy.BackOfficeTicketAsync(context));
        Assert.Equal(subject, identity.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        Assert.Equal(key.ToString("D"), Assert.Single(identity.FindAll(ApplicationAccessPolicy.AccountKeyClaim)).Value);
        Assert.Equal($"backoffice:{key:D}", ApplicationAccessPolicy.UserKey(principal));
        if (legacyId)
        {
            user = null;
            Assert.Null(await ApplicationAccessPolicy.BackOfficeTicketAsync(context));
            Assert.True(await new ApplicationAccessPolicy(users).HasBackOfficeTicketAsync(context));
        }
    }

    [Fact]
    public async Task Administrator_groups_named_in_settings_pass_the_administrator_check_beside_Umbracos_own()
    {
        IReadOnlyUserGroup[] groups = [Group("Site operations", "siteOperations")];
        var user = Stub<IUser>((method, _) => method.Name switch {
            "get_IsApproved" => true, "get_IsLockedOut" => false, "get_Groups" => groups, _ => throw new NotImplementedException(method.Name),
        });
        var users = Stub<IUserService>((method, _) => method.Name == "GetAsync" ? Task.FromResult<IUser?>(user) : throw new NotImplementedException(method.Name));
        var principal = Principal(Constants.Security.BackOfficeAuthenticationType, Guid.NewGuid().ToString());
        // An unconfigured group does not grant administration.
        Assert.False(await new ApplicationAccessPolicy(users).IsBackOfficeAdministratorAsync(principal));
        Assert.False(await new ApplicationAccessPolicy(users, Microsoft.Extensions.Options.Options.Create(new AdministratorOptions())).IsBackOfficeAdministratorAsync(principal));
        Assert.True(await new ApplicationAccessPolicy(users, Microsoft.Extensions.Options.Options.Create(new AdministratorOptions { AdministratorGroups = ["SITEOPERATIONS"] }))
            .IsBackOfficeAdministratorAsync(principal));
        groups = [Group("Administrators", Constants.Security.AdminGroupAlias)];
        Assert.True(await new ApplicationAccessPolicy(users).IsBackOfficeAdministratorAsync(principal));
        groups = [Group("AppBlocks administrators", "appBlocksAdministrator")];
        Assert.True(await new ApplicationAccessPolicy(users).IsBackOfficeAdministratorAsync(principal));
    }

    private static IReadOnlyUserGroup Group(string name, string alias, Guid? key = null) => Stub<IReadOnlyUserGroup>((method, _) => method.Name switch {
        "get_Key" => key ?? AurorisNet.AppBlocks.Blocks.BlockDefinitionKeys.Key("test-group:" + name), "get_Name" => name, "get_Alias" => alias, _ => throw new NotImplementedException(method.Name),
    });
    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> invoke) where T : class {
        var proxy = DispatchProxy.Create<T, ServiceStub>(); ((ServiceStub)(object)proxy).Call = invoke; return proxy;
    }
    public class ServiceStub : DispatchProxy {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    }
}
