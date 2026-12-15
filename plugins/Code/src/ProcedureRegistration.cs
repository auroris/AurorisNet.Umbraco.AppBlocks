using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.AspNetCore.Antiforgery;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Web.Common.ApplicationBuilder;

namespace AurorisNet.AppBlocks.Code;

internal static class ProcedureRegistration
{
    internal static void AddProcedures(this IServiceCollection services, IUmbracoBuilder builder)
    {
        services.AddOptions<ProcedureOptions>().Bind(builder.Config.GetSection(ProcedureOptions.Section))
            .Validate(o => o.MaxBodyBytes > 0 && o.CommandTimeoutSeconds >= 0, "Check the procedure body limit and command timeout.")
            .ValidateOnStart();
        services.AddSingleton<ProcedureStore>();
        services.AddSingleton<ProcedureValidator>();
        services.AddSingleton<DatabaseProcedureExecutor>();
        services.AddSingleton<ProcedureCatalog>();
        services.AddSingleton<IProcedureBridge>(sp => sp.GetRequiredService<ProcedureCatalog>());
        services.AddScoped<IApiRouteSource, ProcedureRoutes>();
        services.AddScoped<CSharpProcedureExecutor>();
        services.AddScoped<ProcedureRunner>();
        services.AddScoped<ProcedureEditor>();
        services.AddScoped<IProcedureInvoker>(sp => sp.GetRequiredService<ProcedureRunner>());
        services.AddScoped<Databases.IAppBlocksHealthContributor, ProcedureHealthContributor>();
        builder.AddProcedureUsages();
        builder.AddNotificationAsyncHandler<UmbracoApplicationStartedNotification, ProcedureStartup>();
        var path = ApiEndpointRoutes.BasePath(builder.Config);
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks.ProcedureBodies")
        {
            PrePipeline = app =>
            {
                var maximum = app.ApplicationServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ProcedureOptions>>().Value.MaxBodyBytes;
                app.Use(next => http => ParameterBinder.LimitAsync(http, next, path, maximum));
            },
        }));
        if (!builder.Config.GetValue<bool>("AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers")) return;
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks.ProcedureTokens")
        {
            PostMapEndpoints = endpoints =>
            {
                var token = endpoints.MapGet(AppBlocksRoutes.Under(builder.Config, "procedures/antiforgery/token"),
                    async (HttpContext http, ApplicationAccessPolicy access, IAntiforgery antiforgery) =>
                    {
                        http.Response.Headers.CacheControl = "no-store";
                        if (await access.BackOfficeUserAsync(http) is not { } user) return Results.Unauthorized();
                        http.User = user;
                        var tokens = antiforgery.GetAndStoreTokens(http);
                        return Results.Json(new { token = tokens.RequestToken, headerName = tokens.HeaderName });
                    });
                if (builder.Config["AppBlocks:RateLimitPolicy"] is { Length: > 0 } policy) token.RequireRateLimiting(policy);
            },
        }));
    }
}
