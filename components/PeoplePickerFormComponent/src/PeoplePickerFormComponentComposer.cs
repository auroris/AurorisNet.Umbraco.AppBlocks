using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Setup;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Web.Common.ApplicationBuilder;

namespace AurorisNet.AppBlocks.PeoplePickerFormComponent;

[ComposeAfter(typeof(AccountPickersComposer))]
public sealed class PeoplePickerFormComponentComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddPeoplePickerFormComponent();
}

public static class PeoplePickerFormComponentExtensions
{
    private sealed class Registration;

    /// <summary>Registers the people picker form component, and the AccountPickers plugin it presents, once for this Umbraco site.</summary>
    public static IUmbracoBuilder AddPeoplePickerFormComponent(this IUmbracoBuilder builder)
    {
        builder.AddAccountPickers();
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(Registration))) return builder;
        builder.AddAppBlocks(blocks =>
        {
            blocks.AllowInBlockGrid(BlockDefinitionKeys.FormsContainerGridKey, UmbracoAccountPickerBlock.AliasName, "Form fields", restrictToGroupAreas: true, columnSpanOptions: [12]);
        });
        services.AddSingleton<Registration>();
        var assembly = typeof(PeoplePickerFormComponentComposer).Assembly;
        services.AddSingleton(new PackageDefinitions(assembly));
        services.AddControllersWithViews().AddApplicationPart(assembly);
        services.AddAppBlocksTranslations(assembly);
        services.AddScoped<IAppBlockPlugin, UmbracoAccountPickerBlock>();
        services.AddScoped<AccountPickerPresenter>();
        services.AddScoped<AccountPickerLookup>();
        services.AddScoped<IFormSubmissionProcessor>(AccountPickerForm.FromServices);
        services.Configure<UmbracoPipelineOptions>(options => options.AddFilter(new UmbracoPipelineFilter("AppBlocks.AccountPickers")
        {
            PostMapEndpoints = endpoints =>
            {
                var visitor = endpoints.MapGroup("").AddEndpointFilter(VisitorText.ForRequest);
                visitor.MapGet(AppBlocksRoutes.Under(endpoints.ServiceProvider.GetService<IConfiguration>(), "account-picker/{pageKey:guid}/{blockKey:guid}"),
                    (HttpContext http, Guid pageKey, Guid blockKey, AccountPickerLookup lookup, CancellationToken ct) => lookup.GetAsync(http, pageKey, blockKey, ct));
            },
        }));
        return builder;
    }
}
