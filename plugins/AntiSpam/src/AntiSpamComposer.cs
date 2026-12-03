using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.AntiSpam;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class AntiSpamComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAntiSpam();
}

public static class AntiSpamExtensions
{
    private sealed class Registration;

    /// <summary>Registers the AntiSpam plugin once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddAntiSpam(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, BlockDefinitionKeys.AntiSpamAlias, "Form fields", restrictToGroupAreas: true, columnSpanOptions: [12, 8, 6, 4]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(AntiSpamComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddSingleton<AntiSpamSettings>();
        services.AddSingleton<AntiSpamHealth>();
        services.AddScoped<AntiSpamGate>();
        services.AddScoped<IAppBlocksCatalogueContributor, AntiSpamCatalogue>();
        // No redirects, so the secret goes only to the service's own address. An answer is a few hundred bytes.
        services.AddHttpClient(SiteVerifyService.ClientName, client => { client.Timeout = AntiSpamGate.Timeout; client.MaxResponseContentBufferSize = 64 * 1024; })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IAntiSpamService, TurnstileService>();
        services.AddSingleton<IAntiSpamService, RecaptchaV2Service>();
        services.AddSingleton<IAntiSpamService, RecaptchaV3Service>();
        services.AddSingleton<IAntiSpamService, HCaptchaService>();
        services.AddScoped<IAppBlockPlugin, AntiSpamBlockPlugin>();
        services.AddScoped<IFormSubmissionGate>(provider => provider.GetRequiredService<AntiSpamGate>());
        services.AddScoped<Databases.IAppBlocksHealthContributor, AntiSpamHealthContributor>();
        return builder;
    }
}
