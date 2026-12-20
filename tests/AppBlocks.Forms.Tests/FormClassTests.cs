using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class FormClassTests
{
    [Fact]
    public async Task A_form_binds_a_registered_class_or_a_published_data_source_and_the_class_keeps_a_shared_alias()
    {
        var orders = new Resource("orders");
        var registry = new FormResourceRegistry([orders], [new ContentSources(new Resource("orders.records"), new Resource("orders"))]);
        var validator = new AppBlocksValidator(registry, plugins: ShippedBlocks.All);
        await validator.LoadAsync();
        Assert.Empty(validator.Validate(Form("orders")));
        Assert.Empty(validator.Validate(Form("orders.records")));
        Assert.Contains("Select a registered C# form class or a published data source.", validator.Validate(Form("content-node")));
        Assert.Same(orders, await registry.FindAsync("orders"));
    }

    [Fact]
    public void A_form_that_does_not_edit_a_required_field_publishes_with_a_warning_that_it_cannot_create()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([new Resource("tasks", new FormField("title", "Title", "text", Required: true),
            new FormField("owner", "Owner", "text", Required: true), new FormField("status", "Status", "text"), new FormField("code", "Code", "text", Required: true, HasServerDefault: true))], []), plugins: ShippedBlocks.All);
        var page = BlockPages.Empty();
        BlockPages.Layout(page).Add(BlockPages.FormBlock(page, "tasks", [BlockPages.Add(page, "appText", ("field", "status")), BlockPages.Add(page, "appText", ("field", "owner"), ("readOnly", "1"))], []));
        var warnings = new List<string>();
        Assert.Empty(validator.Validate(page.ToJsonString(), warnings));
        Assert.Equal("This form cannot create records: the required fields 'title', 'owner' are not editable in it.", Assert.Single(warnings));
        // A read-only form never creates, so it has nothing to warn about.
        BlockPages.SetValue(BlockPages.Value(BlockPages.Blocks(page, "appForm").Single(), "formInterface")!["contentData"]![0]!, "viewOnly", "1");
        warnings.Clear();
        Assert.Empty(validator.Validate(page.ToJsonString(), warnings));
        Assert.Empty(warnings);
    }

    [Fact]
    public void Duplicate_bindings_link_to_every_copy_in_its_own_region()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([new Resource("tasks", new FormField("title", "Title", "text"))], []), plugins: ShippedBlocks.All);
        var grid = new AppBlockValues();
        var first = grid.Field("appText", "title", new { label = "Original title" });
        var second = grid.Field("appText", "title");
        var third = grid.Field("appText", "title");
        var current = grid.Add("appFormRegion", new { heading = "Current role" }).Place("content", first);
        var proposed = grid.Add("appFormRegion", new { heading = "Proposed role" }).Place("content", second, third);
        grid.Place(grid.Form("tasks", [current, proposed]));
        var problem = Assert.Single(validator.EditorProblems(grid.ToJson()));
        Assert.Equal(Assert.Single(validator.Validate(grid.ToJson())), problem.Message);
        Assert.Equal(new[] { first.Key, second.Key, third.Key }, problem.Locations.Select(l => l.Key));
        Assert.Contains("Current role", problem.Locations[0].Label);
        Assert.Contains("Original title", problem.Locations[0].Label);
        Assert.Contains("Proposed role", problem.Locations[1].Label);
        Assert.NotEqual(problem.Locations[1].Label, problem.Locations[2].Label);
    }

    [Fact]
    public void Form_validation_explains_when_a_saved_interface_still_uses_Block_List()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([new Resource("orders")], []), plugins: ShippedBlocks.All);
        var legacy = Form("orders").Replace("Umbraco.SingleBlock", "Umbraco.BlockList", StringComparison.Ordinal);
        Assert.Contains("Recreate the Form Interface using the Single Block editor.", validator.Validate(legacy));
    }

    [Fact]
    public void A_plugin_builds_a_form_page_from_aliases_that_publishing_accepts_and_that_installs_the_same_each_time()
    {
        static string Build()
        {
            var values = new AppBlockValues();
            var form = values.Form(SampleOrdersResource.ResourceAlias, [
                values.Field("appText", "customer", new { label = "Customer" }, id: "orders.customer", columnSpan: 6),
                values.Field("appSelect", "region", id: "orders.region", columnSpan: 6), values.Field("appSelect", "status", id: "orders.status"),
                values.Field("appNumber", "amount", id: "orders.amount"), values.Field("appDate", "orderDate", id: "orders.date"),
            ], returnPage: Guid.Parse("3f1d2c4b-0000-4000-8000-000000000001"), actions: new { saveLabel = "Save order" }, values: new { heading = "Order" }, id: "orders.form");
            values.Place(values.Add(BlockDefinitionKeys.RichTextAlias, id: "orders.intro"), form);
            return values.ToJson();
        }
        var json = Build();
        Assert.Equal(json, Build());
        var warnings = new List<string>();
        Assert.Empty(new AppBlocksValidator(new FormResourceRegistry([new SampleOrdersResource()], []), plugins: ShippedBlocks.All).Validate(json, warnings));
        Assert.Empty(warnings);

        // The areas are the ones the schema's grid gives a form, in its order, as the backoffice saves them.
        var page = BlockPages.Empty();
        var expected = BlockPages.Wrap(page, "appForm")["areas"]!.AsArray().Select(area => area!["key"]!.GetValue<string>());
        var layout = System.Text.Json.Nodes.JsonNode.Parse(json)!["layout"]!["Umbraco.BlockGrid"]!.AsArray();
        Assert.Equal(expected, layout[1]!["areas"]!.AsArray().Select(area => area!["key"]!.GetValue<string>()));
        Assert.Equal(6, layout[1]!["areas"]![0]!["items"]![0]!["columnSpan"]!.GetValue<int>());
        Assert.Throws<ArgumentException>(() => new AppBlockValues().Add("appForm").Place("nowhere"));
        Assert.Throws<ArgumentException>(() => new AppBlockValues().Field(BlockDefinitionKeys.RichTextAlias, "customer"));
    }

    [Fact]
    public void Generated_layout_items_reference_their_own_default_settings_before_the_editor_opens()
    {
        static string Build()
        {
            var grid = new AppBlockValues();
            var field = grid.Field("appText", "customer", id: "customer");
            var columns = grid.Add("appFormColumns", id: "columns").Place("left", field);
            grid.Place(grid.Add(BlockDefinitionKeys.FormRegionAlias, id: "first").Place("content", columns),
                grid.Add(BlockDefinitionKeys.FormRegionAlias, id: "second"));
            return grid.ToJson();
        }

        var json = Build();
        Assert.Equal(json, Build());
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        var items = value.GetProperty("layout").GetProperty("Umbraco.BlockGrid");
        var columns = items[0].GetProperty("areas")[0].GetProperty("items")[0];
        var settings = value.GetProperty("settingsData").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetGuid());
        Assert.Equal(3, settings.Count);
        foreach (var (item, type) in new[] { (items[0], "appRegionSettings"), (columns, "appColumnsSettings"), (items[1], "appRegionSettings") })
        {
            Assert.True(settings.Remove(item.GetProperty("settingsKey").GetGuid(), out var row));
            Assert.Equal(BlockDefinitionKeys.Key(type), row.GetProperty("contentTypeKey").GetGuid());
            Assert.Empty(row.GetProperty("values").EnumerateArray());
        }
        Assert.Equal(JsonValueKind.Null, columns.GetProperty("areas")[0].GetProperty("items")[0].GetProperty("settingsKey").ValueKind);
    }

    [Fact]
    public void A_date_time_field_default_may_be_NOW_UTC()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([new Resource("events", new FormField("startsAt", "Starts at", "datetime"), new FormField("stamp", "Stamp", "text"))], []), plugins: ShippedBlocks.All);
        string Page(string field, string block, string value)
        {
            var page = BlockPages.Empty();
            BlockPages.Layout(page).Add(BlockPages.FormBlock(page, "events", [BlockPages.Add(page, block, ("field", field), ("defaultValue", value))], []));
            return page.ToJsonString();
        }
        // The engine resolves it for a date-time field as the UTC moment, so publishing no longer refuses it.
        Assert.Empty(validator.Validate(Page("startsAt", "appDateTime", " :now_utc ")));
        Assert.Empty(validator.Validate(Page("startsAt", "appDisplay", ":NOW_UTC")));
        Assert.Empty(validator.Validate(Page("startsAt", "appDateTime", ":NOW")));
        Assert.Empty(validator.Validate(Page("stamp", "appText", ":NOW_UTC")));
    }

    [Fact]
    public void A_field_default_cannot_use_a_report_value()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([new Resource("events", new FormField("stamp", "Stamp", "text"))], []), plugins: ShippedBlocks.All);
        var page = BlockPages.Empty();
        BlockPages.Layout(page).Add(BlockPages.FormBlock(page, "events", [BlockPages.Add(page, "appText", ("field", "stamp"), ("defaultValue", " :REPORT.asOf "))], []));
        Assert.Equal("The default of 'stamp' cannot use :REPORT.asOf: report parameters bind only in a row source.", Assert.Single(validator.Validate(page.ToJsonString())));
    }

    private static string Form(string resource)
    {
        var key = Guid.NewGuid(); var configuration = Guid.NewGuid();
        var formInterface = JsonSerializer.Serialize(new {
            contentData = new[] { new { key = configuration, contentTypeKey = BlockDefinitionKeys.Key("appFormInterface"), values = new[] { new { alias = "resource", value = resource } } } },
            layout = new Dictionary<string, object> { ["Umbraco.SingleBlock"] = new[] { new { contentKey = configuration } } },
        });
        return JsonSerializer.Serialize(new {
            contentData = new[] { new { key, contentTypeKey = BlockDefinitionKeys.Key("appForm"), values = new[] { new { alias = "formInterface", value = formInterface } } } },
            layout = new Dictionary<string, object> { ["Umbraco.BlockGrid"] = new[] { new { contentKey = key } } },
        });
    }

    [Fact]
    public async Task A_typed_class_reports_a_blank_required_value_once_and_judges_the_record_whole_only_when_each_value_passes()
    {
        var tickets = new Tickets();
        var context = new FormExecutionContext(new ClaimsPrincipal(), Guid.NewGuid(), Guid.NewGuid(), "1");
        async Task<IReadOnlyDictionary<string, string[]>> Refused(string json)
        {
            var result = await tickets.CreateAsync(JsonDocument.Parse(json).RootElement, context, default);
            Assert.Equal(422, result.Status);
            Assert.Null(tickets.Created);
            return result.Errors!;
        }
        var none = Assert.Single(await Refused("null"));
        Assert.Equal("", none.Key);
        Assert.Equal(["Enter a form record."], none.Value);

        // A blank required value fails once, as required and not again for its length, under its JSON name; the rule over the whole record waits.
        var blank = await Refused("""{ "code": "", "note": "far too long" }""");
        Assert.Equal(["code", "note"], blank.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Enter a code."], blank["code"]);
        Assert.Equal(["Keep the note to five characters."], blank["note"]);

        // With each value in order the record is judged whole: a problem that names no member belongs to the form, one that names a member to its JSON name.
        var whole = Assert.Single(await Refused("""{ "code": "AB", "note": "CD" }"""));
        Assert.Equal("", whole.Key);
        Assert.Equal(["The note must repeat the code."], whole.Value);
        var retired = Assert.Single(await Refused("""{ "code": "XX", "note": "XX" }"""));
        Assert.Equal("code", retired.Key);
        Assert.Equal(["Code XX is retired."], retired.Value);

        var created = await tickets.CreateAsync(JsonDocument.Parse("""{ "code": "AB", "note": "AB" }""").RootElement, context, default);
        Assert.Equal(200, created.Status);
        Assert.Equal(new TicketInput { TicketCode = "AB", Note = "AB" }, tickets.Created);
    }

    private sealed record TicketInput : IValidatableObject
    {
        [Required(ErrorMessage = "Enter a code."), StringLength(4, MinimumLength = 2, ErrorMessage = "Use two to four characters.")]
        [JsonPropertyName("code")]
        public string? TicketCode { get; init; }

        [StringLength(5, ErrorMessage = "Keep the note to five characters.")]
        public string? Note { get; init; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (Note is not null && Note != TicketCode) yield return new ValidationResult("The note must repeat the code.");
            if (TicketCode == "XX") yield return new ValidationResult("Code XX is retired.", [nameof(TicketCode)]);
        }
    }

    private sealed class Tickets : FormResource<TicketInput, TicketInput>
    {
        public TicketInput? Created { get; private set; }
        public override string Alias => "tickets";
        public override IReadOnlyList<FormField> Fields => [];
        public override Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public override Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public override Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        protected override Task<FormResult> CreateAsync(TicketInput input, FormExecutionContext context, CancellationToken ct)
        {
            Created = input;
            return Task.FromResult(FormResult.Ok(new FormRecord("1", null, new Dictionary<string, object?>(), new())));
        }
        protected override Task<FormResult> UpdateAsync(string key, TicketInput input, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
    }

    /// <summary>Resources defined outside code, as published data sources arrive.</summary>
    private sealed class ContentSources(params IFormResource[] resources) : IFormResourceProvider
    {
        public IEnumerable<IFormResource> Resources => resources;
    }
    private sealed class Resource(string alias, params FormField[] fields) : IFormResource
    {
        public string Alias => alias;
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields => fields;
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
    }
}
