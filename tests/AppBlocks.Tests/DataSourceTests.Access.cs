using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed partial class DataSourceTests
{
    [Fact]
    public async Task A_table_installed_during_startup_is_available_on_the_next_form_lookup()
    {
        using var host = new Microsoft.Extensions.Hosting.HostBuilder().Build();
        var data = new DataSourceRuntime(services.GetRequiredService<AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DataSourceRuntime>.Instance,
            lifetime: host.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>());
        var source = new DataSourceDefinition {
            Key = Guid.NewGuid(), Alias = "startup", Name = "Startup", Connection = "TasksDb", Source = "STARTUP_TASKS", Access = DataSourceAccess.NotPublic,
        };
        Assert.Null(data.Plan(source).Plan);
        Execute("CREATE TABLE STARTUP_TASKS (id INTEGER PRIMARY KEY, title TEXT)");
        await host.StartAsync();
        Assert.NotNull(data.Plan(source).Plan);
        await host.StopAsync();
    }

    [Fact]
    public async Task Authoring_test_reads_the_current_draft_with_parameterized_samples_and_never_writes()
    {
        var definition = Definition(Tasks(("rowRestriction", "OWNER_SID = :USER_SID")));
        var preview = new DataSourcePreview(runtime);
        var result = await preview.TestAsync(definition, Owner,
            new Dictionary<string, JsonElement> { ["USER_SID"] = JsonSerializer.SerializeToElement(Other.Sid) }, default);
        Assert.Empty(result.Errors);
        Assert.Contains(result.Columns, column => column.Column == "TITLE" && column.Field == "title" && column.Kind == "text");
        Assert.Equal("Sweep the runway", result.Row!["TITLE"]);
        var injection = await preview.TestAsync(definition, Owner,
            new Dictionary<string, JsonElement> { [":USER_SID"] = JsonSerializer.SerializeToElement("' OR 1=1 --") }, default);
        Assert.Empty(injection.Errors);
        Assert.Null(injection.Row);
        Assert.Equal(3L, Scalar("SELECT COUNT(*) FROM TASKS"));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM TASK_LOG"));
    }

    private sealed class TagProvider : IBindVariableProvider
    {
        public IReadOnlyCollection<string> Names => ["tag", "region"];
        public ValueTask<IReadOnlyDictionary<string, object?>?> ResolveAsync(FormExecutionContext context, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyDictionary<string, object?>?>(new Dictionary<string, object?> { ["tag"] = "Crew" });
    }

    [Fact]
    public async Task Authoring_test_shows_the_declared_application_names_and_warns_about_others()
    {
        var preview = new DataSourcePreview(runtime, new BindVariableProviders([new TagProvider()]));
        var result = await preview.TestAsync(Definition(Tasks(("rowRestriction", "TAG = :APP.tag OR TAG = :APP.tagg"))), Owner,
            new Dictionary<string, JsonElement> { ["APP.tag"] = JsonSerializer.SerializeToElement("Crew") }, default);
        Assert.Empty(result.Errors);
        Assert.Equal("Sweep the runway", result.Row!["TITLE"]);
        Assert.Equal(["region", "tag"], result.ApplicationNames);
        Assert.Contains(":APP.tagg is not declared", Assert.Single(result.Warnings!));
        var plain = await new DataSourcePreview(runtime).TestAsync(Definition(Tasks()), Owner, new Dictionary<string, JsonElement>(), default);
        Assert.Null(plain.ApplicationNames);
        Assert.Empty(plain.Warnings!);
    }

    [Fact]
    public async Task Authoring_test_reports_invalid_bind_values_and_draft_schema_errors()
    {
        var preview = new DataSourcePreview(runtime);
        var invalidSample = await preview.TestAsync(Definition(Tasks()), Owner,
            new Dictionary<string, JsonElement> { ["USER_GROUPS"] = JsonSerializer.SerializeToElement("Planners") }, default);
        Assert.Contains(invalidSample.Errors, error => error.Contains("array of group names"));
        var invalidColumn = await preview.TestAsync(Definition(Tasks(("mapping", "{\"title\":\"GONE\"}"))), Owner,
            new Dictionary<string, JsonElement>(), default);
        Assert.Contains(invalidColumn.Errors, error => error.Contains("GONE"));
        Assert.Null(invalidColumn.Row);

        var failedSql = await preview.TestAsync(Definition(Tasks(("rowRestriction", "MISSING_COLUMN = :USER_SID"))), Owner,
            new Dictionary<string, JsonElement> { ["USER_SID"] = JsonSerializer.SerializeToElement("private-sample") }, default);
        Assert.Contains(failedSql.Errors, error => error.Contains("SQLite", StringComparison.OrdinalIgnoreCase) && error.Contains("MISSING_COLUMN"));
        Assert.Contains(failedSql.Errors, error => error.Contains("ds0") && error.Contains("USER_SID"));
        Assert.DoesNotContain(failedSql.Errors, error => error.Contains("private-sample"));
    }

    /// <summary>The tasks data source as an editor would write it on the node; settings replace single properties.</summary>
    private static Dictionary<string, object?> Tasks(params (string Alias, object? Value)[] settings)
    {
        var values = new Dictionary<string, object?> {
            ["access"] = "Public",
            ["alias"] = "tasks", ["connection"] = "TasksDb", ["source"] = "TASKS", ["keyColumns"] = "TASK_ID",
            ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1", ["concurrencyMode"] = DataSourceConcurrency.Checksum,
            ["mapping"] = """{ "dueDate": { "kind": "date" }, "done": { "kind": "checkbox" }, "createdAt": { "kind": "datetime" }, "updatedAt": { "kind": "datetime" } }""",
            ["auditColumns"] = "createdBy = CREATED_BY\ncreatedAt = CREATED_AT\nupdatedBy = UPDATED_BY\nupdatedAt = UPDATED_AT",
            ["insertDefaults"] = "OWNER_SID = :USER_SID\nPRIORITY = 2\nDUE_DATE = :NOW\nTAG = :PARAM.tag",
        };
        foreach (var (alias, value) in settings) values[alias] = value;
        return values;
    }

    private static DataSourceDefinition Definition(Dictionary<string, object?> values)
    {
        var errors = new List<string>();
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        return definition;
    }

    private SqlDataSource Source(Dictionary<string, object?> values, params IDataSourcePolicy[] policies)
        => new(Definition(values), runtime, new TestUsers(), policies);

    private SqlDataSource Working(Dictionary<string, object?> values, params IDataSourcePolicy[] policies)
    {
        var source = Source(values, policies);
        Assert.True(source.Problem is null, source.Problem);
        return source;
    }

    private static FormExecutionContext Context(DataSourceUser user, Dictionary<string, string>? parameters = null) => new(
        new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, user.Key)], IdentityConstants.ApplicationScheme)),
        Guid.NewGuid(), Guid.NewGuid(), "1", Guid.NewGuid().ToString(), parameters);

    private static FormExecutionContext AnonymousContext => Context(Owner) with { Member = new ClaimsPrincipal(new ClaimsIdentity()) };

    [Fact]
    public async Task Public_sources_allow_anonymous_reads_but_default_to_refusing_row_or_attachment_writes()
    {
        var seen = new List<DataSourceRequest>();
        var source = Working(Tasks(("access", "Public"), ("rowRestriction", "PRIORITY = 2")), new Policy(request => { seen.Add(request); return true; }));
        var context = AnonymousContext;
        var initial = await source.InitializeAsync(context, default);
        Assert.Equal(200, initial.Status);
        Assert.False(initial.Record!.Capabilities.Create);
        var loaded = await source.LoadAsync("1", context, default);
        Assert.Equal(200, loaded.Status);
        Assert.Equal("Paint the hangar", loaded.Record!.Values["title"]);
        Assert.False(loaded.Record.Capabilities.Update);
        Assert.False(loaded.Record.Capabilities.Delete);
        Assert.Equal(404, (await source.LoadAsync("2", context, default)).Status);
        var rows = await source.ListRowsAsync(new("projectId", "1"), context, 100, default);
        Assert.Equal(200, rows.Status);
        Assert.Single(rows.Rows!);
        Assert.False(rows.NewRow!.Capabilities.Create);
        Assert.All(seen, request => Assert.True(request.User.IsAnonymous));
        Assert.Contains(seen, request => request.Action == DataSourceAction.Query);
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "Anonymous" }), context, default)).Status);
        Assert.Equal(403, (await source.UpdateAsync("1", Json(new { title = "Anonymous" }), loaded.Record.Checksum!, context, default)).Status);
        Assert.Equal(403, (await source.DeleteAsync("1", loaded.Record.Checksum!, context, default)).Status);
        Assert.Equal(403, (await source.SaveRowsAsync(new("projectId", "1"), [new(RowOperation.Delete, "1", loaded.Record.Checksum, Json(new { }))], context, 100, default)).Status);
        Assert.False(await source.MayWriteAsync(context.Member, default));
        Assert.False(await ((AurorisNet.AppBlocks.Attachments.IAttachmentOwner)source).MayWriteAttachmentsAsync(loaded.Record, context, default));
        Assert.Equal(3, Count());
    }

    [Fact]
    public async Task Anonymous_write_opt_in_reaches_CRUD_batches_and_policies_and_changes_the_contract()
    {
        var definition = Definition(Tasks(("insertDefaults", "OWNER_SID = visitor")));
        var optedIn = definition with { AllowAnonymousWrites = true };
        Assert.NotEqual(definition.ComputeFingerprint(), optedIn.ComputeFingerprint());
        Assert.True(Definition(Tasks(("allowAnonymousWrites", true), ("insertDefaults", "OWNER_SID = visitor"))).AllowAnonymousWrites);
        var seen = new List<DataSourceRequest>();
        var source = new SqlDataSource(optedIn, runtime, new TestUsers(), [new Policy(request => { seen.Add(request); return true; })]);
        var context = AnonymousContext;
        Assert.True((await source.InitializeAsync(context, default)).Record!.Capabilities.Create);
        Assert.True(await source.MayWriteAsync(context.Member, default));
        var created = await source.CreateAsync(Json(new { title = "Contact message" }), context, default);
        Assert.Equal(200, created.Status);
        Assert.Equal(4, Count());
        // Retrying the same submission still creates only one row.
        Assert.Equal(200, (await source.CreateAsync(Json(new { title = "Contact message" }), context, default)).Status);
        Assert.Equal(4, Count());
        var record = created.Record!;
        Assert.True(record.Capabilities.Update && record.Capabilities.Delete);
        Assert.True(await ((AurorisNet.AppBlocks.Attachments.IAttachmentOwner)source).MayWriteAttachmentsAsync(record, context, default));
        var updated = await source.UpdateAsync(record.Key!, Json(new { title = "Edited" }), record.Checksum!, context, default);
        Assert.Equal(200, updated.Status);
        Assert.Equal(409, (await source.UpdateAsync(record.Key!, Json(new { title = "Stale" }), record.Checksum!, context, default)).Status);
        Assert.Equal(204, (await source.DeleteAsync(record.Key!, updated.Record!.Checksum!, context, default)).Status);
        var batch = await source.SaveRowsAsync(new("projectId", "1"), [new(RowOperation.Create, null, null, Json(new { title = "New line" }))],
            context with { SubmissionKey = Guid.NewGuid().ToString() }, 100, default);
        Assert.Equal(200, batch.Status);
        Assert.All(seen, request => Assert.True(request.User.IsAnonymous));
        Assert.Contains(seen, request => request.Action == DataSourceAction.Create && request.Transaction is not null);
        var denied = new SqlDataSource(optedIn, runtime, new TestUsers(), [new Policy(request => request.Action != DataSourceAction.Create)]);
        Assert.Equal(403, (await denied.CreateAsync(Json(new { title = "Refused" }), AnonymousContext, default)).Status);
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM TASKS WHERE TITLE = 'Refused'"));
    }

    [Theory]
    [InlineData("rowRestriction", "OWNER_SID = :USER_SID OR :USER_SID IS NULL")]
    [InlineData("customStatements", "-- insert\nINSERT INTO TASKS (TITLE, OWNER_SID) VALUES (:FIELD.title, :USER_KEY) RETURNING TASK_ID")]
    [InlineData("allowInsert", "0")]
    public async Task Anonymous_write_opt_in_preserves_other_access_and_identity_requirements(string setting, string value)
    {
        var source = Working(Tasks(("allowAnonymousWrites", true), ("insertDefaults", "OWNER_SID = visitor"), (setting, value)));
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "Refused" }), AnonymousContext, default)).Status);
        Assert.Equal(3, Count());
    }

    /// <summary>A combination the engine would refuse at run time is refused when the source is published, where the editor can act on it.</summary>
    [Theory]
    [InlineData("access", "Not public", "needs Public access")]
    [InlineData("writeGroups", "Planners", "cannot be combined with write groups")]
    [InlineData("insertDefaults", "OWNER_SID = :USER_SID", "insert default for OWNER_SID, which uses :USER_SID")]
    public void Anonymous_write_opt_in_is_refused_at_publish_when_the_source_needs_an_account(string setting, string value, string problem)
    {
        var values = Tasks(("allowAnonymousWrites", true), ("insertDefaults", "OWNER_SID = visitor"), (setting, value));
        var errors = new List<string>();
        Assert.Null(DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors));
        Assert.Contains(errors, error => error.Contains(problem));
        // Without the opt-in the same source publishes.
        values.Remove("allowAnonymousWrites");
        Assert.NotNull(Definition(values));
    }

    [Fact]
    public async Task Anonymous_write_opt_in_does_not_turn_a_failed_account_into_a_visitor()
    {
        var source = Working(Tasks(("allowAnonymousWrites", true), ("insertDefaults", "OWNER_SID = visitor")));
        var failed = Context(Owner with { Key = "disabled" });
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "Refused" }), failed, default)).Status);
        Assert.Equal(3, Count());
    }

    [Theory]
    [InlineData("Not public")]
    [InlineData("Specific groups")]
    public async Task Nonpublic_sources_refuse_anonymous_reads(string? access)
    {
        var source = Working(Tasks(("access", access), ("readGroups", access == "Specific groups" ? "Planners" : "")));
        Assert.False(source.AllowsAnonymousRead);
        Assert.Equal(403, (await source.InitializeAsync(AnonymousContext, default)).Status);
        Assert.Equal(403, (await source.LoadAsync("1", AnonymousContext, default)).Status);
        Assert.Equal(403, (await source.ListRowsAsync(new("projectId", "1"), AnonymousContext, 100, default)).Status);
    }

    [Fact]
    public async Task Public_reads_still_check_policies_identity_binds_and_unresolved_accounts()
    {
        var denied = Working(Tasks(("access", "Public")), new Policy(request => !request.User.IsAnonymous));
        Assert.Equal(403, (await denied.InitializeAsync(AnonymousContext, default)).Status);
        Assert.Equal(403, (await denied.LoadAsync("1", AnonymousContext, default)).Status);
        Assert.Equal(403, (await denied.ListRowsAsync(new("projectId", "1"), AnonymousContext, 100, default)).Status);
        foreach (var settings in new[] {
            Tasks(("access", "Public"), ("rowRestriction", "OWNER_SID = :USER_SID OR :USER_SID IS NULL")),
            Tasks(("access", "Public"), ("source", "SELECT * FROM TASKS WHERE OWNER_SID = :USER_SID OR :USER_SID IS NULL")),
        }) {
            var restricted = Working(settings);
            Assert.False(restricted.AllowsAnonymousRead);
            Assert.Equal(403, (await restricted.InitializeAsync(AnonymousContext, default)).Status);
            Assert.Equal(403, (await restricted.LoadAsync("1", AnonymousContext, default)).Status);
            Assert.Equal(200, (await restricted.LoadAsync("1", Context(Owner), default)).Status);
        }
        var source = Working(Tasks(("access", "Public")));
        var unresolved = Context(Owner with { Key = "missing-account" });
        Assert.Equal(403, (await source.InitializeAsync(unresolved, default)).Status);
        Assert.Equal(403, (await source.LoadAsync("1", unresolved, default)).Status);
    }

    [Fact]
    public async Task Explicit_access_modes_control_groups_and_invalidate_the_contract()
    {
        var grouped = Definition(Tasks(("access", "Specific groups"), ("readGroups", "Planners")));
        Assert.Equal(DataSourceAccess.SpecificGroups, grouped.Access);
        Assert.Equal(DataSourceAccess.Public, Definition(Tasks()).Access);
        Assert.False(DataSourceQueries.CanRead(grouped, Other));
        Assert.True(DataSourceQueries.CanRead(grouped with { WriteGroups = ["Crew"] }, Other));
        var restricted = Working(Tasks(("access", "Specific groups"), ("readGroups", "Planners")));
        Assert.Equal(200, (await restricted.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(403, (await restricted.LoadAsync("1", Context(Other), default)).Status);
        Assert.Equal(403, (await restricted.LoadAsync("1", Context(Editor), default)).Status);
        var authenticated = grouped with { Access = DataSourceAccess.NotPublic };
        Assert.True(DataSourceQueries.CanRead(authenticated, Other));
        Assert.True(DataSourceQueries.CanRead(authenticated, Administrator));
        var publicSource = grouped with { Access = DataSourceAccess.Public };
        Assert.True(DataSourceQueries.CanRead(publicSource, DataSourceUser.Anonymous));
        Assert.NotEqual(grouped.ComputeFingerprint(), publicSource.ComputeFingerprint());
        Assert.NotEqual(new SqlDataSource(grouped, runtime, new TestUsers(), []).ContractVersion,
            new SqlDataSource(publicSource, runtime, new TestUsers(), []).ContractVersion);
        Assert.False(DataSourceQueries.CanRead(grouped with { Access = (DataSourceAccess)99 }, Owner));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "Planners")]
    [InlineData("Specific groups", "")]
    [InlineData("unexpected", "Planners")]
    public void Publishing_rejects_missing_or_unknown_access_and_groups_without_a_read_group(string? access, string groups)
    {
        var values = Tasks(("access", access), ("readGroups", groups));
        var errors = new List<string>();
        Assert.Null(DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors));
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData((DataSourceAccess)99)]
    public async Task Invalid_access_is_a_runtime_configuration_error_even_with_read_groups(DataSourceAccess? access)
    {
        var definition = Definition(Tasks()) with { Access = access, ReadGroups = ["Planners"] };
        Assert.False(DataSourceQueries.CanRead(definition, Owner));
        Assert.False(DataSourceQueries.CanRead(definition, DataSourceUser.Anonymous));
        // Access validation happens before opening or even resolving a database connection.
        Assert.Equal("Select an access value: Public, Not public or Specific groups.",
            Assert.Single(runtime.Validate(definition with { Connection = "NotRegistered" })));
        var source = new SqlDataSource(definition, runtime, new TestUsers(), []);
        Assert.Contains("Select an access value", source.Problem);
        Assert.False(source.AllowsAnonymousRead);
        Assert.Equal(503, (await source.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(503, (await source.InitializeAsync(AnonymousContext, default)).Status);
        await Assert.ThrowsAsync<DataSourceException>(() => new DataSourceQueries(runtime, new TestUsers(), []).QueryAsync(definition, Context(Owner)));
    }

    private sealed class TestUsers : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => Task.FromResult(
            new[] { Owner, Other, Administrator, Editor }.FirstOrDefault(u => u.Key == principal.FindFirstValue(ClaimTypes.NameIdentifier)));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
