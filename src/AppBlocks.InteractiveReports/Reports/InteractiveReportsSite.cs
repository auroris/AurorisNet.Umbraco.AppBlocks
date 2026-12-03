using System.Security.Claims;
using InteractiveReport.AspNetCore;
using InteractiveReport.Client.FileDownload;
using InteractiveReport.Client.Json;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Connections;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;
using Umbraco.Cms.Core;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>Registers Interactive Reports with the site's databases and Umbraco-backed authorization.</summary>
public static class InteractiveReportsSite
{
    /// <summary>Default route prefix of the JSON client: the REST API, the viewer and administration pages, and the packaged assets.</summary>
    public const string ReportsRoute = "/api/reports";

    /// <summary>Default route prefix of the file-download client.</summary>
    public const string DownloadRoute = "/api/download";

    /// <summary>Route prefix of the JSON client under <see cref="AppBlocksRoutes.Root"/>, defaulting to <see cref="ReportsRoute"/>.</summary>
    public static string ReportsRouteFor(IConfiguration? configuration) => AppBlocksRoutes.Under(configuration, "reports");

    /// <summary>Route prefix of the file-download client under <see cref="AppBlocksRoutes.Root"/>, defaulting to <see cref="DownloadRoute"/>.</summary>
    public static string DownloadRouteFor(IConfiguration? configuration) => AppBlocksRoutes.Under(configuration, "download");

    /// <summary>Backoffice report routes always use the backoffice identity, even when a member is also signed in.</summary>
    public const string BackOfficeReportsRoute = "/umbraco/reports";
    public const string BackOfficeDownloadRoute = "/umbraco/report-download";

    /// <summary>The embedded definitions of the reports every site gets.</summary>
    private const string BuiltInReportsResource = "AppBlocks.InteractiveReports.Reports.umbraco-reports.json";

    private static readonly PathString[] BackOfficeReportPaths = [BackOfficeReportsRoute, BackOfficeDownloadRoute];

    /// <summary>
    /// Registers the package: Umbraco's own database as <see cref="ConnectionCatalog.UmbracoConnection"/>, opened as AppBlocks
    /// opens it, the built-in audit reports, the JSON and download clients, the authorization bridge, and the virtual-path link fix.
    /// <paramref name="configure"/> customizes the report engine through the same builder.
    /// </summary>
    internal static IUmbracoBuilder AddInteractiveReportsSite(
        this IUmbracoBuilder builder,
        IConfiguration configuration,
        Action<InteractiveReportBuilder>? configure = null)
    {
        var services = builder.Services;

        var reports = services.AddInteractiveReports(configuration)
            .AddConnection(ConnectionCatalog.UmbracoConnection, provider => provider.GetRequiredService<ConnectionCatalog>().Openable(ConnectionCatalog.UmbracoConnection))
            .UseAdministrators(async (request, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await request.RequestServices.GetRequiredService<IReportAccessPolicy>().IsAdministratorAsync(request.User);
            })
            .UseUserProvider<ReportAdministrationUsers>()
            .UseRowRestrictions((request, cancellationToken) =>
                request.RequestServices.GetRequiredService<RecentPagesReport>().RestrictAsync(request, cancellationToken))
            .UseRowRestrictions((request, cancellationToken) =>
                request.RequestServices.GetRequiredService<AurorisNet.AppBlocks.InteractiveReports.DataSources.DataSourceReportAccess>().RestrictAsync(request, cancellationToken))
            .UseAuthorization((request, cancellationToken) =>
                request.RequestServices.GetRequiredService<IReportAccessPolicy>().AuthorizeAsync(request, cancellationToken));
        configure?.Invoke(reports);
        services.PostConfigure<InteractiveReportOptions>(options =>
        {
            if (string.IsNullOrWhiteSpace(options.IdentityClaim)) options.IdentityClaim = ApplicationAccessPolicy.AccountKeyClaim;
        });

        services.AddOptions<InteractiveReportOptions>()
            .Validate(options => options.IdentityClaim != ClaimTypes.NameIdentifier,
                "InteractiveReport:IdentityClaim must not be the name identifier claim, which holds a member's numeric id. Leave it empty to use urn:appblocks:account-key.")
            .ValidateOnStart();

        services.AddOptions<AppBlocksOptions>().Bind(configuration.GetSection(AppBlocksOptions.Section)).ValidateOnStart();
        services.AddBuiltInReports(configuration);
        services.AddInteractiveReportJson();
        services.AddInteractiveReportFileDownload();
        services.AddScoped<RecentPagesReport>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy(ReportAdministratorRequirement.Policy,
                policy => policy.AddRequirements(new ReportAdministratorRequirement()));
            options.AddPolicy(RecentPagesReport.Policy,
                policy => policy.AddRequirements(new BackOfficeContentReportRequirement()));
        });
        services.AddSingleton<IAuthorizationHandler, ReportAdministratorHandler>();
        services.AddSingleton<IAuthorizationHandler, BackOfficeContentReportHandler>();

        // Definitions are written as if the site were at the root; this applies
        // Umbraco:CMS:Hosting:ApplicationVirtualPath to the URLs they emit.
        services.AddSingleton<IPostConfigureOptions<InteractiveReportOptions>, ReportLinksUnderVirtualPath>();
        return builder;
    }

    /// <summary>
    /// The content, member and media reports every site gets, read from the
    /// embedded <c>umbraco-reports.json</c>, which has the same shape as the <c>InteractiveReport</c>
    /// section of appsettings.json. A site's own definition of the same name wins, so a site can
    /// adjust or replace them there. Set <see cref="AppBlocksOptions.IncludeBackOfficeReports"/> to include these reports.
    /// </summary>
    private static void AddBuiltInReports(this IServiceCollection services, IConfiguration configuration)
        => services.AddOptions<InteractiveReportOptions>().Configure<IOptions<AppBlocksOptions>>((options, appBlocks) =>
        {
            if (!appBlocks.Value.IncludeBackOfficeReports) return;
            using var stream = typeof(InteractiveReportsSite).Assembly.GetManifestResourceStream(BuiltInReportsResource)
                ?? throw new InvalidOperationException($"Embedded resource {BuiltInReportsResource} is missing.");
            var builtIn = new InteractiveReportOptions();
            new ConfigurationBuilder().AddJsonStream(stream).Build().GetSection("InteractiveReport").Bind(builtIn);
            builtIn.Reports[RecentPagesReport.Name].Sql = RecentPagesReport.PrepareSql(
                builtIn.Reports[RecentPagesReport.Name].Sql, configuration);
            foreach (var (name, definition) in builtIn.Reports)
                options.Reports.TryAdd(name, definition);
        });

    /// <summary>
    /// Authenticates report requests with each Umbraco scheme so the package sees whichever
    /// identity the browser carries. Umbraco's authentication middleware only applies the
    /// default (member) scheme. The companion installs this middleware through its Umbraco pipeline filter.
    /// </summary>
    internal static IApplicationBuilder UseInteractiveReportsSite(this IApplicationBuilder app)
    {
        var configuration = app.ApplicationServices.GetService<IConfiguration>();
        PathString[] reportPaths = [ReportsRouteFor(configuration), DownloadRouteFor(configuration), .. BackOfficeReportPaths];
        app.UseWhen(
            context => reportPaths.Any(path => context.Request.Path.StartsWithSegments(path)),
            branch => branch.Use(async (context, next) =>
            {
                var backOffice = BackOfficeReportPaths.Any(path => context.Request.Path.StartsWithSegments(path));
                var principal = backOffice
                    ? await ApplicationAccessPolicy.BackOfficeTicketAsync(context)
                    : await context.RequestServices.GetRequiredService<ApplicationAccessPolicy>().WebsitePrincipalAsync(context);
                context.User = principal ?? AppPageAccess.Anonymous;
                await next(context);
            }));
        return app;
    }
}
