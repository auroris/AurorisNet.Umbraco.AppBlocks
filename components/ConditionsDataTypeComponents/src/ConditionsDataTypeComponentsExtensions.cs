using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.ConditionsDataTypeComponents;

public static class ConditionsDataTypeComponentsExtensions
{
    private sealed class Registration;

    /// <summary>Registers the block condition lists once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddConditionsDataTypeComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        services.AddSingleton(new PackageDefinitions(typeof(ConditionsDataTypeComponentsExtensions).Assembly));
        return builder;
    }
}
