using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.GroupPickerDataTypeComponent;
using AurorisNet.AppBlocks.InteractiveReports;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.InteractiveReportsFormComponent;

[ComposeAfter(typeof(InteractiveReportsComposer))]
public sealed class InteractiveReportsFormComponentComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddInteractiveReportsFormComponent();
}

public static class InteractiveReportsFormComponentExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Interactive Report block once for this Umbraco site, after the reports plugin it presents.</summary>
    public static IUmbracoBuilder AddInteractiveReportsFormComponent(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocksInteractiveReports();
        builder.AddGroupPickerDataTypeComponent();
        services.AddSingleton<Registration>();
        // Full width by default; narrower spans suit a download-only button or a small report, as for other content blocks.
        builder.AddAppBlocks(blocks => blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, ReportBlocks.Alias, "Content", columnSpanOptions: [12, 8, 6, 4]));
        var assembly = typeof(InteractiveReportsFormComponentComposer).Assembly;
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddScoped<InteractiveReportPresenter>();
        services.AddScoped<IReportBlockSource, PublishedReportBlocks>();
        services.AddScoped<IAppBlockPlugin, InteractiveReportBlock>();
        services.AddScoped<IBlockPublishGuard, ReportBlockPublishGuard>();
        return builder;
    }
}
