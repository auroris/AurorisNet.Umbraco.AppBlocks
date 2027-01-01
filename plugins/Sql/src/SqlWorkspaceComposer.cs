using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.SqlWorkspace;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class SqlWorkspaceComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddSqlWorkspace();
}

public static class SqlWorkspaceExtensions
{
    private sealed class Registration;

    /// <summary>Registers the SQL plugin once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddSqlWorkspace(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks();
        services.AddSingleton<Registration>();
        services.AddControllersWithViews().AddApplicationPart(typeof(SqlWorkspaceComposer).Assembly);
        services.AddSingleton<SqlRuns>();
        services.AddScoped<SqlRunner>();
        services.AddScoped<SqlCatalog>();
        return builder;
    }
}
