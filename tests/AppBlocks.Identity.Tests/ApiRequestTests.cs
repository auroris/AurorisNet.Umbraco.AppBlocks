using AurorisNet.AppBlocks.Authentication;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Which requests the Member policy answers with 401 or 403 instead of the login page. <c>MemberAuthorizationTests</c> sends such requests to a site.</summary>
public sealed class ApiRequestTests
{
    [Fact]
    public void A_request_is_API_style_by_path_endpoint_header_or_accepted_type()
    {
        static Microsoft.AspNetCore.Http.HttpContext Request(string path, string? accept = null, string? requestedWith = null)
        {
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Path = path;
            if (accept is not null) context.Request.Headers.Accept = accept;
            if (requestedWith is not null) context.Request.Headers.XRequestedWith = requestedWith;
            return context;
        }
        Assert.True(AppBlocksAuthorization.IsApiRequest(Request("/api/bbs/files")));
        Assert.True(AppBlocksAuthorization.IsApiRequest(Request("/bbs/files", "application/json")));
        Assert.True(AppBlocksAuthorization.IsApiRequest(Request("/bbs/files", requestedWith: "XMLHttpRequest")));
        Assert.False(AppBlocksAuthorization.IsApiRequest(Request("/bbs/files", "text/html,application/xhtml+xml")));
        Assert.False(AppBlocksAuthorization.IsApiRequest(Request("/apiary")));

        // A site that moves the blocks' API root moves what counts as an API path with it.
        using var services = new ServiceCollection().AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppBlocksRoutes.Setting] = "services/" }).Build()).BuildServiceProvider();
        Microsoft.AspNetCore.Http.HttpContext Moved(string path) { var context = Request(path); context.RequestServices = services; return context; }
        Assert.True(AppBlocksAuthorization.IsApiRequest(Moved("/services/bbs/files")));
        Assert.False(AppBlocksAuthorization.IsApiRequest(Moved("/api/bbs/files")));
    }
}
