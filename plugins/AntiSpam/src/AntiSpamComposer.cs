using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Composing;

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
        services.AddSingleton<Registration>();
        var assembly = typeof(AntiSpamComposer).Assembly;
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddSingleton<AntiSpamSettings>();
        services.AddSingleton<AntiSpamHealth>();
        services.AddScoped<AntiSpamServices>();
        services.AddScoped<IAppBlocksCatalogueContributor, AntiSpamCatalogue>();
        // No redirects, so the secret goes only to the service's own address. An answer is a few hundred bytes.
        services.AddHttpClient(SiteVerifyService.ClientName, client => { client.Timeout = AntiSpamServices.Timeout; client.MaxResponseContentBufferSize = 64 * 1024; })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IAntiSpamService, TurnstileService>();
        services.AddSingleton<IAntiSpamService, RecaptchaV2Service>();
        services.AddSingleton<IAntiSpamService, RecaptchaV3Service>();
        services.AddSingleton<IAntiSpamService, HCaptchaService>();
        services.AddScoped<Databases.IAppBlocksHealthContributor, AntiSpamHealthContributor>();
        return builder;
    }
}
