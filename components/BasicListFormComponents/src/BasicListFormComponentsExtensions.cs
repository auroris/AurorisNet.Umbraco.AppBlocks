using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Setup;

namespace AurorisNet.AppBlocks.BasicListFormComponents;

public static class BasicListFormComponentsExtensions
{
    private sealed class Registration;

    /// <summary>
    /// The pack's blocks in the order <see cref="AddBasicListFormComponents"/> registers them, for a validator or form built without a
    /// site, such as in a test.
    /// </summary>
    public static IReadOnlyList<IAppBlockPlugin> Blocks { get; } = [.. ListFieldBlock.All];

    /// <summary>Registers the Select, Searchable select and Shuttle blocks once for this Umbraco site. <c>AddAppBlocks</c> calls it.</summary>
    public static IUmbracoBuilder AddBasicListFormComponents(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        var assembly = typeof(BasicListFormComponentsExtensions).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddScoped(sp => new ListFieldPresenter(sp.GetRequiredService<ListOfValuesService>().ChoicesAsync,
            sp.GetRequiredService<AppBlocksText>(), sp.GetService<ILogger<ListFieldPresenter>>()));
        foreach (var block in Blocks) services.AddSingleton(block);
        return builder;
    }
}
