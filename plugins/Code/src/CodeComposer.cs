using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Code;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class CodeComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddCode();
}

public static class CodeExtensions
{
    private sealed class Registration;

    /// <summary>Registers the Code plugin once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddCode(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks();
        services.AddSingleton<Registration>();
        var assembly = typeof(CodeComposer).Assembly;
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddOptions<CodeOptions>().Bind(builder.Config.GetSection(CodeOptions.Section)).ValidateOnStart();
        services.AddSingleton<CodeCompilation>();
        services.AddHostedService(provider => provider.GetRequiredService<CodeCompilation>());
        services.AddScoped<CompiledTypes>();
        services.AddScoped<ICompiledTypes>(provider => provider.GetRequiredService<CompiledTypes>());
        services.AddScoped<Databases.IAppBlocksHealthContributor, CodeHealthContributor>();
        services.AddScoped<IDataSourcePolicy, CompiledDataSourcePolicies>();
        return builder;
    }
}
