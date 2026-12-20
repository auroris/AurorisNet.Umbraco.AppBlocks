using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

public sealed class BlockConditionsTests
{
    static BlockConditionsTests()
    {
        StaticServiceProvider.Instance ??= new ServiceCollection()
            .AddSingleton<IPublishedValueFallback>(new NoopPublishedValueFallback())
            .BuildServiceProvider();
    }
    private static readonly Guid StaffGroupKey = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid MissingGroupKey = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static ClaimsPrincipal MemberPrincipal(string id = "10")
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "Identity.Application"));

    private static BlockConditions CreateConditions(DataSourceUser? resolvedUser, params (Guid Key, string Name)[] groups)
    {
        var userResolver = TestStubs.Stub<IDataSourceUserResolver>((m, _) => m.Name == nameof(IDataSourceUserResolver.ResolveAsync)
            ? Task.FromResult(resolvedUser) : null);
        var memberGroups = TestStubs.Stub<IMemberGroupService>((m, _) => m.Name == nameof(IMemberGroupService.GetAllAsync)
            ? Task.FromResult<IEnumerable<IMemberGroup>>(groups.Select(g => new MemberGroup { Key = g.Key, Name = g.Name }).ToArray()) : null);
        var http = TestStubs.Stub<IHttpContextAccessor>((m, _) => m.Name == "get_HttpContext" ? new DefaultHttpContext() : null);
        return new BlockConditions(userResolver, memberGroups, [], http);
    }

    private static IPublishedElement Element(string alias, params (string Alias, object? Value)[] properties)
    {
        var map = properties.ToDictionary(p => p.Alias, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var type = TestStubs.Stub<IPublishedContentType>((m, _) => m.Name switch {
            "get_Alias" => alias,
            "get_PropertyTypes" => Array.Empty<IPublishedPropertyType>(),
            _ => null,
        });
        return TestStubs.Stub<IPublishedElement>((m, args) => m.Name switch {
            "get_ContentType" => type,
            "get_Key" => Guid.NewGuid(),
            nameof(IPublishedElement.GetProperty) => map.TryGetValue((string)args![0]!, out var value) ? Property((string)args[0]!, value) : null,
            _ => null,
        });
    }

    private static IPublishedProperty Property(string alias, object? value) => TestStubs.Stub<IPublishedProperty>((m, _) => m.Name switch {
        "get_Alias" => alias,
        nameof(IPublishedProperty.HasValue) => value is not null,
        nameof(IPublishedProperty.GetValue) => value,
        nameof(IPublishedProperty.GetSourceValue) => value,
        _ => null,
    });

    private static IPublishedContent Page(params (string Alias, object? Value)[] properties)
    {
        var map = properties.ToDictionary(p => p.Alias, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var type = TestStubs.Stub<IPublishedContentType>((m, _) => m.Name switch {
            "get_Alias" => "page",
            "get_PropertyTypes" => Array.Empty<IPublishedPropertyType>(),
            _ => null,
        });
        return TestStubs.Stub<IPublishedContent>((m, args) => m.Name switch {
            "get_ContentType" => type,
            "get_Key" => Guid.NewGuid(),
            "get_UpdateDate" => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            "get_Cultures" => new Dictionary<string, PublishedCultureInfo>(),
            nameof(IPublishedContent.GetProperty) => map.TryGetValue((string)args![0]!, out var value) ? Property((string)args[0]!, value) : null,
            _ => null,
        });
    }

    private static BlockListModel ConditionList(string conditionAlias, params (string Alias, object? Value)[][] entries)
        => new(entries.Select(e => new BlockListItem(Guid.NewGuid(), Element(conditionAlias, e), null, null)).ToList());

    private static BlockGridItem GridItem(Guid key, IPublishedElement content, params BlockGridItem[] children)
    {
        var item = new BlockGridItem(key, content, null, null);
        if (children.Length > 0)
            item.Areas = [new BlockGridArea(children.ToList(), "fields", 1, 12)];
        return item;
    }

    private static IFormResource StubResource(params FormField[] fields) => TestStubs.Stub<IFormResource>((m, _) => m.Name switch {
        "get_Alias" => "test.resource",
        "get_ContractVersion" => "1",
        "get_Fields" => (IReadOnlyList<FormField>)fields,
        _ => null,
    });

    private static DataSourceUser MemberUser(params string[] memberGroups)
        => new("10", null, "member", "member@example.invalid", memberGroups, IsBackOfficeUser: false);

    /// <summary>The comparison conditions and field rules share, on the rows a typed happy path does not reach.</summary>
    [Theory]
    // Nothing on either side answers only Is and Is not, as text; an ordering against nothing never holds.
    [InlineData("number", "Is", "", "", true)]
    [InlineData("number", "Is", " ", "", true)]
    [InlineData("number", "Is", "", "5", false)]
    [InlineData("number", "Is not", "", "5", true)]
    [InlineData("number", "Is not", "5", " ", true)]
    [InlineData("number", "Is less than", "", "5", false)]
    [InlineData("number", "Is at most", "", "", false)]
    [InlineData("number", "Is at least", "5", "", false)]
    [InlineData("date", "Is greater than", "2026-05-01", "", false)]
    // Emptiness reads the left side alone.
    [InlineData("text", "Is empty", " \t", "ignored", true)]
    [InlineData("text", "Is empty", "x", "", false)]
    [InlineData("text", "Has a value", "x", "", true)]
    [InlineData("text", "Has a value", "  ", "x", false)]
    // Each kind compares as what it is, not as its text.
    [InlineData("number", "Is", "1.0", "1", true)]
    [InlineData("text", "Is", "1.0", "1", false)]
    [InlineData("number", "Is greater than", "10", "9", true)]
    [InlineData("text", "Is greater than", "10", "9", false)]
    [InlineData("datetime", "Is", "2026-05-01T12:00:00+02:00", "2026-05-01T10:00:00Z", true)]
    [InlineData("datetime", "Is", "2026-05-01T10:00:00", "2026-05-01T10:00:00Z", true)]
    [InlineData("time", "Is", "09:00", "09:00:00", true)]
    [InlineData("time", "Is less than", "09:00", "10:00", true)]
    [InlineData("text", "Is", "Open", "open", false)]
    // A value that cannot be read as its kind is in no order and neither equal nor unequal to anything, so nothing holds
    // for it, Is not included. A comparison nobody offers never holds.
    [InlineData("number", "Is", "five", "5", false)]
    [InlineData("number", "Is not", "five", "5", false)]
    [InlineData("number", "Is not", "5", "five", false)]
    [InlineData("number", "Is greater than", "ten", "9", false)]
    [InlineData("number", "Is less than", "ten", "9", false)]
    [InlineData("datetime", "Is at least", "tomorrow", "2026-05-01T10:00:00Z", false)]
    [InlineData("datetime", "Is not", "tomorrow", "2026-05-01T10:00:00Z", false)]
    [InlineData("time", "Is at most", "noon", "12:00", false)]
    [InlineData("time", "Is not", "noon", "12:00", false)]
    [InlineData("text", "Contains", "abc", "b", false)]
    public void A_comparison_reads_each_kind_as_itself_and_does_not_hold_for_a_value_it_cannot_read(string kind, string comparison, string left, string right, bool holds)
        => Assert.Equal(holds, BlockConditions.Compare(kind, comparison, left, right));

    /// <summary>What a block condition is given. No answer is not the answer no: Read Only locks on it, where a no would leave the block editable.</summary>
    [Theory]
    [InlineData("number", "Is", "five", "5", null)]
    [InlineData("number", "Is not", "five", "5", null)]
    [InlineData("number", "Is not", "5", "five", null)]
    [InlineData("number", "Is greater than", "ten", "9", null)]
    [InlineData("number", "Is at most", "9", "ten", null)]
    [InlineData("datetime", "Is", "tomorrow", "2026-05-01T10:00:00Z", null)]
    [InlineData("datetime", "Is not", "2026-05-01T10:00:00Z", "tomorrow", null)]
    [InlineData("datetime", "Is at least", "tomorrow", "2026-05-01T10:00:00Z", null)]
    [InlineData("time", "Is not", "noon", "12:00", null)]
    [InlineData("time", "Is less than", "09:00", "noon", null)]
    // A blank side is a value that was read, and so is any text: these have an answer.
    [InlineData("number", "Is not", "", "five", true)]
    [InlineData("number", "Is less than", "", "five", false)]
    [InlineData("number", "Is empty", "five", "", false)]
    [InlineData("number", "Has a value", "five", "", true)]
    [InlineData("text", "Is not", "five", "5", true)]
    [InlineData("date", "Is less than", "soon", "2026-05-01", false)]
    [InlineData("number", "Is not", "5", "5.0", false)]
    public void A_comparison_has_no_answer_for_a_number_date_time_or_time_it_cannot_read(string kind, string comparison, string left, string right, bool? answer)
        => Assert.Equal(answer, BlockConditions.Resolve(kind, comparison, left, right));

    [Theory]
    [InlineData("number", "Is not", "n/a", "5")]
    [InlineData("number", "Is", "n/a", "5")]
    [InlineData("number", "Is greater than", "n/a", "5")]
    [InlineData("number", "Is not", "7", "five")]
    [InlineData("datetime", "Is less than", "tomorrow", "2026-05-01T10:00:00Z")]
    [InlineData("time", "Is not", "noon", "12:00")]
    public async Task A_stored_value_the_comparison_cannot_read_locks_under_Read_Only_and_hides_under_Visibility_and_Security(string kind, string comparison, string stored, string literal)
    {
        var page = Page();
        var resource = StubResource(new FormField("amount", "Amount", kind), new FormField("notes", "Notes", "text"));
        BlockGridItem Notes(string property) => GridItem(Guid.NewGuid(), Element("appText", ("field", "notes"),
            (property, ConditionList(BlockConditions.ConditionAlias(property), [("comparison", comparison), ("item", "amount"), ("literal", literal)]))));
        var conditions = CreateConditions(MemberUser());
        var record = new FormRecord("1", null, new Dictionary<string, object?> { ["amount"] = stored, ["notes"] = "hi" }, new(Update: true));
        async Task<bool> Matches(string property)
        {
            var notes = Notes(property);
            var form = new FormDefinition(page, GridItem(Guid.NewGuid(), Element("appForm"), notes), Element("appFormInterface"), resource, [notes]);
            return await conditions.MatchesAsync(notes, property, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(record));
        }

        Assert.True(await Matches(BlockConditions.ReadOnly));
        Assert.False(await Matches(BlockConditions.Visibility));
        Assert.False(await Matches(BlockConditions.Security));

        // The whole form sees the same: the field is locked for this record, not left open.
        var locked = Notes(BlockConditions.ReadOnly);
        var whole = new FormDefinition(page, GridItem(Guid.NewGuid(), Element("appForm"), locked), Element("appFormInterface"), resource, [locked]);
        var scoped = await conditions.ForFormAsync(whole, MemberPrincipal(), () => Task.FromResult<FormRecord?>(record), rendering: false, default);
        Assert.True(scoped.IsReadOnly(locked));
        Assert.True(scoped.IsFieldReadOnly("notes"));
    }

    [Fact]
    public async Task A_value_the_comparison_can_read_still_answers_each_condition_list()
    {
        var page = Page();
        var resource = StubResource(new FormField("amount", "Amount", "number"), new FormField("notes", "Notes", "text"));
        var conditions = CreateConditions(MemberUser());
        async Task<bool> Matches(string property, string comparison, object? stored)
        {
            var notes = GridItem(Guid.NewGuid(), Element("appText", ("field", "notes"),
                (property, ConditionList(BlockConditions.ConditionAlias(property), [("comparison", comparison), ("item", "amount"), ("literal", "5")]))));
            var form = new FormDefinition(page, GridItem(Guid.NewGuid(), Element("appForm"), notes), Element("appFormInterface"), resource, [notes]);
            var record = new FormRecord("1", null, new Dictionary<string, object?> { ["amount"] = stored, ["notes"] = "hi" }, new(Update: true));
            return await conditions.MatchesAsync(notes, property, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(record));
        }

        // Read: "Is not 5" holds for 7 and not for 5.0, in every list.
        Assert.True(await Matches(BlockConditions.ReadOnly, "Is not", "7"));
        Assert.False(await Matches(BlockConditions.ReadOnly, "Is not", "5.0"));
        Assert.True(await Matches(BlockConditions.Visibility, "Is not", "7"));
        Assert.False(await Matches(BlockConditions.Security, "Is not", "5.0"));
        // Blank: a value that was read. It is not 5, and it is in no order with 5, so an ordering leaves the block editable.
        Assert.True(await Matches(BlockConditions.ReadOnly, "Is not", ""));
        Assert.False(await Matches(BlockConditions.ReadOnly, "Is greater than", null));
        Assert.False(await Matches(BlockConditions.Visibility, "Is greater than", ""));
    }

    [Fact]
    public async Task Read_only_uses_OR_semantics_and_fails_closed_when_any_condition_is_indeterminate()
    {
        var page = Page();
        var resource = StubResource(new FormField("status", "Status", "text"), new FormField("notes", "Notes", "text"));
        var notesBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "notes"),
            (BlockConditions.ReadOnly, ConditionList("appReadOnlyCondition",
                [("comparison", "Is"), ("item", "status"), ("literal", "Closed")],
                [("comparison", "User is outside member groups"), ("memberGroups", StaffGroupKey.ToString())]))));
        var formBlock = GridItem(Guid.NewGuid(), Element("appForm"), notesBlock);
        var form = new FormDefinition(page, formBlock, Element("appFormInterface"), resource, [notesBlock]);

        var openRecord = new FormRecord("1", null, new Dictionary<string, object?> { ["status"] = "Open", ["notes"] = "hi" }, new(Update: true));
        var closedRecord = new FormRecord("1", null, new Dictionary<string, object?> { ["status"] = "Closed", ["notes"] = "hi" }, new(Update: true));

        // Open + Staff: neither condition matches -> editable.
        var staffConditions = CreateConditions(MemberUser("Staff"), (StaffGroupKey, "Staff"));
        Assert.False(await staffConditions.MatchesAsync(notesBlock, BlockConditions.ReadOnly, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(openRecord)));
        // Closed + Staff: status condition matches -> locked.
        Assert.True(await staffConditions.MatchesAsync(notesBlock, BlockConditions.ReadOnly, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(closedRecord)));
        // Open + non-Staff: group condition matches -> locked.
        var regularConditions = CreateConditions(MemberUser("Members"), (StaffGroupKey, "Staff"));
        Assert.True(await regularConditions.MatchesAsync(notesBlock, BlockConditions.ReadOnly, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(openRecord)));

        // Open + broken/deleted group condition alongside a false condition -> MUST still fail closed (locked).
        var brokenBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "notes"),
            (BlockConditions.ReadOnly, ConditionList("appReadOnlyCondition",
                [("comparison", "Is"), ("item", "status"), ("literal", "Closed")],
                [("comparison", "User is outside member groups"), ("memberGroups", MissingGroupKey.ToString())]))));
        Assert.True(await staffConditions.MatchesAsync(brokenBlock, BlockConditions.ReadOnly, page, MemberPrincipal(), form: form, load: () => Task.FromResult<FormRecord?>(openRecord)));
    }

    [Fact]
    public async Task Security_denial_implies_read_only_and_strips_dependent_field_rules_without_leaking_excluded_fields()
    {
        var page = Page();
        var resource = StubResource(
            new FormField("publicField", "Public", "text"),
            new FormField("secretFlag", "Secret", "text"));
        var publicBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "publicField")));
        var secretBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "secretFlag"),
            (BlockConditions.Security, ConditionList("appSecurityCondition", [("comparison", "Never rendered")]))));
        var formBlock = GridItem(Guid.NewGuid(), Element("appForm"), publicBlock, secretBlock);
        var dependentRule = new FieldRule("publicField", "Require", "All", "", [new FieldCondition("secretFlag", "text", "Is", "VIP", "")]);
        var independentRule = new FieldRule("publicField", "Validate", "All", "Cannot be bad", [new FieldCondition("publicField", "text", "Is not", "bad", "")]);
        var form = new FormDefinition(page, formBlock, Element("appFormInterface"), resource, [publicBlock, secretBlock])
        {
            Rules = [dependentRule, independentRule, dependentRule with { Action = "Make read only" }],
        };

        var conditions = CreateConditions(MemberUser());
        var record = new FormRecord("1", null, new Dictionary<string, object?> { ["publicField"] = "ok", ["secretFlag"] = "VIP" }, new(Update: true));
        var scoped = await conditions.ForFormAsync(form, MemberPrincipal(), () => Task.FromResult<FormRecord?>(record), rendering: false, default);

        // Security implies Read Only on both block and field.
        Assert.False(scoped.Includes(secretBlock));
        Assert.True(scoped.IsReadOnly(secretBlock));
        Assert.True(scoped.IsFieldReadOnly("secretFlag"));
        Assert.False(scoped.CanWrite(secretBlock));
        Assert.True(scoped.CanWrite(publicBlock));

        // Server-side access rules may consult the stored secret without exposing it in the client rules.
        Assert.Equal([independentRule, dependentRule with { Action = "Make read only" }], scoped.Rules);
        var changed = JsonSerializer.SerializeToElement(new { publicField = "changed" });
        Assert.Contains("publicField", FieldRule.Validate(scoped.Rules, JsonSerializer.SerializeToElement(record.Values), changed, record, new HashSet<string>()));
        Assert.Single(scoped.ClientRules, independentRule);

        // Projection omits secretFlag from Values AND does not leak it in ReadOnlyFields (stays null when no visible field is locked).
        var projected = scoped.Project(record);
        Assert.False(projected.Values.ContainsKey("secretFlag"));
        Assert.Null(projected.ReadOnlyFields);

        // Submission attempting to write the excluded field is rejected.
        var errors = scoped.Validate(JsonSerializer.SerializeToElement(new { secretFlag = "Hacked" }), creating: false);
        Assert.Contains("secretFlag", errors);
    }

    [Fact]
    public void Partial_updates_only_send_submitted_parent_and_processor_changed_values()
    {
        var resource = StubResource(new FormField("name", "Name", "text"));
        var name = GridItem(Guid.NewGuid(), Element("appText", ("field", "name")));
        var form = new FormDefinition(Page(), GridItem(Guid.NewGuid(), Element("appForm"), name), Element("appFormInterface"), resource, [name]);
        var submitted = JsonSerializer.SerializeToElement(new { name = (string?)null });
        var before = JsonSerializer.SerializeToElement(new { name = (string?)null, masked = "****", parent = "1", owner = "old" });
        var processed = JsonSerializer.SerializeToElement(new { name = (string?)null, masked = "****", parent = "1", owner = "new" });
        var update = FormSubmissionService.PartialUpdateValues(form, submitted, before, processed, "parent");
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new { name = (string?)null, parent = "1", owner = "new" }), update));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_SQL_form_preserves_omitted_values_and_rolls_back_failed_details_even_when_wrapped(bool wrapped)
    {
        using var db = new SqliteConnection($"Data Source={Guid.NewGuid()};Mode=Memory;Cache=Shared;Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE ORDERS (ID INTEGER PRIMARY KEY, CUSTOMER TEXT, NOTES TEXT);
            INSERT INTO ORDERS VALUES (1, 'First', 'Old');
            CREATE TABLE LINES (ID INTEGER PRIMARY KEY, ORDER_ID INTEGER NOT NULL, PRODUCT TEXT);
            """;
        command.ExecuteNonQuery();
        using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddTestConnections(c => c.AddConnection("OrdersDb", _ => new SqliteConnection(db.ConnectionString)))
            .AddSingleton<DataSourceRuntime>()
            .AddFormValidation("ORDERS", (values, submission) => {
                Assert.Equal(values.GetProperty("customer").GetString() == "Third", submission.HasDetailChanges);
                // Another writer changes notes between the form's read and its update.
                command.CommandText = "UPDATE ORDERS SET NOTES = 'New'";
                command.ExecuteNonQuery();
                return null;
            }).BuildServiceProvider();
        var users = TestStubs.Stub<IDataSourceUserResolver>((_, _) => Task.FromResult(MemberUser()));
        SqlDataSource Source(string table) => new(new DataSourceDefinition {
            Key = Guid.NewGuid(), Alias = table, Name = table, Source = table, Connection = "OrdersDb",
            KeyColumns = ["ID"], AllowUpdate = true, Access = DataSourceAccess.NotPublic,
        }, services.GetRequiredService<DataSourceRuntime>(), users, []);
        var orders = Source("ORDERS");
        IFormResource resource = wrapped ? TestStubs.Stub<ITransactionalFormResource>((method, args) => method.Invoke(orders, args)) : orders;
        var customer = GridItem(Guid.NewGuid(), Element("appText", ("field", "customer")));
        var rows = GridItem(Guid.NewGuid(), Element("appRows"));
        var block = GridItem(Guid.NewGuid(), Element("appForm"), customer, rows);
        var form = new FormDefinition(Page(), block, Element("appFormInterface"), resource, [customer]);
        var context = new FormExecutionContext(MemberPrincipal(), form.Page.Key, block.ContentKey, "1", Guid.NewGuid().ToString());
        var missingRow = new DataSourceChange(RowOperation.Update, "99", null, JsonSerializer.SerializeToElement(new { product = "Bolt" }));
        var detail = new MissingRowDetail(new(rows.ContentKey, Source("LINES"), "orderId", [missingRow], 10,
            context with { FormKey = rows.ContentKey, SubmissionKey = Guid.NewGuid().ToString() }));
        var handler = TestStubs.Stub<IFormDetailHandler>((m, _) => m.Name switch {
            "get_Alias" => "appRows",
            nameof(IFormDetailHandler.PrepareAsync) => Task.FromResult<(FormDetail?, DataSourceRowsResult?)>((detail, null)),
            _ => null,
        });
        var service = new FormSubmissionService([], new(null!, null!), [handler], NullLoggerFactory.Instance, CreateConditions(MemberUser()),
            services.GetServices<IFormSubmissionProcessor>());
        var update = new FormSubmission("1", null, JsonSerializer.SerializeToElement(new { customer = "Second" }), context.SubmissionKey);
        Assert.Equal(200, (await service.SubmitAsync(form, "1", update, FormOperation.Update, context, () => null, default)).Status);
        command.CommandText = "SELECT NOTES FROM ORDERS";
        Assert.Equal("New", command.ExecuteScalar());

        var withDetails = update with { Values = JsonSerializer.SerializeToElement(new { customer = "Third" }), Details = [new(rows.ContentKey, null, null, [])] };
        Assert.Equal(404, (await service.SubmitAsync(form, "1", withDetails, FormOperation.Update, context, () => null, default)).Status);
        command.CommandText = "SELECT CUSTOMER FROM ORDERS";
        Assert.Equal("Second", command.ExecuteScalar());
    }

    private sealed class MissingRowDetail(DataSourceDetailBatch batch) : FormDetail(batch)
    {
        public override void Audit(string? owner, int status) => Assert.Equal(404, status);
        public override Task<object> AnswerAsync(FormDefinition form, string? owner, DataSourceRowsResult rows, Func<string?> antiforgeryToken, CancellationToken ct)
            => throw new InvalidOperationException("A missing detail row cannot be committed.");
    }

    [Fact]
    public void An_update_preserves_an_existing_blank_required_field_and_rejects_a_new_blank()
    {
        var resource = StubResource(new FormField("name", "Name", "text", Required: true));
        var name = GridItem(Guid.NewGuid(), Element("appText", ("field", "name")));
        var form = new FormDefinition(Page(), GridItem(Guid.NewGuid(), Element("appForm"), name), Element("appFormInterface"), resource, [name]);
        var blank = JsonSerializer.SerializeToElement(new { name = "" });

        Assert.Empty(form.Validate(blank, false, new Dictionary<string, object?> { ["name"] = "" }));
        Assert.Contains("name", form.Validate(blank, false, new Dictionary<string, object?> { ["name"] = "Pat" }));
        Assert.Contains("name", form.Validate(blank, true));
    }

    [Fact]
    public async Task Reevaluating_ForFormAsync_after_state_transition_recomputes_from_full_published_fields()
    {
        var page = Page();
        var resource = StubResource(
            new FormField("status", "Status", "text"),
            new FormField("approvalNote", "Approval note", "text"));
        var statusBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "status")));
        var approvalBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "approvalNote"),
            (BlockConditions.Security, ConditionList("appSecurityCondition",
                [("comparison", "Is"), ("item", "status"), ("literal", "Approved")]))));
        var formBlock = GridItem(Guid.NewGuid(), Element("appForm"), statusBlock, approvalBlock);
        var form = new FormDefinition(page, formBlock, Element("appFormInterface"), resource, [statusBlock, approvalBlock]);

        var conditions = CreateConditions(MemberUser());
        var draft = new FormRecord("1", null, new Dictionary<string, object?> { ["status"] = "Draft", ["approvalNote"] = "Secret" }, new(Update: true));
        var approved = new FormRecord("1", null, new Dictionary<string, object?> { ["status"] = "Approved", ["approvalNote"] = "Visible now" }, new(Update: true));

        var beforeSave = await conditions.ForFormAsync(form, MemberPrincipal(), () => Task.FromResult<FormRecord?>(draft), rendering: false, default);
        Assert.False(beforeSave.Includes(approvalBlock));
        Assert.Single(beforeSave.Fields);

        // Passing the already-scoped FormDefinition into post-save ForFormAsync must still see approvalNote now that status is Approved.
        var afterSave = await conditions.ForFormAsync(beforeSave, MemberPrincipal(), () => Task.FromResult<FormRecord?>(approved), rendering: false, default);
        Assert.True(afterSave.Includes(approvalBlock));
        Assert.Equal(2, afterSave.Fields.Count);
        Assert.Equal("Visible now", afterSave.Project(approved).Values["approvalNote"]);
    }

    [Fact]
    public async Task Static_view_only_form_locks_nested_blocks_and_new_records_with_omitted_keys_compare_as_empty()
    {
        var page = Page();
        var resource = StubResource(new FormField("status", "Status", "text"));
        var tabularBlock = GridItem(Guid.NewGuid(), Element(BlockDefinitionKeys.TabularAlias));
        var statusBlock = GridItem(Guid.NewGuid(), Element("appText", ("field", "status"),
            (BlockConditions.Security, ConditionList("appSecurityCondition", [("comparison", "Is empty"), ("item", "status")]))));
        var formBlock = GridItem(Guid.NewGuid(), Element("appForm"), statusBlock, tabularBlock);
        var viewOnlyForm = new FormDefinition(page, formBlock, Element("appFormInterface", ("viewOnly", true)), resource, [statusBlock]);

        var conditions = CreateConditions(MemberUser());
        var newRecordWithOmittedKey = new FormRecord(null, null, new Dictionary<string, object?>(), new(Create: true));
        var scoped = await conditions.ForFormAsync(viewOnlyForm, MemberPrincipal(), () => Task.FromResult<FormRecord?>(newRecordWithOmittedKey), rendering: false, default);

        // Omitted key on a new record is treated as empty for Security (not null/denied).
        Assert.True(scoped.Includes(statusBlock));
        // Static viewOnly propagates ReadOnly to nested blocks (e.g. Tabular/Attachments).
        Assert.True(scoped.ViewOnly);
        Assert.True(scoped.IsReadOnly(tabularBlock));
        Assert.True(scoped.IsReadOnly(statusBlock));
    }
}
