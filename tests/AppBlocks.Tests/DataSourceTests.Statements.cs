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
    public async Task Groups_and_allow_flags_limit_who_may_do_what()
    {
        var readers = Working(Tasks(("access", "Specific groups"), ("readGroups", "Planners"), ("writeGroups", "Leads")));
        Assert.Equal(200, (await readers.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(403, (await readers.LoadAsync("1", Context(Other), default)).Status);
        var record = (await readers.LoadAsync("1", Context(Owner), default)).Record!;
        Assert.False(record.Capabilities.Update);
        Assert.Equal(403, (await readers.UpdateAsync("1", Json(new { title = "Planner edit" }), record.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(403, (await readers.CreateAsync(Json(new { title = "Planner task" }), Context(Owner), default)).Status);
        // User Groups never bypass or impersonate the configured Member Groups.
        Assert.Equal(403, (await readers.UpdateAsync("1", Json(new { title = "Administrator edit" }), record.Checksum!, Context(Administrator), default)).Status);
        Assert.Equal(403, (await readers.LoadAsync("1", Context(Editor), default)).Status);

        var writers = Working(Tasks(("writeGroups", "Crew")));
        Assert.Equal(200, (await writers.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(403, (await writers.CreateAsync(Json(new { title = "Owner task" }), Context(Owner), default)).Status);
        Assert.Equal(200, (await writers.CreateAsync(Json(new { title = "Crew task" }), Context(Other), default)).Status);

        var noDelete = Working(Tasks(("allowDelete", "0"), ("allowInsert", "0")));
        var task = (await noDelete.LoadAsync("2", Context(Owner), default)).Record!;
        Assert.True(task.Capabilities is { Update: true, Delete: false });
        Assert.Equal(403, (await noDelete.DeleteAsync("2", task.Checksum!, Context(Administrator), default)).Status);
        Assert.Equal(403, (await noDelete.CreateAsync(Json(new { title = "x" }), Context(Administrator), default)).Status);
        Assert.Equal(1, Count("TASK_ID = 2"));
    }

    [Fact]
    public async Task Values_and_keys_are_bound_never_spliced_into_statements()
    {
        var source = Working(Tasks(("source", "SELECT * FROM TASKS WHERE TITLE <> :PARAM.exclude OR :PARAM.exclude IS NULL"), ("keyColumns", "TASK_ID")));
        foreach (var key in new[] { "1 OR 1=1", "1; DELETE FROM TASKS", "' OR ''='", "", "999" })
            Assert.Equal(404, (await source.LoadAsync(key, Context(Owner), default)).Status);
        var hostile = "Robert'); DROP TABLE TASKS; --";
        var loaded = await source.LoadAsync("1", Context(Owner, new() { ["exclude"] = hostile }), default);
        Assert.Equal(200, loaded.Status);
        Assert.Equal(404, (await source.LoadAsync("1", Context(Owner, new() { ["exclude"] = "Paint the hangar" }), default)).Status);
        var created = await source.CreateAsync(Json(new { title = hostile }), Context(Owner), default);
        Assert.Equal(hostile, created.Record!.Values["title"]);
        Assert.Equal(hostile, Scalar($"SELECT TITLE FROM TASKS WHERE TASK_ID = {created.Record.Key}"));
        Assert.Equal(4, Count());
    }

    [Fact]
    public async Task Creates_are_idempotent_per_submission()
    {
        var source = Working(Tasks());
        var context = Context(Owner);
        var first = await source.CreateAsync(Json(new { title = "Once" }), context, default);
        var retry = await source.CreateAsync(Json(new { title = "Once" }), context, default);
        Assert.Equal(first.Record!.Key, retry.Record!.Key);
        Assert.Equal(1, Count("TITLE = 'Once'"));
        Assert.Equal(422, (await source.CreateAsync(Json(new { title = "Twice" }), context, default)).Status);
        Assert.Equal(200, (await source.CreateAsync(Json(new { title = "Once" }), Context(Owner), default)).Status);
        Assert.Equal(2, Count("TITLE = 'Once'"));
        Assert.Equal(204, (await source.DeleteAsync(first.Record.Key!, first.Record.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(404, (await source.CreateAsync(Json(new { title = "Once" }), context, default)).Status); // The receipt outlives the row.
    }

    [Fact]
    public async Task A_select_source_writes_the_key_table_and_keeps_its_other_columns_read_only()
    {
        var source = Working(Tasks(
            ("source", "SELECT t.TASK_ID, t.TITLE, t.PROJECT_ID, p.NAME AS PROJECT_NAME, t.TITLE || '!' AS SHOUT, t.VERSION, t.OWNER_SID\nFROM TASKS t LEFT JOIN PROJECTS p ON p.PROJECT_ID = t.PROJECT_ID -- every task"),
            ("mapping", ""), ("auditColumns", ""), ("insertDefaults", "OWNER_SID = :USER_SID")));
        var fields = source.Fields.ToDictionary(f => f.Key);
        Assert.True(fields["projectName"].ReadOnly && fields["shout"].ReadOnly);
        Assert.False(fields["title"].ReadOnly || fields["projectId"].ReadOnly);
        var task = (await source.LoadAsync("1", Context(Owner), default)).Record!;
        Assert.Equal("Hangar", task.Values["projectName"]);
        Assert.Equal("Paint the hangar!", task.Values["shout"]);
        var updated = await source.UpdateAsync("1", Json(new { title = "Paint it", projectId = "2" }), task.Checksum!, Context(Owner), default);
        Assert.Equal("Runway", updated.Record!.Values["projectName"]);
        Assert.Equal("Paint it!", updated.Record.Values["shout"]);
        Assert.Equal(422, (await source.UpdateAsync("1", Json(new { projectName = "Other" }), updated.Record.Checksum!, Context(Owner), default)).Status);
        var created = await source.CreateAsync(Json(new { title = "Through the SELECT", projectId = "1" }), Context(Owner), default);
        Assert.Equal("Hangar", created.Record!.Values["projectName"]);
        Assert.Equal("Hangar", Scalar("SELECT NAME FROM PROJECTS WHERE PROJECT_ID = 1"));
    }

    [Fact]
    public async Task User_groups_bind_as_a_list_and_the_restriction_applies_to_the_select()
    {
        var source = Working(Tasks(("rowRestriction", "TAG IN (:USER_GROUPS) OR OWNER_SID = :USER_SID AND :NOW > '2000-01-01'")));
        Assert.Equal(200, (await source.LoadAsync("2", Context(Other), default)).Status); // Crew
        Assert.Equal(404, (await source.LoadAsync("1", Context(Other), default)).Status);
        Assert.Equal(200, (await source.LoadAsync("3", Context(Owner), default)).Status); // by SID
        var noGroups = Working(Tasks(("rowRestriction", "TAG IN (:USER_GROUPS)")));
        Assert.Equal(404, (await noGroups.LoadAsync("1", Context(Administrator), default)).Status);
        Assert.Equal(200, (await noGroups.LoadAsync("1", Context(Owner), default)).Status); // Planners
    }

    [Fact]
    public async Task NOW_UTC_binds_the_same_reading_as_NOW_as_ISO_text_with_Z_in_SQLite()
    {
        // A server six hours behind UTC, at 23:30 local: the UTC date has already turned.
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test-06", TimeSpan.FromHours(-6), "Test-06", "Test-06");
        var clock = new ZonedTime(new DateTimeOffset(2026, 10, 24, 5, 30, 0, TimeSpan.Zero), zone);
        var western = new DataSourceRuntime(services.GetRequiredService<AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory>(),
            services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DataSourceRuntime>>(), clock);
        SqlDataSource Western(params (string Alias, object? Value)[] settings)
        {
            var source = new SqlDataSource(Definition(Tasks(settings)), western, new TestUsers(), []);
            Assert.True(source.Problem is null, source.Problem);
            return source;
        }
        var restricted = Western(("rowRestriction",
            "OWNER_SID = :USER_SID AND :NOW_UTC = '2026-10-24T05:30:00Z' AND :NOW = '2026-10-23 23:30:00'"
            + " AND strftime('%s', :NOW_UTC) - strftime('%s', :NOW) = 21600 AND :NOW_UTC > '2026-10-24T05:29:59Z'"));
        Assert.Equal(200, (await restricted.LoadAsync("1", Context(Owner), default)).Status);
        var defaults = await Western(("insertDefaults", "OWNER_SID = :USER_SID\nDUE_DATE = :NOW_UTC\nTAG = :NOW_UTC"))
            .InitializeAsync(Context(Owner), default);
        Assert.Equal("2026-10-24", defaults.Record!.Values["dueDate"]);
        Assert.Equal("2026-10-24T05:30:00Z", defaults.Record.Values["tag"]);
        Assert.Contains(":NOW_UTC", Source(Tasks(("rowRestriction", ":NOW_UTCX IS NULL"))).Problem);
        // A date-time field takes the same moment from :NOW_UTC as from :NOW; its column's convention decides the wall time written.
        var utcDefault = await Western(("mapping", """{ "dueDate": { "kind": "datetime" } }"""), ("insertDefaults", "OWNER_SID = :USER_SID\nDUE_DATE = :NOW_UTC"))
            .InitializeAsync(Context(Owner), default);
        Assert.Equal(DateTimeOffset.Parse("2026-10-24T05:30:00Z"), DateTimeOffset.Parse((string)utcDefault.Record!.Values["dueDate"]!));
    }

    private sealed class ZonedTime(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => zone;
    }

    [Theory]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.SqlServer)]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.Oracle)]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.Postgres)]
    public void NOW_UTC_binds_a_typed_UTC_timestamp_outside_SQLite(AurorisNet.AppBlocks.Connections.DatabaseDialect kind)
    {
        var moment = new DateTime(2026, 10, 24, 5, 30, 0, DateTimeKind.Utc);
        var bound = Assert.IsType<TypedValue>(SqlDialect.For(kind)!.NowUtc(moment));
        var wall = bound.Value switch { DateTimeOffset value => Assert.IsType<DateTimeOffset>(value).UtcDateTime, var value => Assert.IsType<DateTime>(value) };
        Assert.Equal(moment, DateTime.SpecifyKind(wall, DateTimeKind.Utc));
        Assert.Equal("2026-10-24T05:30:00Z", SqlDialect.For(AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite)!.NowUtc(moment));
    }

    [Fact]
    public async Task Only_code_holds_bind_variables_never_strings_or_comments()
    {
        var source = Working(Tasks(("rowRestriction",
            "OWNER_SID = :USER_SID AND TAG <> ':NOT_A_VARIABLE' -- :ALSO_NOT, and a closing ) in a comment\n/* :NOR_THIS */ AND '10:30' = '10:30'")));
        Assert.Equal(200, (await source.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(404, (await source.LoadAsync("2", Context(Owner), default)).Status);
        Assert.Contains("closes a parenthesis", Source(Tasks(("rowRestriction", "1 = 1) OR (1 = 1"))).Problem);
        Assert.Contains("unterminated comment", Source(Tasks(("rowRestriction", "1 = 1 /* open"))).Problem);
    }

    [Fact]
    public async Task Custom_statements_run_whole_with_bound_parameters()
    {
        var source = Working(Tasks(("customStatements", """
            -- insert
            INSERT INTO TASK_LOG (ENTRY) VALUES ('created by ' || :USER_NAME);
            INSERT INTO TASKS (TITLE, OWNER_SID, TAG) VALUES (UPPER(:FIELD.title), :USER_SID, 'custom') RETURNING TASK_ID;
            -- update
            UPDATE TASKS SET TITLE = :FIELD.title || ' (edited)', VERSION = VERSION + 1, UPDATED_BY = :USER_KEY
            WHERE TASK_ID = :FIELD.taskId AND VERSION = :FIELD.version
            -- delete
            INSERT INTO TASK_LOG (ENTRY) VALUES ('deleted ' || :FIELD.taskId);
            DELETE FROM TASKS WHERE TASK_ID = :FIELD.taskId
            """)));
        var created = await source.CreateAsync(Json(new { title = "custom insert" }), Context(Owner), default);
        Assert.Equal(200, created.Status);
        Assert.Equal("CUSTOM INSERT", created.Record!.Values["title"]);
        Assert.Equal("created by jsmith", Scalar("SELECT ENTRY FROM TASK_LOG ORDER BY ID DESC LIMIT 1"));
        var updated = await source.UpdateAsync(created.Record.Key!, Json(new { title = "Renamed" }), created.Record.Checksum!, Context(Owner), default);
        Assert.Equal("Renamed (edited)", updated.Record!.Values["title"]);
        Assert.Equal("1001", Scalar($"SELECT UPDATED_BY FROM TASKS WHERE TASK_ID = {created.Record.Key}"));
        Assert.Equal(409, (await source.UpdateAsync(created.Record.Key!, Json(new { title = "Stale" }), created.Record.Checksum!, Context(Owner), default)).Status);
        Assert.Equal(204, (await source.DeleteAsync(created.Record.Key!, updated.Record.Checksum!, Context(Owner), default)).Status);
        Assert.Equal($"deleted {created.Record.Key}", Scalar("SELECT ENTRY FROM TASK_LOG ORDER BY ID DESC LIMIT 1"));
        Assert.Equal(0, Count($"TASK_ID = {created.Record.Key}"));
    }

    [Fact]
    public async Task Composite_keys_join_their_values_with_a_bar()
    {
        var pairs = Working(new() {
            ["alias"] = "pairs", ["access"] = "Public", ["connection"] = "TasksDb", ["source"] = "PAIRS", ["keyColumns"] = "A, B",
            ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1",
        });
        var row = (await pairs.LoadAsync("1|y", Context(Owner), default)).Record!;
        Assert.Null(row.Checksum);
        Assert.Equal("One y", row.Values["label"]);
        Assert.Equal("1|y", row.Key);
        Assert.Equal(404, (await pairs.LoadAsync("1", Context(Owner), default)).Status);
        Assert.Equal(200, (await pairs.UpdateAsync("1|y", Json(new { label = "Changed" }), row.Checksum!, Context(Owner), default)).Status);
        Assert.Equal("One x", Scalar("SELECT LABEL FROM PAIRS WHERE A = 1 AND B = 'x'"));
        Assert.Equal(422, (await pairs.UpdateAsync("1|x", Json(new { b = "z" }), (await pairs.LoadAsync("1|x", Context(Owner), default)).Record!.Checksum!, Context(Owner), default)).Status);
        var created = await pairs.CreateAsync(Json(new { a = "2", b = "z", label = "Two z" }), Context(Owner), default);
        Assert.Equal("2|z", created.Record!.Key);
        // A bar or percent sign inside a value is escaped, so the key still reads back as its parts.
        var awkward = await pairs.CreateAsync(Json(new { a = "3", b = "x|y%z", label = "Awkward" }), Context(Owner), default);
        Assert.Equal("3|x%7Cy%25z", awkward.Record!.Key);
        Assert.Equal("Awkward", (await pairs.LoadAsync(awkward.Record.Key!, Context(Owner), default)).Record!.Values["label"]);
    }

    [Theory]
    [InlineData(FieldKinds.Time, false)]
    [InlineData(FieldKinds.Time, true)]
    [InlineData(FieldKinds.DateTime, false)]
    [InlineData(FieldKinds.DateTime, true)]
    public async Task Precise_time_keys_remain_distinct_and_round_trip_through_reads_and_writes(string kind, bool composite)
    {
        var prefix = kind == FieldKinds.DateTime ? "2026-11-12 " : "";
        Execute($"""
            CREATE TABLE PRECISE_KEYS (AT TEXT NOT NULL, GROUP_ID INTEGER NOT NULL, LABEL TEXT, PRIMARY KEY (AT, GROUP_ID));
            INSERT INTO PRECISE_KEYS VALUES ('{prefix}12:00:00.1234567', 1, 'First'), ('{prefix}12:00:00.1234568', 1, 'Second');
            """);
        var source = Working(new() {
            ["alias"] = "precise", ["access"] = "Public", ["connection"] = "TasksDb", ["source"] = "PRECISE_KEYS",
            ["keyColumns"] = composite ? "AT, GROUP_ID" : "AT", ["dateTimeMode"] = "Utc",
            ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1",
            ["mapping"] = JsonSerializer.Serialize(new { at = new { kind } }),
        });
        var context = Context(Owner);
        var listed = await source.ListRowsAsync(new("groupId", "1"), context, 10, default);
        Assert.Equal(200, listed.Status);
        Assert.NotNull(listed.Rows);
        Assert.Equal(2, listed.Rows.Select(row => row.Key).Distinct().Count());
        Assert.Single(listed.Rows.Select(row => row.Values["at"]).Distinct()); // The browser still displays milliseconds.
        foreach (var row in listed.Rows) Assert.Equal(200, (await source.LoadAsync(row.Key!, context, default)).Status);

        var first = listed.Rows.Single(row => Equals(row.Values["label"], "First"));
        Assert.Contains(".1234567", first.Key);
        var changed = await source.UpdateAsync(first.Key!, Json(new { at = first.Values["at"], label = "Changed" }), null, context, default);
        Assert.Equal(200, changed.Status);
        Assert.Equal($"{prefix}12:00:00.1234567", Scalar("SELECT AT FROM PRECISE_KEYS WHERE LABEL = 'Changed'"));
        Assert.Equal(204, (await source.DeleteAsync(first.Key!, null, context, default)).Status);
        Assert.Equal("Second", Scalar("SELECT LABEL FROM PRECISE_KEYS"));

        var exact = kind == FieldKinds.DateTime ? "2026-11-12T12:00:00.1234569+00:00" : "12:00:00.1234569";
        var created = await source.CreateAsync(Json(new { at = exact, groupId = "1", label = "New" }), context, default);
        Assert.Equal(200, created.Status);
        Assert.Contains(".1234569", created.Record!.Key);
        Assert.Equal(200, (await source.LoadAsync(created.Record.Key!, context, default)).Status);
        Assert.Equal($"{prefix}12:00:00.1234569", Scalar("SELECT AT FROM PRECISE_KEYS WHERE LABEL = 'New'"));
    }

    [Theory]
    [InlineData(FieldKinds.Time)]
    [InlineData(FieldKinds.DateTime)]
    public async Task Checksums_detect_changes_below_the_displayed_time_precision(string kind)
    {
        var prefix = kind == FieldKinds.DateTime ? "2026-11-12 " : "";
        Execute($"""
            CREATE TABLE PRECISE_VALUES (ID INTEGER PRIMARY KEY, AT TEXT NOT NULL, LABEL TEXT);
            INSERT INTO PRECISE_VALUES VALUES (1, '{prefix}12:00:00.1234567', 'Original');
            """);
        var source = Working(new() {
            ["alias"] = "precise", ["access"] = "Public", ["connection"] = "TasksDb", ["source"] = "PRECISE_VALUES", ["keyColumns"] = "ID",
            ["dateTimeMode"] = "Utc", ["concurrencyMode"] = DataSourceConcurrency.Checksum, ["allowUpdate"] = "1", ["allowDelete"] = "1",
            ["mapping"] = JsonSerializer.Serialize(new { at = new { kind } }),
        });
        var context = Context(Owner);
        var original = (await source.LoadAsync("1", context, default)).Record!;
        Execute($"UPDATE PRECISE_VALUES SET AT = '{prefix}12:00:00.1234568' WHERE ID = 1");
        var current = (await source.LoadAsync("1", context, default)).Record!;
        Assert.Equal(original.Values["at"], current.Values["at"]);
        Assert.NotEqual(original.Checksum, current.Checksum);
        Assert.Equal(409, (await source.UpdateAsync("1", Json(new { label = "Stale" }), original.Checksum, context, default)).Status);
        Assert.Equal(409, (await source.DeleteAsync("1", original.Checksum, context, default)).Status);
        Assert.Equal(200, (await source.UpdateAsync("1", Json(new { label = "Fresh" }), current.Checksum, context, default)).Status);
    }
}
