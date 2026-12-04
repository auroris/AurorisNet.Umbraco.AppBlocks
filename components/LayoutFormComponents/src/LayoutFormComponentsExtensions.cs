using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.LayoutFormComponents;

public static class LayoutFormComponentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the column layouts, regions and fieldset once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddLayoutFormComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        var assembly = typeof(LayoutFormComponentsExtensions).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        foreach (var block in LayoutBlock.All) services.AddSingleton<IAppBlockPlugin>(block);
        return builder;
    }
}
