using static AurorisNet.AppBlocks.ServiceDecoration;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Connections;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.ApplicationBuilder;
using Umbraco.Cms.Web.Website.Routing;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Tabular;
using AurorisNet.AppBlocks.BasicDataTypeComponents;
using AurorisNet.AppBlocks.BasicFormComponents;
using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.ConditionsDataTypeComponents;
using AurorisNet.AppBlocks.ContentFormComponents;
using AurorisNet.AppBlocks.LayoutFormComponents;

namespace AurorisNet.AppBlocks;

public sealed class AppBlocksComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAppBlocks();
}

public static class AppBlocksExtensions
{
    /// <summary>Automatically called by the composer. Hosts may call it again to register business databases.</summary>
    public static IUmbracoBuilder AddAppBlocks(this IUmbracoBuilder builder, Action<AppBlocksBuilder>? configure = null)
    {
        var services = builder.Services;
        if (services.FirstOrDefault(d => d.ServiceType == typeof(AppBlocksBuilder))?.ImplementationInstance is AppBlocksBuilder existing)
        {
            configure?.Invoke(existing);
            return builder;
        }
        builder.DataValueReferenceFactories().Append<DocumentReferenceTracking>();
        services.PostConfigure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
            Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme, MemberAccountTicket.Configure);
        var connections = new AppBlocksBuilder();
        services.AddSingleton(connections);
        services.AddSingleton(connections.ConnectionRegistry);
        services.AddSingleton(connections.DefinitionRegistry);
        services.AddSingleton(connections.KeySegmentContentTypes);
        connections.AddConnection(ConnectionCatalog.ApplicationConnection, provider => provider.GetRequiredService<ConnectionCatalog>().Openable(ConnectionCatalog.ApplicationConnection));
        configure?.Invoke(connections);
        ConnectionRegistry.AddApplicationConnectionFactory(services);
        services.AddSingleton(new Setup.PackageDefinitions(typeof(AppBlocksExtensions).Assembly));
        // The default packs: the core package installs them, and their definitions install with its own.
        builder.AddBasicDataTypeComponents();
        builder.AddConditionsDataTypeComponents();
        builder.AddContentFormComponents();
        builder.AddLayoutFormComponents();
        builder.AddBasicFormComponents();
        builder.AddBasicListFormComponents();
        services.AddScoped<Setup.SchemaProperties>();
        services.AddSingleton<ConnectionCatalog>();
        services.AddScoped<ConnectionTables>();
        services.AddScoped<AurorisNet.AppBlocks.Forms.Authoring.FormInventory>();
        // Also resolvable on its own, so a site's import tool can install the definitions before it imports what uses them.
        services.AddTransient<Setup.SchemaInstaller>();
        services.AddTransient<Setup.SchemaUsage>();
        // For packages that generate content nodes from code, such as their API endpoints and lists of values.
        services.AddTransient<Setup.OwnedNodeInstaller>();
        // For applications that install pages from code and change them between releases while editors change them too.
        services.AddTransient<Setup.ContentPatcher>();
        // The element types packages allow in a site's Block Grid data types, once the definitions are installed.
        // Also resolvable on its own, for a host that applies them at a point of its own.
        services.AddTransient<Setup.BlockGridAllowances>();
        builder.AddNotificationAsyncHandler<UmbracoApplicationStartedNotification, Setup.BlockGridAllowances>();
        builder.AddNotificationAsyncHandler<Umbraco.Cms.Infrastructure.Migrations.Notifications.MigrationPlansExecutedNotification, Setup.BlockGridAllowances>();
        builder.AddNotificationAsyncHandler<ContentTypeSavedNotification, Setup.BlockGridAllowances>();
        services.TryAddScoped<ApplicationAccessPolicy>();
        // Load-balanced sites are not supported: says so once in the startup log, as the health check does.
        services.AddHostedService<AurorisNet.AppBlocks.Databases.ServerRoleStartupWarning>();
        var mvc = services.AddControllersWithViews();
        foreach (var assembly in new[] {
            typeof(AppBlocksExtensions).Assembly, typeof(AppBlocksText).Assembly, typeof(ConnectionCatalog).Assembly,
            typeof(ApplicationAccessPolicy).Assembly, typeof(Setup.SchemaInstaller).Assembly, typeof(SqlDialect).Assembly,
            typeof(DataSourceRuntime).Assembly, typeof(DataSourceCatalog).Assembly, typeof(AppBlockContent).Assembly,
            typeof(FormResourceRegistry).Assembly, typeof(ApiEndpointCatalog).Assembly,
        }.Distinct()) mvc.AddApplicationPart(assembly);
        services.AddScoped<AppBlockContent>();
        services.AddSingleton<Umbraco.Cms.Infrastructure.Manifest.IPackageManifestReader, BlockTypeAliasesManifest>();
        // The texts the blocks show, with whatever sources a host registers (its Umbraco dictionary among them) answering first.
        services.AddScoped<AppBlocksText>();
        services.AddScoped<AppPageAccess>();
        services.AddScoped<AurorisNet.AppBlocks.Databases.IAppBlocksHealthContributor, AurorisNet.AppBlocks.Databases.PublicReachHealthContributor>();
        services.AddApplicationForms();
        services.AddScoped<FormBlockPresenter>();
        builder.AddDataSources();
        builder.AddApiEndpoints();
        builder.AddTabularFormComponent();
        services.AddScoped<DataSourcePreview>();
        services.AddSingleton<IAuthorizationHandler, AppPageAuthorizationHandler>();
        // The Member policy and antiforgery token endpoint a companion's own controllers use.
        AppBlocksAuthorization.Add(services);
        Decorate<IAuthorizationPolicyProvider>(services, (_, inner) => new AppPagePolicyProvider(inner));
        builder.AddNotificationAsyncHandler<ContentPublishingNotification, AppBlocksValidator>();
        services.AddScoped<AppBlocksValidator>();
        // Bound at startup, so a value that is not AppBlocksPages, AllPages or Off is reported then rather than on the first page.
        services.AddOptions<Publishing.PageCacheOptions>().Bind(builder.Config.GetSection(Publishing.PageCacheOptions.Section)).ValidateOnStart();
        // The optional site time zone: a configured value that is not an IANA id stops the start, naming the setting.
        services.AddSingleton<SiteTimeZoneStore>();
        services.AddOptions<SiteTimeZoneOptions>().Bind(builder.Config.GetSection(SiteTimeZoneOptions.Section))
            .Validate(options => string.IsNullOrWhiteSpace(options.TimeZone) || SiteTimeZoneStore.Find(options.TimeZone) is not null,
                "AppBlocks:TimeZone: " + SiteTimeZoneStore.Problem).ValidateOnStart();
        services.AddScoped<AppPageAssets>();
        services.AddTransient<Microsoft.AspNetCore.Razor.TagHelpers.ITagHelperComponent, AppPageAssetsTagHelperComponent>();
        services.AddScoped<AppBindVariableResolver>();
        services.AddScoped<BlockConditions>();
        builder.AddNotificationAsyncHandler<RoutingRequestNotification, AurorisNet.AppBlocks.Publishing.PageCacheHeaders>();
        // A layout's ApplyCacheHeaders answers 304 after Razor has buffered output, which this filter discards; once, whoever else adds it.
        services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options => { if (!options.Filters.OfType<Publishing.PageCacheResponseFilter>().Any()) options.Filters.Add(new Publishing.PageCacheResponseFilter()); });
        services.AddScoped<IAppBlocksTextSource, UmbracoDictionaryTextSource>();
        // The languages AppBlocks ships (Localisation/*.json), asked after the dictionary and any source a host registers.
        services.AddAppBlocksTranslations(typeof(AppBlocksText).Assembly);
        services.TryAddSingleton<AppBlocksTranslations>();
        services.AddSingleton<IAppBlocksTextSource, ShippedTextSource>();
        // Umbraco's website routing registers the Public Access check; whoever a host's IProtectedPageAdmission admits passes it, as on the blocks' endpoints.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IPublicAccessRequestHandler)))
            Decorate<IPublicAccessRequestHandler>(services, (provider, inner) =>
                new AurorisNet.AppBlocks.Publishing.ProtectedPageAdmissionRequestHandler(inner, provider.GetRequiredService<IPublicAccessService>()));
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks")
        {
            PostMapEndpoints = endpoints => endpoints.MapAppBlocks(),
        }));
        return builder;
    }

    internal static void MapAppBlocks(this IEndpointRouteBuilder endpoints)
    {
        var visitor = endpoints.MapGroup("").AddEndpointFilter(VisitorText.ForRequest);
        visitor.MapApplicationForms();
        visitor.MapTabular();
        visitor.MapApiEndpoints();
        AppBlocksAuthorization.MapAntiforgeryToken(endpoints);
    }

}
