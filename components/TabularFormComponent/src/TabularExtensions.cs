using Microsoft.Extensions.DependencyInjection.Extensions;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.Tabular;

public static class TabularExtensions
{
    private sealed class Registration;

    /// <summary>The Tabular form block's services: its limits, the shared owner resolution and the block's access rules. The endpoints are mapped by <see cref="TabularEndpoints.MapTabular"/>.</summary>
    public static IUmbracoBuilder AddTabular(this IUmbracoBuilder builder) => builder.AddTabularFormComponent();

    /// <summary>Registers the tabular default pack, including its block, definitions and transactional detail handler.</summary>
    public static IUmbracoBuilder AddTabularFormComponent(this IUmbracoBuilder builder)
    {
        if (builder.Services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.Services.AddSingleton<Registration>();
        var assembly = typeof(TabularExtensions).Assembly;
        builder.Services.AddSingleton(new PackageDefinitions(assembly));
        builder.Services.AddControllersWithViews().AddApplicationPart(assembly);
        builder.Services.AddScoped<IAppBlockPlugin, TabularBlockPlugin>();
        builder.Services.AddScoped<TabularPresenter>();
        builder.Services.AddScoped<IFormDetailHandler, TabularDetailHandler>();
        builder.Services.AddOptions<TabularOptions>().Bind(builder.Config.GetSection(TabularOptions.Section))
            .Validate(options => options.MaxRows >= 1, "AppBlocks:Tabular:MaxRows must be at least 1.")
            .ValidateOnStart();
        // Shared with Attachments, so either feature works without the other.
        builder.Services.TryAddScoped<BlockOwnerAccess>();
        builder.Services.TryAddScoped<TabularAccess>();
        return builder;
    }
}
