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
    public void Fields_come_from_the_schema_with_the_mapping_applied()
    {
        var source = Working(Tasks());
        var fields = source.Fields.ToDictionary(f => f.Key);
        Assert.Equal(["taskId", "title", "ownerSid", "priority", "dueDate", "done", "projectId", "tag", "version", "createdBy", "createdAt", "updatedBy", "updatedAt"],
            source.Fields.Select(f => f.Key));
        Assert.True(fields["taskId"] is { ReadOnly: true, HasServerDefault: true, Kind: "number" });
        Assert.True(fields["title"] is { Required: true, ReadOnly: false, MaxLength: 100, Kind: "text", Label: "Title" });
        // A NOT NULL column that an insert default or the database fills is optional on the form.
        Assert.True(fields["ownerSid"] is { Required: false, HasServerDefault: true });
        Assert.True(fields["priority"] is { Kind: "number", Required: false, HasServerDefault: true });
        Assert.True(fields["dueDate"] is { Kind: "date", Required: false, Label: "Due date" });
        Assert.True(fields["done"] is { Kind: "checkbox", HasServerDefault: true });
        Assert.True(fields["tag"] is { Kind: "text", MaxLength: FieldKinds.DefaultTextLength });
        Assert.True(fields["version"] is { ReadOnly: false, Required: false, HasServerDefault: true });
        Assert.True(Working(Tasks(("mapping", """{ "version": { "required": true } }"""))).Fields.Single(f => f.Key == "version").Required);
        Assert.True(fields["createdBy"] is { ReadOnly: true } && fields["updatedAt"] is { ReadOnly: true, Kind: "datetime" });
        Assert.StartsWith("ds-", source.ContractVersion);
        Assert.Equal(source.ContractVersion, new SqlDataSource(source.Definition, runtime, new TestUsers(), []).ContractVersion);
        Assert.NotEqual(source.ContractVersion, new SqlDataSource(source.Definition with { AllowDelete = false }, runtime, new TestUsers(), []).ContractVersion);
        // Renaming the node is no change to the contract, so the forms already open on it stay current.
        Assert.Equal(source.Definition.ComputeFingerprint(), (source.Definition with { Name = "Renamed tasks" }).ComputeFingerprint());
        Assert.Equal(source.ContractVersion, new SqlDataSource(source.Definition with { Name = "Renamed tasks" }, runtime, new TestUsers(), []).ContractVersion);
        Assert.NotEqual(source.Definition.ComputeFingerprint(), (source.Definition with { Alias = "renamed" }).ComputeFingerprint());

        // Neither inserts nor updates: every field is read only, so no page has to make one editable.
        Assert.All(Working(Tasks(("allowInsert", "0"), ("allowUpdate", "0"), ("allowDelete", "0"))).Fields, f => Assert.True(f.ReadOnly));
        Assert.Equal("client", Working(Tasks(("mapping", """{ "client": "TITLE" }"""))).Fields[1].Key);
    }

    [Fact]
    public async Task A_blank_for_a_defaulted_NOT_NULL_column_takes_the_default_on_insert_and_is_refused_on_update()
    {
        var source = Working(Tasks(("insertDefaults", "OWNER_SID = :USER_SID")));
        // PRIORITY and VERSION are NOT NULL with database defaults, OWNER_SID has an insert default: a blank leaves each to its default.
        var created = await source.CreateAsync(Json(new { title = "Blank defaults", priority = (string?)null, version = "", ownerSid = " " }), Context(Owner), default);
        Assert.Equal(200, created.Status);
        Assert.Equal(("3", "1", "S-1-5-21-1"), (created.Record!.Values["priority"], created.Record.Values["version"], created.Record.Values["ownerSid"]));
        // TITLE has no default, so the form must supply it.
        Assert.Equal(["A value is required."], (await source.CreateAsync(Json(new { title = "" }), Context(Owner), default)).Errors!["title"]);
        // An update has no default to fall back on, so a blank for a NOT NULL column is refused by name rather than by the database.
        var updated = await source.UpdateAsync(created.Record.Key!, Json(new { priority = (string?)null }), created.Record.Checksum, Context(Owner), default);
        Assert.Equal(422, updated.Status);
        Assert.Equal(["A value is required."], updated.Errors!["priority"]);
        Assert.Equal(200, (await source.UpdateAsync(created.Record.Key!, Json(new { tag = (string?)null }), created.Record.Checksum, Context(Owner), default)).Status);
    }

    [Fact]
    public async Task Initialize_starts_a_new_record_with_insert_defaults_and_bind_variables()
    {
        Assert.Contains("engine fills", Source(Tasks(("insertDefaults", "CREATED_BY = someone"))).Problem);
        var source = Working(Tasks(("insertDefaults", "OWNER_SID = :USER_SID\nPRIORITY = 2\nDUE_DATE = :NOW\nTAG = :PARAM.tag\nTITLE = 'New task, for :USER_NAME'")));
        var result = await source.InitializeAsync(Context(Owner, new() { ["TAG"] = "From the URL" }), default);
        Assert.Equal(200, result.Status);
        var values = result.Record!.Values;
        Assert.Null(result.Record.Key);
        Assert.Equal("S-1-5-21-1", values["ownerSid"]);
        Assert.Equal("2", values["priority"]);
        Assert.Equal("2026-10-23", values["dueDate"]);
        Assert.Equal("From the URL", values["tag"]);
        Assert.Equal("New task, for :USER_NAME", values["title"]); // A literal is text, never SQL or a variable.
        Assert.Null(values["projectId"]);
        Assert.True(result.Record.Capabilities is { Create: true, Update: false, Delete: false });
        var anonymous = await source.InitializeAsync(AnonymousContext, default);
        Assert.Equal(200, anonymous.Status);
        Assert.Null(anonymous.Record!.Values["ownerSid"]);
        Assert.False(anonymous.Record.Capabilities.Create);
        Assert.False((await Working(Tasks(("allowInsert", "0"))).InitializeAsync(Context(Owner), default)).Record!.Capabilities.Create);
    }

    [Fact]
    public async Task Records_round_trip_with_checksum_audit_columns_and_a_generated_key()
    {
        var source = Working(Tasks());
        var created = await source.CreateAsync(Json(new { title = "Check the lights", done = true, projectId = "2" }), Context(Owner, new() { ["tag"] = "West" }), default);
        Assert.Equal(200, created.Status);
        var key = created.Record!.Key!;
        Assert.Equal("4", key);
        Assert.Equal(32, created.Record.Checksum!.Length);
        Assert.Equal(new object?[] { "Check the lights", "S-1-5-21-1", 2L, "2026-10-23", 1L, 2L, "West", "jsmith", "jsmith", "2026-10-23 14:30:00", 1L },
            new[] { "TITLE", "OWNER_SID", "PRIORITY", "DUE_DATE", "DONE", "PROJECT_ID", "TAG", "CREATED_BY", "UPDATED_BY", "CREATED_AT", "VERSION" }
                .Select(c => Scalar($"SELECT {c} FROM TASKS WHERE TASK_ID = 4")));
        Assert.Equal(true, created.Record.Values["done"]);
        // Zone-less date-times are the server's local time, sent to the browser with the server's offset.
        Assert.StartsWith("2026-10-23T14:30:00", (string?)created.Record.Values["createdAt"]);

        var loaded = await source.LoadAsync(key, Context(Owner), default);
        Assert.Equal(created.Record.Values, loaded.Record!.Values);
        Assert.True(loaded.Record.Capabilities is { Update: true, Delete: true });

        var update = Json(new { title = "Check the lights again", dueDate = "2026-12-24", done = false });
        var updated = await source.UpdateAsync(key, update, loaded.Record.Checksum!, Context(Administrator), default);
        Assert.Equal(200, updated.Status);
        Assert.NotEqual(loaded.Record.Checksum, updated.Record!.Checksum);
        Assert.Equal("Check the lights again", updated.Record.Values["title"]);
        Assert.Equal(new object?[] { "2026-12-24", 0L, "admin", "jsmith", 1L },
            new[] { "DUE_DATE", "DONE", "UPDATED_BY", "CREATED_BY", "VERSION" }.Select(c => Scalar($"SELECT {c} FROM TASKS WHERE TASK_ID = 4")));

        // A save that changes nothing writes nothing: the checksum stays the same and no audit column changes.
        var same = await source.UpdateAsync(key, update, updated.Record.Checksum!, Context(Owner), default);
        Assert.Equal(200, same.Status);
        Assert.Equal(updated.Record.Checksum, same.Record!.Checksum);
        Assert.Equal("admin", Scalar("SELECT UPDATED_BY FROM TASKS WHERE TASK_ID = 4"));

        Assert.Equal(204, (await source.DeleteAsync(key, updated.Record.Checksum, Context(Owner), default)).Status);
        Assert.Equal(404, (await source.LoadAsync(key, Context(Owner), default)).Status);
        Assert.Equal(404, (await source.DeleteAsync(key, updated.Record.Checksum, Context(Owner), default)).Status);
        Assert.Equal(404, (await source.UpdateAsync(key, update, updated.Record.Checksum, Context(Owner), default)).Status);
    }

    [Fact]
    public async Task Stale_checksums_and_changed_rows_conflict()
    {
        var source = Working(Tasks());
        var loaded = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        Assert.Equal(200, (await source.UpdateAsync("1", Json(new { title = "First save" }), loaded.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(409, (await source.UpdateAsync("1", Json(new { title = "Second, stale save" }), loaded.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(409, (await source.DeleteAsync("1", loaded.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(409, (await source.UpdateAsync("1", Json(new { title = "Not a checksum" }), "x", Context(Owner), default)).Status);
        Assert.Equal("First save", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));

        // Checksum is an explicit opt-in that needs no version column.
        var checksum = Working(Tasks(("concurrencyMode", DataSourceConcurrency.Checksum)));
        var row = (await checksum.LoadAsync("2", Context(Owner), default)).Record!;
        Assert.Equal(32, row.Checksum!.Length);
        Execute("UPDATE TASKS SET PRIORITY = 9 WHERE TASK_ID = 2");
        Assert.Equal(409, (await checksum.UpdateAsync("2", Json(new { title = "Lost update" }), row.Checksum, Context(Owner), default)).Status);
        Assert.Equal(409, (await checksum.UpdateAsync("2", Json(new { title = "Missing token" }), null, Context(Owner), default)).Status);
        Assert.Equal(409, (await checksum.DeleteAsync("2", null, Context(Owner), default)).Status);
        Assert.Equal(409, (await checksum.DeleteAsync("2", row.Checksum, Context(Owner), default)).Status);
        Assert.Equal(409, (await checksum.SaveRowsAsync(new("projectId", "2"),
            [new(RowOperation.Update, "2", null, Json(new { title = "Missing batch token" }))], Context(Owner), 100, default)).Status);
        var fresh = (await checksum.LoadAsync("2", Context(Owner), default)).Record!;
        Assert.NotEqual(row.Checksum, fresh.Checksum);
        var saved = await checksum.UpdateAsync("2", Json(new { title = "Current update" }), fresh.Checksum!, Context(Owner), default);
        Assert.Equal(200, saved.Status);
        Assert.NotEqual(fresh.Checksum, saved.Record!.Checksum);
        Assert.Equal(204, (await checksum.DeleteAsync("2", saved.Record.Checksum!, Context(Owner), default)).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Last_save_wins_without_concurrency_for_records_and_batches(string? concurrency)
    {
        var settings = Tasks(("concurrencyMode", concurrency));
        if (concurrency is null) settings.Remove("concurrencyMode");
        var source = Working(settings);
        var loaded = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        Assert.Null(loaded.Checksum);
        Assert.Equal(200, (await source.UpdateAsync("1", Json(new { title = "First save" }), null, Context(Owner), default)).Status);
        var last = await source.UpdateAsync("1", Json(new { title = "Last save" }), loaded.Checksum, Context(Owner), default);
        Assert.Equal(200, last.Status);
        Assert.Null(last.Record!.Checksum);
        Assert.Equal("Last save", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
        Assert.Equal(1L, Scalar("SELECT VERSION FROM TASKS WHERE TASK_ID = 1")); // A column's existence does not enable it.

        var batch = await source.SaveRowsAsync(new("projectId", "1"),
            [new(RowOperation.Update, "1", null, Json(new { title = "Batch save" }))], Context(Owner), 100, default);
        Assert.Equal(200, batch.Status);
        Assert.Equal("Batch save", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
        Assert.Equal(200, (await source.SaveRowsAsync(new("projectId", "1"),
            [new(RowOperation.Delete, "1", null, Json(new { }))], Context(Owner), 100, default)).Status);
        Assert.Equal(404, (await source.UpdateAsync("1", Json(new { title = "Deleted" }), null, Context(Owner), default)).Status);
        Assert.Equal(204, (await source.DeleteAsync("2", null, Context(Owner), default)).Status);
    }

    [Fact]
    public void Concurrency_modes_are_typed_and_invalid_choices_are_rejected()
    {
        foreach (var mode in Enum.GetValues<DataSourceConcurrency>())
            Assert.Equal(mode, Definition(Tasks(("concurrencyMode", mode))).Concurrency);
        Assert.Equal(DataSourceConcurrency.LastSaveWins, Definition(Tasks(("concurrencyMode", ""))).Concurrency);
        Assert.Equal(DataSourceConcurrency.Checksum, Definition(Tasks()).Concurrency);
        foreach (var invalid in new[] { "Typo", "VERSION", "VersionColumn", "2", "999" })
        {
            var settings = Tasks(("concurrencyMode", invalid));
            var errors = new List<string>();
            Assert.Null(DataSourceDefinition.Read(Guid.NewGuid(), "Tasks", alias => settings.GetValueOrDefault(alias), _ => [], errors));
            Assert.Contains(errors, e => e.Contains("concurrency mode"));
        }
    }

    [Fact]
    public async Task Row_restriction_hides_rows_and_refuses_writes_that_would_leave_it()
    {
        var source = Working(Tasks(("rowRestriction", "OWNER_SID = :USER_SID")));
        Assert.Equal(200, (await source.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(404, (await source.LoadAsync("2", Context(Owner), default)).Status);
        var others = (await source.LoadAsync("2", Context(Other), default)).Record!;
        Assert.Equal(404, (await source.UpdateAsync("2", Json(new { title = "Not mine" }), others.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(404, (await source.DeleteAsync("2", others.Checksum!, Context(Owner), default)).Status);
        Assert.Equal("Sweep the runway", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 2"));

        // A write may not move a row out of the caller's rows: neither an insert for someone else, nor an update.
        var before = Count();
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "For someone else", ownerSid = "S-1-5-21-2" }), Context(Owner), default)).Status);
        Assert.Equal(before, Count());
        var mine = (await source.LoadAsync("3", Context(Owner), default)).Record!;
        Assert.Equal(403, (await source.UpdateAsync("3", Json(new { ownerSid = "S-1-5-21-2" }), mine.Checksum!, Context(Owner), default)).Status);
        Assert.Equal("S-1-5-21-1", Scalar("SELECT OWNER_SID FROM TASKS WHERE TASK_ID = 3"));
        Assert.Equal(200, (await source.CreateAsync(Json(new { title = "Mine" }), Context(Owner), default)).Status);

        // An account without a SID matches no row: NULL is never equal to anything.
        Assert.Equal(404, (await source.LoadAsync("1", Context(Administrator), default)).Status);
    }

    [Fact]
    public async Task Hidden_fields_are_written_and_read_only_fields_never()
    {
        var source = Working(Tasks(("mapping", """{ "dueDate": { "kind": "date" }, "tag": { "readOnly": true }, "version": { "readOnly": true } }""")));
        // projectId stands for a hidden field: the form never shows it, but it is bound and submitted, so it is written.
        var created = await source.CreateAsync(Json(new { title = "Hidden foreign key", projectId = "1" }), Context(Owner), default);
        Assert.Equal(1L, Scalar($"SELECT PROJECT_ID FROM TASKS WHERE TASK_ID = {created.Record!.Key}"));
        var updated = await source.UpdateAsync(created.Record.Key!, Json(new { projectId = "2" }), created.Record.Checksum!, Context(Owner), default);
        Assert.Equal(200, updated.Status);
        Assert.Equal(2L, Scalar($"SELECT PROJECT_ID FROM TASKS WHERE TASK_ID = {created.Record.Key}"));

        // Read-only fields are bound and shown but refused when submitted, whatever makes them read only.
        foreach (var field in new[] { "taskId", "version", "createdBy", "updatedAt", "tag" })
        {
            var refused = await source.UpdateAsync(created.Record.Key!, Json(new Dictionary<string, object> { [field] = "1" }), updated.Record!.Checksum!, Context(Owner), default);
            Assert.Equal(422, refused.Status);
            Assert.True(refused.Errors!.ContainsKey(field));
        }
        Assert.Equal(422, (await source.CreateAsync(Json(new { title = "x", version = "7" }), Context(Owner), default)).Status);
        Assert.Equal(422, (await source.CreateAsync(Json(new { title = "x", unknown = "7" }), Context(Owner), default)).Status);
        Assert.Equal(new object?[] { 1L, "jsmith", null }, new[] { "VERSION", "UPDATED_BY", "TAG" }.Select(c => Scalar($"SELECT {c} FROM TASKS WHERE TASK_ID = {created.Record.Key}")));
    }

    [Fact]
    public async Task A_record_answers_only_to_the_key_it_is_given_out_under()
    {
        var source = Working(Tasks());
        var task = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        Assert.Equal("1", task.Key);
        // Another spelling of the same number would be a second address for the row, and a key longer than any key is none.
        foreach (var key in new[] { "01", " 1", "1 ", "+1", "1e0", "1.0", "1.00", "1|1", new string('1', 1001) })
        {
            Assert.Equal(404, (await source.LoadAsync(key, Context(Owner), default)).Status);
            Assert.Equal(404, (await source.UpdateAsync(key, Json(new { title = "Renamed" }), task.Checksum, Context(Owner), default)).Status);
            Assert.Equal(404, (await source.DeleteAsync(key, task.Checksum, Context(Owner), default)).Status);
        }
        Assert.Equal(3, Count());
        Assert.Equal("Paint the hangar", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
    }

    [Fact]
    public async Task A_field_sent_twice_under_two_spellings_is_refused_rather_than_one_value_chosen()
    {
        var source = Working(Tasks());
        var twice = JsonDocument.Parse("""{ "title": "First", "TITLE": "Second" }""").RootElement;
        var created = await source.CreateAsync(twice, Context(Owner), default);
        Assert.Equal(422, created.Status);
        Assert.Equal(["Duplicate field."], created.Errors!["TITLE"]);
        Assert.Equal(3, Count());
        var task = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        var updated = await source.UpdateAsync("1", twice, task.Checksum, Context(Owner), default);
        Assert.Equal(422, updated.Status);
        Assert.Equal(["Duplicate field."], updated.Errors!["TITLE"]);
        Assert.Equal("Paint the hangar", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
    }

    [Fact]
    public async Task An_update_writes_only_what_changed_and_is_not_blocked_by_stored_values_it_keeps()
    {
        // Legacy data the field rules would refuse: a blank title in a NOT NULL column and a tag longer than its field allows.
        Execute($"UPDATE TASKS SET TITLE = '', TAG = '{new string('x', 5000)}' WHERE TASK_ID = 3");
        var source = Working(Tasks());
        var loaded = (await source.LoadAsync("3", Context(Owner), default)).Record!;
        // The form endpoint sends every writable field back as loaded, with the one the user changed.
        var merged = loaded.Values.Where(v => source.Fields.Any(f => f.Key == v.Key && !f.ReadOnly)).ToDictionary(v => v.Key, v => v.Value);
        merged["priority"] = "1";
        var saved = await source.UpdateAsync("3", Json(merged), loaded.Checksum!, Context(Owner), default);
        Assert.Equal(200, saved.Status);
        Assert.Equal(new object?[] { "", 5000L, 1L, 1L }, new[] { "TITLE", "LENGTH(TAG)", "PRIORITY", "VERSION" }.Select(c => Scalar($"SELECT {c} FROM TASKS WHERE TASK_ID = 3")));
        merged["title"] = "  ";
        Assert.Equal(422, (await source.UpdateAsync("3", Json(merged), saved.Record!.Checksum!, Context(Owner), default)).Status);
    }

    [Fact]
    public async Task A_data_source_whose_database_cannot_be_reached_reports_its_problem()
    {
        var missing = Path.Combine(Path.GetDirectoryName(file)!, "no-such-folder", "missing.db");
        var configuration = new ConfigurationBuilder().Build();
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(configuration);
        collection.AddTestConnections(connections => connections.AddConnection("MissingDb", _ => new SqliteConnection($"Data Source={missing};Mode=ReadOnly")));
        collection.AddSingleton<DataSourceRuntime>();
        using var provider = collection.BuildServiceProvider();
        var source = new SqlDataSource(Definition(Tasks(("connection", "MissingDb"))), provider.GetRequiredService<DataSourceRuntime>(), new TestUsers(), []);
        Assert.Contains("could not be read through connection MissingDb", source.Problem);
        Assert.Empty(source.Fields);
        Assert.Equal(503, (await source.InitializeAsync(Context(Owner), default)).Status);
        Assert.Equal(503, (await source.LoadAsync("1", Context(Owner), default)).Status);
    }

    [Fact]
    public void A_connection_whose_driver_is_missing_says_so_rather_than_that_it_is_not_registered()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("OracleDb",
            _ => throw new AurorisNet.AppBlocks.Connections.DatabaseDrivers.MissingDriverException("No Oracle driver is installed. Add the Oracle.ManagedDataAccess.Core package.")));
        collection.AddSingleton<DataSourceRuntime>();
        using var provider = collection.BuildServiceProvider();
        var runtime = provider.GetRequiredService<DataSourceRuntime>();

        var missingDriver = runtime.Validate(Definition(Tasks(("connection", "OracleDb"))));
        Assert.Contains(missingDriver, e => e.Contains("No Oracle driver is installed"));
        Assert.DoesNotContain(missingDriver, e => e.Contains("not registered"));
        Assert.Contains(runtime.Validate(Definition(Tasks(("connection", "NoSuchDb")))), e => e.Contains("is not registered"));
    }

    [Fact]
    public void A_renamed_column_of_the_written_table_is_read_only_unless_the_mapping_opts_in()
    {
        Execute("CREATE TABLE PEOPLE (ID INTEGER PRIMARY KEY, NAME TEXT NOT NULL, PARENT_ID INTEGER NULL)");
        Dictionary<string, object?> People(string source, string mapping = "") => new() {
            ["alias"] = "people", ["access"] = "Public", ["connection"] = "TasksDb", ["source"] = source, ["keyColumns"] = "ID", ["allowUpdate"] = "1", ["mapping"] = mapping,
        };
        // A self-join reports the parent's NAME as the same table column as the row's own NAME.
        var selfJoin = Working(People("SELECT c.ID, c.PARENT_ID, p.NAME AS PARENT_NAME FROM PEOPLE c LEFT JOIN PEOPLE p ON p.ID = c.PARENT_ID"));
        Assert.True(selfJoin.Fields.Single(f => f.Key == "parentName").ReadOnly);
        Assert.False(selfJoin.Fields.Single(f => f.Key == "parentId").ReadOnly);
        Assert.True(Working(People("SELECT ID, NAME AS FULL_NAME FROM PEOPLE")).Fields.Single(f => f.Key == "fullName").ReadOnly);
        Assert.False(Working(People("SELECT ID, NAME AS FULL_NAME FROM PEOPLE", """{ "fullName": { "readOnly": false } }""")).Fields.Single(f => f.Key == "fullName").ReadOnly);
    }

    [Fact]
    public async Task Values_are_checked_by_the_engine_whatever_the_form_did()
    {
        var source = Working(Tasks(("mapping", """{ "dueDate": { "kind": "date" }, "tag": { "choices": ["A", "B"] }, "priority": { "min": 1, "max": 5 } }""")));
        async Task<string> Refusal(object values)
        {
            var result = await source.CreateAsync(Json(values), Context(Owner), default);
            Assert.Equal(422, result.Status);
            return string.Join(" ", result.Errors!.SelectMany(e => e.Value.Select(v => e.Key + ": " + v)));
        }
        Assert.Contains("title: A value is required", await Refusal(new { priority = "2" }));
        Assert.Contains("title: A value is required", await Refusal(new { title = "   " }));
        Assert.Contains("title: Use at most 100", await Refusal(new { title = new string('x', 101) }));
        Assert.Contains("priority: The number is outside", await Refusal(new { title = "x", priority = "6" }));
        Assert.Contains("priority: Enter a valid value", await Refusal(new { title = "x", priority = "two" }));
        Assert.Contains("tag: Select an available choice", await Refusal(new { title = "x", tag = "C" }));
        Assert.Contains("dueDate: Enter a valid value", await Refusal(new { title = "x", dueDate = "23/10/2026" }));
        Assert.Contains("A submission identifier", (await source.CreateAsync(Json(new { title = "x" }), Context(Owner) with { SubmissionKey = null }, default)).Errors![""][0]);
    }

    [Fact]
    public async Task Policies_can_refuse_any_operation()
    {
        // Only the owner of a task may delete it, and nobody may read task 3.
        var policy = new Policy(request => request.Action switch {
            DataSourceAction.Delete => (string?)request.Current!["ownerSid"] == request.User.Sid,
            DataSourceAction.Load => request.Key != "3",
            _ => true,
        });
        var source = Working(Tasks(), policy);
        Assert.Equal(403, (await source.LoadAsync("3", Context(Owner), default)).Status);
        var task = (await source.LoadAsync("1", Context(Other), default)).Record!;
        Assert.Equal(403, (await source.DeleteAsync("1", task.Checksum!, Context(Other), default)).Status);
        Assert.Equal(1, Count("TASK_ID = 1"));
        Assert.Equal(204, (await source.DeleteAsync("1", task.Checksum!, Context(Owner), default)).Status);
        var update = policy.Requests.Where(r => r.Action == DataSourceAction.Delete).ToArray();
        Assert.Equal("S-1-5-21-2", update[0].User.Sid);
        Assert.Equal("1", update[0].Key);

        var proposals = new Policy(request => request.Action != DataSourceAction.Update || (string?)request.Proposed!["title"] != "Forbidden");
        source = Working(Tasks(), proposals);
        var second = (await source.LoadAsync("2", Context(Owner), default)).Record!;
        Assert.Equal(403, (await source.UpdateAsync("2", Json(new { title = "Forbidden" }), second.Checksum!, Context(Owner), default)).Status);
        Assert.Equal("Sweep the runway", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 2"));
        Assert.Equal("Sweep the runway", (string?)proposals.Requests.Last().Current!["title"]);
        Assert.Equal(403, (await Working(Tasks(), new Policy(_ => false)).InitializeAsync(Context(Owner), default)).Status);
    }

    [Fact]
    public async Task Policies_read_other_rows_through_the_engines_connection_and_transaction()
    {
        var seen = new List<(DataSourceAction Action, ConnectionState? State, bool Transaction)>();
        long owned = 0;
        object? stored = null;
        Exception? blocked = null;
        // At most three tasks per owner: a rule over other rows, read in the snapshot the write will commit.
        var policy = new Policy(request => {
            seen.Add((request.Action, request.Connection?.State, request.Transaction is not null));
            if (request.Action is not (DataSourceAction.Create or DataSourceAction.Update)) return true;
            Assert.Same(request.Connection, request.Transaction!.Connection);
            owned = (long)Read(request, "SELECT COUNT(*) FROM TASKS WHERE OWNER_SID = @owner", ("@owner", request.User.Sid))!;
            if (request.Action == DataSourceAction.Create) return owned < 3;
            stored = Read(request, "SELECT TITLE FROM TASKS WHERE TASK_ID = @key", ("@key", request.Key));
            // The engine's write transaction holds the database, so another connection cannot write meanwhile.
            using var other = new SqliteConnection($"Data Source={file};Pooling=False");
            other.Open();
            using var write = other.CreateCommand();
            write.CommandText = "UPDATE TASKS SET PRIORITY = PRIORITY";
            write.CommandTimeout = 1;
            blocked = Record.Exception(() => write.ExecuteNonQuery());
            return true;
        });
        var source = Working(Tasks(), policy);

        Assert.Equal(200, (await source.InitializeAsync(Context(Owner), default)).Status);
        var task = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        var created = await source.CreateAsync(Json(new { title = "Third of mine" }), Context(Owner), default);
        Assert.Equal(200, created.Status);
        Assert.Equal(2, owned);
        Assert.Equal(403, (await source.CreateAsync(Json(new { title = "Fourth of mine" }), Context(Owner), default)).Status);
        Assert.Equal(3, owned);
        Assert.Equal(3, Count("OWNER_SID = 'S-1-5-21-1'"));
        Assert.Equal(0, Count("TITLE = 'Fourth of mine'"));

        Assert.Equal(200, (await source.UpdateAsync("1", Json(new { title = "Paint it again" }), task.Checksum!, Context(Owner), default)).Status);
        Assert.Equal("Paint the hangar", stored);
        Assert.Equal(5, Assert.IsType<SqliteException>(blocked).SqliteErrorCode); // SQLITE_BUSY
        Assert.Equal("Paint it again", Scalar("SELECT TITLE FROM TASKS WHERE TASK_ID = 1"));
        Assert.Equal(204, (await source.DeleteAsync(created.Record!.Key!, created.Record.Checksum!, Context(Owner), default)).Status);

        Assert.Equal([
            (DataSourceAction.Initialize, null, false), (DataSourceAction.Load, ConnectionState.Open, false),
            (DataSourceAction.Create, ConnectionState.Open, true), (DataSourceAction.Create, ConnectionState.Open, true),
            (DataSourceAction.Update, ConnectionState.Open, true), (DataSourceAction.Delete, ConnectionState.Open, true),
        ], seen);
    }

    /// <summary>What a policy does to read other rows: its own command on the engine's connection, in the engine's transaction.</summary>
    private static object? Read(DataSourceRequest request, string sql, params (string Name, object? Value)[] values)
    {
        using var command = request.Connection!.CreateCommand();
        command.Transaction = request.Transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command.ExecuteScalar();
    }
}
