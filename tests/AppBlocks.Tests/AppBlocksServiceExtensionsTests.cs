using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AurorisNet.AppBlocks.Tests;

public sealed class AppBlocksServiceExtensionsTests
{
    [Fact]
    public async Task Typed_registrations_forward_one_instance_per_scope_and_validate_the_forms()
    {
        var services = new ServiceCollection().AddFormResource<SampleOrdersResource>().AddFormResource<SampleOrdersResource>();
        services.AddApplicationForms();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var form = first.ServiceProvider.GetRequiredService<SampleOrdersResource>();
        Assert.Same(form, Assert.Single(first.ServiceProvider.GetServices<IFormResource>()));
        Assert.NotSame(form, second.ServiceProvider.GetRequiredService<IFormResource>());
        await provider.GetRequiredService<IHostedService>().StartAsync(default);

        services.AddScoped<IFormResource, SampleOrdersResource>();
        using var duplicates = services.BuildServiceProvider(validateScopes: true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            duplicates.GetRequiredService<IHostedService>().StartAsync(default));
        Assert.Contains(SampleOrdersResource.ResourceAlias, error.Message);
        Assert.Contains(typeof(SampleOrdersResource).FullName!, error.Message);
    }
}
