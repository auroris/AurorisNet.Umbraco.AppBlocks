using AurorisNet.AppBlocks.AntiSpam;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.AntiSpamFormComponent;

[ComposeAfter(typeof(AntiSpamComposer))]
public sealed class AntiSpamFormComponentComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAntiSpamFormComponent();
}

public static class AntiSpamFormComponentExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Anti-spam block, and the AntiSpam plugin it presents, once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddAntiSpamFormComponent(this IUmbracoBuilder builder)
    {
        builder.AddAntiSpam();
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, BlockDefinitionKeys.AntiSpamAlias, "Form fields", restrictToGroupAreas: true, columnSpanOptions: [12, 8, 6, 4]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(AntiSpamFormComponentComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddScoped<AntiSpamGate>();
        services.AddScoped<IAppBlockPlugin, AntiSpamBlockPlugin>();
        services.AddScoped<IFormSubmissionGate>(provider => provider.GetRequiredService<AntiSpamGate>());
        return builder;
    }
}
