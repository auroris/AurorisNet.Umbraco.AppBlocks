using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.BasicFormComponents;

public static class BasicFormComponentsExtensions
{
    private sealed class Registration;

    /// <summary>
    /// The pack's blocks in the order <see cref="AddBasicFormComponents"/> registers them, for a validator or form built without a site,
    /// such as in a test.
    /// </summary>
    public static IReadOnlyList<IAppBlockPlugin> Blocks { get; } = [.. BasicFieldBlock.All, EmailLinkBlock.Instance];

    /// <summary>Registers the basic field blocks and the Email link block once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddBasicFormComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        var assembly = typeof(BasicFormComponentsExtensions).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        foreach (var block in Blocks) services.AddSingleton(block);
        return builder;
    }
}
