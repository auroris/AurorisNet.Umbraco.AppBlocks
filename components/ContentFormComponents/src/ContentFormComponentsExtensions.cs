using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.ContentFormComponents;

public static class ContentFormComponentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Rich text, HTML, CSS and JavaScript blocks once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddContentFormComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        var assembly = typeof(ContentFormComponentsExtensions).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        foreach (var block in ContentBlock.All) services.AddSingleton<IAppBlockPlugin>(block);
        return builder;
    }
}
