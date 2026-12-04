using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.Schedules;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class SchedulesComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddScheduleFormComponent();
}

public static class ScheduleExtensions
{
    private sealed class Registration;

    public static IUmbracoBuilder AddSchedules(this IUmbracoBuilder builder) => builder.AddScheduleFormComponent();

    /// <summary>Registers the Schedule block and its services once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddScheduleFormComponent(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, BlockDefinitionKeys.ScheduleAlias, "Content", columnSpanOptions: [12]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(SchedulesComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddOptions<ScheduleOptions>().Bind(builder.Config.GetSection(ScheduleOptions.Section))
            .Validate(options => options.MaxDays >= 1, "AppBlocks:Schedule:MaxDays must be at least 1.")
            .Validate(options => options.MaxHourDays >= 1, "AppBlocks:Schedule:MaxHourDays must be at least 1.")
            .Validate(options => options.MaxBars >= 1, "AppBlocks:Schedule:MaxBars must be at least 1.")
            .Validate(options => options.MaxRows >= 1, "AppBlocks:Schedule:MaxRows must be at least 1.")
            .ValidateOnStart();
        services.AddScoped<ScheduleSources>();
        services.AddScoped<ScheduleQueries>();
        services.AddScoped<SchedulePresenter>();
        services.AddScoped<IAppBlockPlugin, SchedulesBlockPlugin>();
        return builder;
    }
}
