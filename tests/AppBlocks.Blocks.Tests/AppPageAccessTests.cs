using System.Reflection;
using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.AuthorizationStatus;

namespace AurorisNet.AppBlocks.Tests;

public sealed class AppPageAccessTests
{
    private static ClaimsPrincipal Principal(string scheme, string id = "42") => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id)], scheme));

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(false, true, true)]
    [InlineData(true, null, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Backoffice_users_reach_open_pages_and_pass_Public_Access_only_when_a_host_admission_admits_them(bool protectedPage, bool? admits, bool allowed)
    {
        var key = Guid.NewGuid();
        var pageKey = Guid.NewGuid();
        var principal = Principal(Constants.Security.BackOfficeAuthenticationType, key.ToString());
        var admitted = Principal("HostAdmission", "7");
        var user = Stub<IUser>((method, _) => method.Name switch {
            "get_IsApproved" => true, "get_IsLockedOut" => false,
            _ => throw new NotImplementedException(method.Name),
        });
        var users = Stub<IUserService>((method, _) => method.Name == "GetAsync" ? Task.FromResult<IUser?>(user) : throw new NotImplementedException(method.Name));
        var authentication = Stub<IAuthenticationService>((method, args) => method.Name == "AuthenticateAsync"
            ? Task.FromResult((string)args![1]! == Constants.Security.BackOfficeAuthenticationType
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, Constants.Security.BackOfficeAuthenticationType)) : AuthenticateResult.NoResult())
            : throw new NotImplementedException(method.Name));
        using var services = new ServiceCollection().AddSingleton(authentication).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var protection = Stub<IPublicAccessService>((method, _) => method.Name == "IsProtected"
            ? (protectedPage ? Attempt<PublicAccessEntry>.Succeed(new(Guid.NewGuid(), 42, 43, 44, [])) : Attempt<PublicAccessEntry>.Fail())
            : throw new NotImplementedException(method.Name));
        var page = Stub<IPublishedContent>((method, _) => method.Name switch {
            "get_Path" => "-1,42", "get_Key" => pageKey, _ => throw new NotImplementedException(method.Name),
        });
        // A host's rule is asked only once Umbraco has refused: a protected page and no Member session.
        var asked = 0;
        IProtectedPageAdmission Admission(ClaimsPrincipal? answer) => Stub<IProtectedPageAdmission>((method, args) => {
            Assert.Equal("AdmitAsync", method.Name); Assert.True(protectedPage);
            Assert.Same(context, args![0]); Assert.Same(page, args[1]);
            asked++; return Task.FromResult(answer);
        });
        // No rule at all is AppBlocks' own default. An unauthenticated answer counts as no answer, and the first
        // authenticated answer decides without asking the rules after it.
        IProtectedPageAdmission[] admissions = admits switch {
            null => [],
            false => [Admission(AppPageAccess.Anonymous)],
            true => [Admission(null), Admission(admitted), Stub<IProtectedPageAdmission>(Never)],
        };
        var http = new HttpContextAccessor { HttpContext = context };
        var defaults = new ApplicationAccessPolicy(users);
        var noHostRules = new AppPageAccess(null!, Stub<IPublicAccessChecker>(Never), http, defaults, protection, []);
        Assert.Null(await defaults.WebsitePrincipalAsync(context));
        Assert.Null(await noHostRules.UserAsync(page));
        var visitor = await noHostRules.VisitorAsync(page);
        if (protectedPage) Assert.Null(visitor);
        else Assert.False(visitor!.Identity!.IsAuthenticated);

        // A host rule applies to protected pages even when backoffice users are excluded from open website sessions.
        var hostAdmissionOnly = new AppPageAccess(null!, Stub<IPublicAccessChecker>(Never), http, defaults, protection, admissions);
        var hostAdmitted = await hostAdmissionOnly.UserAsync(page);
        if (!protectedPage) { Assert.Null(hostAdmitted); Assert.Equal(0, asked); }
        else
        {
            Assert.Equal(allowed, hostAdmitted is not null);
            Assert.Equal(admits switch { null => 0, false => 1, true => 2 }, asked);
            if (allowed) Assert.Same(admitted, hostAdmitted);
        }
        asked = 0;

        var access = new AppPageAccess(null!, Stub<IPublicAccessChecker>(Never), http,
            new ApplicationAccessPolicy(users, website: Microsoft.Extensions.Options.Options.Create(new WebsiteIdentityOptions { IncludeBackOfficeUsers = true })), protection, admissions);
        var result = await access.UserAsync(page);
        Assert.Equal(allowed, result is not null);
        if (!protectedPage) { Assert.Equal(0, asked); Assert.Same(principal, result); }
        else Assert.Equal(admits switch { null => 0, false => 1, true => 2 }, asked);
        if (protectedPage && allowed) Assert.Same(admitted, result);
    }

    [Theory]
    [InlineData(PublicAccessStatus.AccessAccepted, false)]
    [InlineData(PublicAccessStatus.AccessDenied, false)]
    [InlineData(PublicAccessStatus.AccessAccepted, true)]
    [InlineData(PublicAccessStatus.AccessDenied, true)]
    public async Task The_page_policy_admits_a_backoffice_only_caller_when_the_Member_cookie_is_also_on_the_request(PublicAccessStatus memberAccess, bool protectedPage)
    {
        var pageKey = Guid.NewGuid(); var userKey = Guid.NewGuid();
        var member = Principal(IdentityConstants.ApplicationScheme, "7");
        var backOffice = Principal(Constants.Security.BackOfficeAuthenticationType, userKey.ToString());
        var authentication = Stub<IAuthenticationService>((method, args) => method.Name == "AuthenticateAsync" ? Task.FromResult((string)args![1]! is var scheme
            && scheme == IdentityConstants.ApplicationScheme ? AuthenticateResult.Success(new AuthenticationTicket(member, scheme))
            : scheme == Constants.Security.BackOfficeAuthenticationType ? AuthenticateResult.Success(new AuthenticationTicket(backOffice, scheme))
            : AuthenticateResult.NoResult()) : throw new NotImplementedException(method.Name));
        var user = Stub<IUser>((method, _) => method.Name switch {
            "get_IsApproved" => true, "get_IsLockedOut" => false, _ => throw new NotImplementedException(method.Name),
        });
        var users = Stub<IUserService>((method, _) => method.Name == "GetAsync" ? Task.FromResult<IUser?>(user) : throw new NotImplementedException(method.Name));
        var blocks = Stub<IPublishedPropertyType>((method, _) => method.Name == "get_EditorAlias" ? "Umbraco.BlockGrid" : throw new NotImplementedException(method.Name));
        var type = Stub<IPublishedContentType>((method, _) => method.Name == "get_PropertyTypes" ? new[] { blocks } : throw new NotImplementedException(method.Name));
        var page = Stub<IPublishedContent>((method, _) => method.Name switch {
            "get_Id" => 42, "get_Key" => pageKey, "get_Path" => "-1,42", "get_ContentType" => type, _ => throw new NotImplementedException(method.Name),
        });
        var cache = Stub<Umbraco.Cms.Core.PublishedCache.IPublishedContentCache>((method, args) => method.Name == "GetByIdAsync" && Equals(args![0], pageKey)
            ? Task.FromResult<IPublishedContent?>(page) : throw new NotImplementedException(method.Name));
        var umbraco = Stub<Umbraco.Cms.Core.Web.IUmbracoContext>((method, _) => method.Name == "get_Content" ? cache : throw new NotImplementedException(method.Name));
        var factory = Stub<Umbraco.Cms.Core.Web.IUmbracoContextFactory>((method, _) => method.Name == "EnsureUmbracoContext"
            ? new Umbraco.Cms.Core.UmbracoContextReference(umbraco, false, Stub<Umbraco.Cms.Core.Web.IUmbracoContextAccessor>(Never)) : throw new NotImplementedException(method.Name));
        var checker = Stub<IPublicAccessChecker>((method, _) => method.Name == "HasMemberAccessToContentAsync" ? Task.FromResult(memberAccess) : throw new NotImplementedException(method.Name));
        var http = new HttpContextAccessor();
        var publicAccess = Stub<IPublicAccessService>((method, _) => method.Name == "IsProtected"
            ? protectedPage ? Attempt<PublicAccessEntry>.Succeed(null!) : Attempt<PublicAccessEntry>.Fail() : throw new NotImplementedException(method.Name));
        // On a protected page the User is the host's to admit, as a rule that admits a page's editors does.
        IProtectedPageAdmission[] admissions = protectedPage
            ? [Stub<IProtectedPageAdmission>((method, _) => method.Name == "AdmitAsync" ? Task.FromResult<ClaimsPrincipal?>(backOffice) : throw new NotImplementedException(method.Name))]
            : [];
        var access = new AppPageAccess(new AppBlockContent(factory, http), checker, http, new ApplicationAccessPolicy(users), publicAccess, admissions);
        using var services = new ServiceCollection().AddSingleton(authentication).AddSingleton(access).BuildServiceProvider();
        http.HttpContext = new DefaultHttpContext { RequestServices = services };
        var handler = new AppPageAuthorizationHandler(http);
        async Task<bool> Admits(ClaimsPrincipal caller)
        {
            var context = new Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext([new AppPageRequirement(pageKey)], caller, null);
            await handler.HandleAsync(context);
            return context.HasSucceeded;
        }
        var accepted = memberAccess == PublicAccessStatus.AccessAccepted;
        // A backoffice-only route strips the Member on purpose, so the Member cookie is not the caller there: the page answers for the User alone, whatever Public Access would say about the Member,
        // and on a protected page the Member cookie does not stop the host's rule from admitting the User.
        Assert.Same(accepted ? member : null, await access.UserAsync(page));
        Assert.True(await Admits(backOffice));
        Assert.Equal(accepted, await Admits(new ClaimsPrincipal(member.Identities.Concat(backOffice.Identities))));
        Assert.Equal(accepted, await Admits(member));
        // Another account, or the same identifier from another store, is not the page's person.
        Assert.False(await Admits(Principal(Constants.Security.BackOfficeAuthenticationType, Guid.NewGuid().ToString())));
        Assert.False(await Admits(Principal(Constants.Security.BackOfficeAuthenticationType, "7")));
        Assert.False(await Admits(AppPageAccess.Anonymous));
    }

    [Theory]
    [InlineData(PublicAccessStatus.AccessAccepted, true)]
    [InlineData(PublicAccessStatus.AccessDenied, false)]
    public async Task An_existing_Member_session_is_not_replaced_by_a_backoffice_session(PublicAccessStatus status, bool allowed)
    {
        var member = Principal(IdentityConstants.ApplicationScheme);
        var authentication = Stub<IAuthenticationService>((method, args) => {
            Assert.Equal("AuthenticateAsync", method.Name);
            return Task.FromResult((string)args![1]! == IdentityConstants.ApplicationScheme
                ? AuthenticateResult.Success(new AuthenticationTicket(member, IdentityConstants.ApplicationScheme)) : AuthenticateResult.NoResult());
        });
        using var services = new ServiceCollection().AddSingleton(authentication).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var checker = Stub<IPublicAccessChecker>((method, args) => {
            Assert.Equal("HasMemberAccessToContentAsync", method.Name);
            Assert.Same(member, args![1]); return Task.FromResult(status);
        });
        var page = Stub<IPublishedContent>((method, _) => method.Name == "get_Id" ? 42 : throw new NotImplementedException(method.Name));
        // Umbraco decides for a Member. A refused Member is never replaced by another account, so a host's admission is not asked.
        var access = new AppPageAccess(null!, checker, new HttpContextAccessor { HttpContext = context },
            new ApplicationAccessPolicy(Stub<IUserService>(Never)), Stub<IPublicAccessService>(Never), [Stub<IProtectedPageAdmission>(Never)]);
        Assert.Equal(allowed, await access.UserAsync(page) is not null);
        Assert.Null(await access.AdmittedAsync(context, page));
    }

    private static object? Never(MethodInfo method, object?[]? args) => throw new InvalidOperationException("Unexpected service call: " + method.Name);
    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> invoke) where T : class {
        var proxy = DispatchProxy.Create<T, ServiceStub>(); ((ServiceStub)(object)proxy).Call = invoke; return proxy;
    }
    public class ServiceStub : DispatchProxy {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    }
}
