using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.BasicDataTypeComponents;

public static class BasicDataTypeComponentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the basic data types once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddBasicDataTypeComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        services.AddSingleton(new PackageDefinitions(typeof(BasicDataTypeComponentsExtensions).Assembly));
        return builder;
    }
}
