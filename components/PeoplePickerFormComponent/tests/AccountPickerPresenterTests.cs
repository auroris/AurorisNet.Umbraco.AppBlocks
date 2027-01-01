using System.Text.Json;
using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.PeoplePickerFormComponent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Tests;

public sealed class AccountPickerPresenterTests
{
    private sealed class Picker(string alias, AccountPickerSettings settings) : AccountPickerBlock
    {
        public override string Alias => alias;
        public override AccountPickerSettings ReadSettings(Func<string, string> value) => settings;
    }

    private sealed record PublicPickerSettings : AccountPickerSettings
    {
        public override bool Permits(DataSourceUser? user) => true;
        public override bool AllowsEmpty => false;
    }

    [Fact]
    public void A_picker_outside_a_form_is_empty_and_a_private_picker_asks_an_anonymous_visitor_to_sign_in()
    {
        var view = View("private");
        var presenter = new AccountPickerPresenter([new Picker("private", new())], new ConfigurationBuilder().Build(), new([]));
        var http = new DefaultHttpContext();
        var outside = presenter.Prepare(view with { Form = null }, http);
        Assert.Null(outside.Control);
        Assert.Null(outside.Message);

        var denied = presenter.Prepare(view, http);
        Assert.Null(denied.Control);
        Assert.Equal("Sign in to choose an account.", denied.Message);
    }

    [Fact]
    public void A_custom_public_picker_uses_its_own_settings_and_preserves_the_page_query_as_one_value()
    {
        var view = View("directory");
        var settings = new PublicPickerSettings { IdentityField = "account", Label = "Find in directory", AllowManualEntry = true,
            FieldMappings = new() { ["mail"] = "email" }, CompactUpperFields = ["code"] };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [AppBlocksRoutes.Setting] = "forms-api" }).Build();
        var presenter = new AccountPickerPresenter([new Picker("private", new()), new Picker("directory", settings)], configuration, new([]));
        var http = new DefaultHttpContext();
        http.Request.PathBase = "/site";
        http.Request.QueryString = new("?q=A%26B&tag=a&tag=b&appCulture=en");

        var result = presenter.Prepare(view, http);

        var picker = Assert.IsType<AccountPickerControl>(result.Control);
        Assert.Null(result.Message);
        Assert.Equal("directory", picker.Alias);
        Assert.True(picker.ShowCurrentName);
        Assert.Equal("Find in directory", picker.FindLabel);
        Assert.Equal("Enter manually", picker.ManualLabel);
        var uri = new Uri(new Uri("https://example.invalid"), picker.Endpoint);
        Assert.Equal($"/site/forms-api/account-picker/{view.Page.Key}/{view.Block.ContentKey}", uri.AbsolutePath);
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal("fr-CA", query["appCulture"].Single());
        Assert.Equal(http.Request.QueryString.Value, query["appPageQuery"].Single());
        using var document = JsonDocument.Parse(picker.Options);
        var options = document.RootElement;
        Assert.Equal("account", options.GetProperty("identityField").GetString());
        Assert.True(options.GetProperty("allowManualEntry").GetBoolean());
        Assert.False(options.GetProperty("allowsEmpty").GetBoolean());
        Assert.Equal("email", options.GetProperty("fieldMappings").GetProperty("mail").GetString());
        Assert.Equal("code", options.GetProperty("compactUpperFields")[0].GetString());
        Assert.False(options.TryGetProperty("label", out _));
    }

    [Fact]
    public async Task A_search_the_picker_refuses_says_why_in_the_pages_language()
    {
        var members = TestStubs.Stub<Umbraco.Cms.Core.Services.IMemberService>((_, _) => null);
        var users = TestStubs.Stub<Umbraco.Cms.Core.Services.IUserService>((_, _) => null);
        var picker = new UmbracoAccountPicker(members, users, new([new ShippedTextSource(new([new(typeof(UmbracoAccountPicker).Assembly)]))]));
        async Task<string> Refusal(string culture)
        {
            var previous = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
                return (await Assert.ThrowsAsync<AccountPickerException>(() => picker.SearchAsync(new UmbracoAccountScope(UmbracoAccountType.Members), "a", default))).Message;
            }
            finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
        }
        Assert.Equal("Enter between 2 and 256 characters.", await Refusal("en-CA"));
        Assert.Equal("Entrez de 2 à 256 caractères.", await Refusal("fr-CA"));
    }

    private static AppBlockView View(string alias)
    {
        var key = Guid.NewGuid();
        var page = TestStubs.Stub<IPublishedContent>((method, _) => method.Name == "get_Key" ? key : null);
        var type = TestStubs.Stub<IPublishedContentType>((method, _) => method.Name == "get_Alias" ? alias : null);
        var element = TestStubs.Stub<IPublishedElement>((method, _) => method.Name == "get_ContentType" ? type : null);
        var picker = new BlockGridItem(Guid.NewGuid(), element, null, null);
        var resource = TestStubs.Stub<IFormResource>((_, _) => null);
        var form = new FormDefinition(page, new(Guid.NewGuid(), element, null, null), element, resource, []) { Culture = "fr-CA" };
        return new(page, picker, form, Variables: new("", null, null, null, DateTimeOffset.UnixEpoch, new QueryCollection()));
    }
}
