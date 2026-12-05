using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DataSourcePolicyRegistrationTests
{
    [Fact]
    public void A_scoped_policy_is_made_by_the_container_and_disposed_with_its_scope()
    {
        var services = new ServiceCollection();
        services.AddDataSourcePolicy<DisposablePolicy>(new DataSourcePolicyScope("orders."));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        DisposablePolicy made;
        using (var scope = provider.CreateScope())
        {
            var policy = Assert.Single(scope.ServiceProvider.GetServices<IDataSourcePolicy>());
            Assert.IsAssignableFrom<IScopedDataSourcePolicy>(policy);
            made = scope.ServiceProvider.GetRequiredService<DisposablePolicy>();
            Assert.False(made.Disposed);
        }
        Assert.True(made.Disposed);
    }

    [Fact]
    public void A_registration_of_the_sites_own_keeps_its_lifetime()
    {
        var services = new ServiceCollection();
        var shared = new DisposablePolicy();
        services.AddSingleton(shared);
        services.AddDataSourcePolicy<DisposablePolicy>(new DataSourcePolicyScope("orders."));
        using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
            Assert.Same(shared, scope.ServiceProvider.GetRequiredService<DisposablePolicy>());
        Assert.False(shared.Disposed);
    }

    public sealed class DisposablePolicy : IDataSourcePolicy, IDisposable
    {
        public bool Disposed { get; private set; }
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct) => ValueTask.FromResult(true);
        public void Dispose() => Disposed = true;
    }
}
