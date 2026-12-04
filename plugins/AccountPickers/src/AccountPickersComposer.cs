using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.AccountPickers;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class AccountPickersComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAccountPickers();
}

public static class AccountPickersExtensions
{
    private sealed class Registration;

    /// <summary>Registers the AccountPickers plugin once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddAccountPickers(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks();
        services.AddSingleton<Registration>();
        services.AddAppBlocksTranslations(typeof(AccountPickersComposer).Assembly);
        services.AddKeyedScoped<IAccountPickerProvider, UmbracoAccountPicker>(AppBlocksAliases.AppUmbracoAccountPicker);
        return builder;
    }
}
