using AurorisNet.AppBlocks.BasicFormComponents;
using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.ContentFormComponents;
using AurorisNet.AppBlocks.LayoutFormComponents;
using AurorisNet.AppBlocks.Tabular;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.DependencyInjection;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The production block registrations for a validator or form built without an Umbraco site.</summary>
public static class ShippedBlocks
{
    private static readonly ServiceDescriptor[] Registrations = ReadRegistrations();
    public static IReadOnlyList<IAppBlockPlugin> All { get; } = StandaloneBlocks();

    public static IServiceCollection AddShippedBlocks(this IServiceCollection services)
    {
        foreach (var registration in Registrations) services.Add(registration);
        return services;
    }

    private static ServiceDescriptor[] ReadRegistrations()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        var builder = TestStubs.Stub<IUmbracoBuilder>((method, _) => method.Name switch {
            "get_Services" => services,
            "get_Config" => configuration,
            _ => throw new NotSupportedException(method.Name),
        });
        builder.AddContentFormComponents().AddLayoutFormComponents().AddBasicFormComponents().AddBasicListFormComponents().AddTabular();
        return services.Where(service => service.ServiceType == typeof(IAppBlockPlugin)).ToArray();
    }

    private static IReadOnlyList<IAppBlockPlugin> StandaloneBlocks()
    {
        using var provider = new ServiceCollection().AddShippedBlocks().BuildServiceProvider();
        return provider.GetServices<IAppBlockPlugin>().ToArray();
    }
}
