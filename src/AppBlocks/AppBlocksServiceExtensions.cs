using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AurorisNet.AppBlocks;

/// <summary>Registers a site extension and exposes the same scoped instance through its AppBlocks interface.</summary>
public static class AppBlocksServiceExtensions
{
    public static IServiceCollection AddFormResource<T>(this IServiceCollection services) where T : class, Forms.IFormResource
        => AddScopedExtension<Forms.IFormResource, T>(services);

    public static IServiceCollection AddFormResourceProvider<T>(this IServiceCollection services) where T : class, Forms.IFormResourceProvider
        => AddScopedExtension<Forms.IFormResourceProvider, T>(services);

    public static IServiceCollection AddDataSourceHandler<T>(this IServiceCollection services) where T : class, DataSources.IDataSourceHandler
        => AddScopedExtension<DataSources.IDataSourceHandler, T>(services);

    public static IServiceCollection AddDataSourcePolicy<T>(this IServiceCollection services) where T : class, DataSources.IDataSourcePolicy
        => AddScopedExtension<DataSources.IDataSourcePolicy, T>(services);

    public static IServiceCollection AddBindVariableProvider<T>(this IServiceCollection services) where T : class, DataSources.IBindVariableProvider
        => AddScopedExtension<DataSources.IBindVariableProvider, T>(services);

    private static IServiceCollection AddScopedExtension<TService, T>(IServiceCollection services) where TService : class where T : class, TService
    {
        services.TryAddScoped<T>();
        Func<IServiceProvider, TService> resolve = static provider => provider.GetRequiredService<T>();
        if (!services.Any(d => d.ServiceType == typeof(TService) && !d.IsKeyedService && Equals(d.ImplementationFactory, resolve)))
            services.AddScoped(resolve);
        return services;
    }
}
