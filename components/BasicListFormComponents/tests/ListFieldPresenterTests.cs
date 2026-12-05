using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ListFieldPresenterTests
{
    private static readonly FormChoice[] ResourceChoices = [
        new("", "Blank"), new("A", "First"), new("A", "Duplicate"), new("a", "Lowercase"), new("two\nlines", "Multiline")];

    [Theory]
    [InlineData(AppBlocksAliases.AppSelect, false, "Blank,First,Duplicate,Lowercase,Multiline")]
    [InlineData(AppBlocksAliases.AppSearchSelect, false, "First,Lowercase,Multiline")]
    [InlineData(AppBlocksAliases.AppSearchSelect, true, "First,Lowercase")]
    [InlineData(AppBlocksAliases.AppShuttle, true, "First,Lowercase")]
    public async Task Each_control_prepares_its_own_choices_in_resource_order(string alias, bool multiple, string labels)
    {
        var field = Field(alias, multiple, new TestSettings(("listOfValues", " ")));
        var presenter = new ListFieldPresenter((_, _, _) => throw new InvalidOperationException("Unexpected list lookup"), new([]));

        var model = await presenter.PrepareAsync(field, new DefaultHttpContext());

        Assert.Null(model.Problem);
        Assert.Equal(labels.Split(','), model.Choices.Select(choice => choice.Label));
    }

    [Fact]
    public async Task Published_list_receives_the_forms_context_and_bounded_page_parameters()
    {
        var field = Field(AppBlocksAliases.AppSearchSelect, false, new TestSettings(("listOfValues", "regions"), (AppBlockField.FreeTextAlias, "1")));
        using var cancellation = new CancellationTokenSource();
        var http = new DefaultHttpContext { RequestAborted = cancellation.Token };
        http.Request.QueryString = new("?region=West&duplicate=1&duplicate=2&appCulture=fr-CA");
        var calls = new List<(string Selection, FormExecutionContext Context, CancellationToken Token)>();
        var presenter = new ListFieldPresenter((selection, context, token) => {
            calls.Add((selection, context, token));
            return Task.FromResult<IReadOnlyList<FormChoice>>([new("W", "West")]);
        }, new([]));

        var model = await presenter.PrepareAsync(field, http);

        Assert.Null(model.Problem);
        var call = Assert.Single(calls);
        Assert.Equal("regions", call.Selection);
        Assert.Same(http.User, call.Context.Member);
        Assert.Equal(field.View.Page.Key, call.Context.PageKey);
        Assert.Equal(field.Form.Block.ContentKey, call.Context.FormKey);
        Assert.Equal(field.Form.Revision, call.Context.DefinitionVersion);
        Assert.Equal(new KeyValuePair<string, string>("region", "West"), Assert.Single(call.Context.Parameters!));
        Assert.Equal(http.RequestAborted, call.Token);
        Assert.Equal(new FormChoice("W", "West"), Assert.Single(model.Choices));
        Assert.True(model.FreeText);
        Assert.Equal("Search or enter a value", model.Placeholder);
    }

    [Fact]
    public async Task An_unavailable_list_replaces_resource_choices_with_a_problem_and_cancellation_propagates()
    {
        var field = Field(AppBlocksAliases.AppSelect, false, new TestSettings(("listOfValues", "regions")));
        var presenter = new ListFieldPresenter((_, _, _) => throw new InvalidOperationException(), new([]));
        var model = await presenter.PrepareAsync(field, new DefaultHttpContext());
        Assert.Empty(model.Choices);
        Assert.Equal("The choices for this field are not available. Try reloading the page.", model.Problem);

        var cancelled = new ListFieldPresenter((_, _, _) => throw new OperationCanceledException(), new([]));
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.PrepareAsync(field, new DefaultHttpContext()));
    }

    [Fact]
    public async Task A_list_whose_choices_fail_to_load_logs_a_warning_naming_the_list_field_and_page()
    {
        var field = Field(AppBlocksAliases.AppSelect, false, new TestSettings(("listOfValues", "regions")));
        var log = new CapturedLog();
        using var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder => builder.AddProvider(log));
        var presenter = new ListFieldPresenter((_, _, _) => throw new InvalidOperationException("The list's database is down."), new([]),
            factory.CreateLogger<ListFieldPresenter>());

        var model = await presenter.PrepareAsync(field, new DefaultHttpContext());

        Assert.NotNull(model.Problem);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, entry.Level);
        Assert.Equal(typeof(ListFieldPresenter).FullName, entry.Category);
        Assert.Contains("regions", entry.Message, StringComparison.Ordinal);
        Assert.Contains("region", entry.Message, StringComparison.Ordinal);
        Assert.Contains(field.View.Page.Key.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Contains("The list's database is down.", entry.Message, StringComparison.Ordinal);

        // A list that loads, or a cancelled request, logs nothing.
        log.Entries.Clear();
        var working = new ListFieldPresenter((_, _, _) => Task.FromResult<IReadOnlyList<FormChoice>>([new("W", "West")]), new([]), factory.CreateLogger<ListFieldPresenter>());
        Assert.Null((await working.PrepareAsync(field, new DefaultHttpContext())).Problem);
        var cancelled = new ListFieldPresenter((_, _, _) => throw new OperationCanceledException(), new([]), factory.CreateLogger<ListFieldPresenter>());
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.PrepareAsync(field, new DefaultHttpContext()));
        Assert.Empty(log.Entries);
    }

    private static AppFieldControl Field(string alias, bool multiple, AppBlockSettings settings)
    {
        var key = Guid.NewGuid();
        var page = TestStubs.Stub<IPublishedContent>((method, _) => method.Name switch {
            "get_Key" => key, "get_UpdateDate" => DateTime.UnixEpoch, _ => null });
        var element = TestStubs.Stub<IPublishedElement>((_, _) => null);
        var item = new BlockGridItem(Guid.NewGuid(), element, null, null);
        var resource = TestStubs.Stub<IFormResource>((method, _) => method.Name == "get_ContractVersion" ? "2" : null);
        var form = new FormDefinition(page, new(Guid.NewGuid(), element, null, null), element, resource, [item]) { Culture = "fr-CA" };
        var block = ListFieldBlock.All.Single(block => block.Alias == alias);
        var prepared = (ListFieldPresentation)block.PrepareControl("region", element, null, default);
        return new() {
            View = new(page, item, form), FieldBlock = block, Id = "region", Binding = "region", Kind = "text", Label = "Region",
            Multiple = multiple, Field = new("region", "Region", "text", Choices: ResourceChoices),
            Presentation = new ListFieldPresentation(prepared.LabelFor!, prepared.Control, settings),
        };
    }
}
