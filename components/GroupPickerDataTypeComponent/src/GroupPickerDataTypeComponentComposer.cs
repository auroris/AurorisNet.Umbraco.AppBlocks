using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.GroupPickerDataTypeComponent;

public sealed class GroupPickerDataTypeComponentComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddGroupPickerDataTypeComponent();
}

public static class GroupPickerDataTypeComponentExtensions
{
    private sealed class Registration;

    /// <summary>Registers the backoffice user group picker once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddGroupPickerDataTypeComponent(this IUmbracoBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        services.AddSingleton<Registration>();
        // The editor asks the core's user-groups route, which the condition editor shares, so the route stays in the core.
        services.AddSingleton(new PackageDefinitions(typeof(GroupPickerDataTypeComponentComposer).Assembly));
        return builder;
    }
}
