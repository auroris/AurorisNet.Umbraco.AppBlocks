using static AurorisNet.AppBlocks.ServiceDecoration;
using AurorisNet.AppBlocks.InteractiveReports.Connections;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.Setup;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.AspNetCore;
using InteractiveReport.Client.FileDownload;
using InteractiveReport.Client.Json;
using InteractiveReport.Core.Definitions;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.SavedReports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Web.Common.ApplicationBuilder;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;

using AurorisNet.AppBlocks.InteractiveReports;

namespace AurorisNet.AppBlocks;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class InteractiveReportsComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAppBlocksInteractiveReports();
}

public static class InteractiveReportsExtensions
{
    private sealed record Registration(InteractiveReportBuilder Reports);

    /// <summary>Adds the optional reports companion. Its composer calls this automatically when installed.</summary>
    public static IUmbracoBuilder AddAppBlocksInteractiveReports(this IUmbracoBuilder builder, Action<InteractiveReportBuilder>? configure = null)
    {
        var services = builder.Services;
        if (services.FirstOrDefault(d => d.ServiceType == typeof(Registration))?.ImplementationInstance is Registration existing)
        {
            configure?.Invoke(existing.Reports);
            return builder;
        }

        builder.AddAppBlocks(blocks =>
        {
            blocks.AddKeySegmentContentType(PublishedReportCatalog.ReportAlias);
        });
        services.TryAddScoped<IReportAccessPolicy, DefaultReportAccessPolicy>();
        services.AddControllersWithViews().AddApplicationPart(typeof(InteractiveReportsExtensions).Assembly);
        services.AddAppBlocksTranslations(typeof(InteractiveReportsExtensions).Assembly);
        PackageDefinitions.Register(services, typeof(InteractiveReportsExtensions).Assembly);
        services.AddScoped<IAppBlocksCatalogueContributor, ReportCatalogueContributor>();
        services.AddSingleton<ReportPrintPreviews>();
        services.AddSingleton<ReportSourcePreviews>();

        builder.AddInteractiveReportsSite(builder.Config, reports =>
        {
            reports.AddConnectionsFrom((AppBlocksBuilder)services.Single(d => d.ServiceType == typeof(AppBlocksBuilder)).ImplementationInstance!);
            // Search and sort on SQLite by the text rules AppBlocks puts on every connection it opens.
            reports.UseSqliteText(ManagedReportCompiler.SqliteText);
            configure?.Invoke(reports);
            services.AddSingleton(new Registration(reports));
        });
        services.PostConfigure<InteractiveReportOptions>(options =>
        {
            if (string.IsNullOrWhiteSpace(options.SavedReports.Connection) && string.IsNullOrWhiteSpace(options.SavedReports.DataSource))
                options.SavedReports.Connection = ConnectionCatalog.ApplicationConnection;
        });
        Decorate<IReportConnectionFactory>(services, (sp, inner) => new ManagedConnectionFactory(inner, sp.GetRequiredService<ConnectionCatalog>()));
        WrapSavedReportStore(services);
        // Connections only the report builder has remain available to forms without making the base depend on reporting.
        Decorate<IApplicationConnectionFactory>(services, (sp, inner) => new ReportConnectionBridge(inner,
            sp.GetRequiredService<AppBlocksBuilder>(), sp.GetRequiredService<ConnectionCatalog>(),
            sp.GetRequiredService<IReportConnectionFactory>(), sp.GetRequiredService<ReportDefinitionCompiler>()));
        WrapReportDefinitionStore(services);
        services.AddScoped<PublishedReportCatalog>();
        services.AddScoped<AurorisNet.AppBlocks.Schedules.IScheduleSourceProvider, ReportScheduleSources>();
        services.AddScoped<DataSourceReportBindings>();
        services.AddScoped<DataSourceReportAccess>();
        var original = services.Last(d => d.ServiceType == typeof(IContextParameterResolver));
        services.Add(new ServiceDescriptor(typeof(OriginalContextParameters), sp => new OriginalContextParameters(
            (IContextParameterResolver)Create(sp, original)), original.Lifetime));
        services.Replace(new ServiceDescriptor(typeof(IContextParameterResolver), typeof(DataSourceContextParameters), original.Lifetime));
        builder.AddNotificationAsyncHandler<ContentPublishingNotification, PublishedReportValidator>();
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks.InteractiveReports")
        {
            PostPipeline = app => app.UseInteractiveReportsSite(),
            PostMapEndpoints = endpoints => endpoints.MapAppBlocksInteractiveReports(),
        }));
        return builder;
    }

    /// <summary>Gives the report engine a builder's connections, now and as they are added.</summary>
    public static InteractiveReportBuilder AddConnectionsFrom(this InteractiveReportBuilder reports, AppBlocksBuilder connections)
    {
        connections.RegisterConnections((name, factory, dialect) => {
            if (dialect is { } declared) reports.AddConnection(name, factory, ReportConnectionBridge.ToReportDialect(declared));
            else reports.AddConnection(name, factory);
        });
        return reports;
    }

    /// <summary>
    /// Reports must not depend on their saved views: while the store's table cannot be used, reads answer as an empty store.
    /// The wrapper keeps the lifetime the last store was registered with; what it knows about the table is kept once for the site.
    /// </summary>
    internal static void WrapSavedReportStore(IServiceCollection services)
    {
        var savedStore = services.Last(d => !d.IsKeyedService && d.ServiceType == typeof(ISavedReportStore));
        services.TryAddSingleton<SavedViewReadiness>();
        services.Add(new ServiceDescriptor(typeof(SavedViewStore), sp => new SavedViewStore((ISavedReportStore)Create(sp, savedStore), sp.GetRequiredService<ConnectionCatalog>(),
            sp.GetRequiredService<IReportConnectionFactory>(), sp.GetRequiredService<ILogger<SavedViewStore>>(), sp.GetService<IHttpContextAccessor>(), null,
            sp.GetRequiredService<SavedViewReadiness>()), savedStore.Lifetime));
        services.Replace(new ServiceDescriptor(typeof(ISavedReportStore), sp => sp.GetRequiredService<SavedViewStore>(), savedStore.Lifetime));
        // The setup screen reads the store, so it lives no longer than the store does.
        services.Add(new ServiceDescriptor(typeof(IDatabaseSetupFeature), typeof(SavedViewsDatabaseSetup),
            savedStore.Lifetime == ServiceLifetime.Singleton ? ServiceLifetime.Singleton : ServiceLifetime.Scoped));
    }

    /// <summary>Published report definitions and page reports come first; the last registered store keeps answering for the rest, with the lifetime it was registered with.</summary>
    internal static void WrapReportDefinitionStore(IServiceCollection services)
    {
        var configuredStore = services.Last(d => !d.IsKeyedService && d.ServiceType == typeof(IReportDefinitionStore));
        services.Add(new ServiceDescriptor(typeof(ConfiguredReportStore), sp => new ConfiguredReportStore((IReportDefinitionStore)Create(sp, configuredStore)), configuredStore.Lifetime));
        services.Replace(ServiceDescriptor.Scoped<IReportDefinitionStore, AppReportDefinitionStore>());
    }

    internal static void MapAppBlocksInteractiveReports(this IEndpointRouteBuilder endpoints)
    {
        var configuration = endpoints.ServiceProvider.GetService<IConfiguration>();
        var reportsRoute = InteractiveReportsSite.ReportsRouteFor(configuration);
        var downloadRoute = InteractiveReportsSite.DownloadRouteFor(configuration);
        var visitor = endpoints.MapGroup("");
        // A page asks for the viewer's script and help anonymously, and a limit on those would leave it without its report.
        if (configuration?["AppBlocks:RateLimitPolicy"] is { Length: > 0 } policy)
            ((IEndpointConventionBuilder)visitor).Finally(endpoint => {
                if (!endpoint.Metadata.OfType<IAllowAnonymous>().Any()) endpoint.Metadata.Add(new EnableRateLimitingAttribute(policy));
            });
        visitor.MapInteractiveReportJson(reportsRoute);
        visitor.MapReportPrinting(reportsRoute);
        visitor.MapSavedViewsSetupNote();
        visitor.MapInteractiveReportFileDownload(downloadRoute).AddEndpointFilter(ReportActivity.LogDownload);
        endpoints.MapInteractiveReportJson(InteractiveReportsSite.BackOfficeReportsRoute);
        endpoints.MapInteractiveReportFileDownload(InteractiveReportsSite.BackOfficeDownloadRoute).AddEndpointFilter(ReportActivity.LogDownload);
    }

}
