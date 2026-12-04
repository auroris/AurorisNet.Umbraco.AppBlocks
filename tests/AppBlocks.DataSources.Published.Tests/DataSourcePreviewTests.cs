using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DataSourcePreviewTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 14, 30, 0, TimeSpan.Zero);
    private static readonly DataSourceUser Owner = new("1001", "S-1-5-21-1", "jsmith", "jsmith@example.invalid", ["Planners"], false);
    private static readonly DataSourceUser Other = new("1002", "S-1-5-21-2", "kjones", "kjones@example.invalid", ["Crew"], false);
    private readonly string file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("data-source-test-").FullName, "tasks.db");
    private readonly ServiceProvider services;
    private readonly DataSourceRuntime runtime;

    public DataSourcePreviewTests()
    {
        Execute("""
            CREATE TABLE PROJECTS (PROJECT_ID INTEGER PRIMARY KEY, NAME TEXT NOT NULL);
            CREATE TABLE TASKS (
                TASK_ID INTEGER PRIMARY KEY,
                TITLE VARCHAR(100) NOT NULL,
                OWNER_SID TEXT NOT NULL,
                PRIORITY INTEGER NOT NULL DEFAULT 3,
                DUE_DATE TEXT NULL,
                DONE BOOLEAN NOT NULL DEFAULT 0,
                PROJECT_ID INTEGER NULL REFERENCES PROJECTS (PROJECT_ID),
                TAG TEXT NULL,
                VERSION INTEGER NOT NULL DEFAULT 1,
                CREATED_BY TEXT NULL, CREATED_AT TEXT NULL, UPDATED_BY TEXT NULL, UPDATED_AT TEXT NULL);
            CREATE TABLE TASK_LOG (ID INTEGER PRIMARY KEY, ENTRY TEXT NOT NULL);
            INSERT INTO PROJECTS (PROJECT_ID, NAME) VALUES (1, 'Hangar'), (2, 'Runway');
            INSERT INTO TASKS (TITLE, OWNER_SID, PRIORITY, DUE_DATE, PROJECT_ID, TAG) VALUES
                ('Paint the hangar', 'S-1-5-21-1', 2, '2026-11-01', 1, 'Planners'),
                ('Sweep the runway', 'S-1-5-21-2', 1, '2026-11-02', 2, 'Crew'),
                ('Order cones', 'S-1-5-21-1', 3, NULL, NULL, 'Stores');
            """);
        var configuration = new ConfigurationBuilder().Build();
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(configuration);
        collection.AddTestConnections(connections => connections.AddConnection("TasksDb", _ => new SqliteConnection($"Data Source={file};Pooling=False")));
        collection.AddSingleton<TimeProvider>(new FixedTime(Now));
        collection.AddSingleton<DataSourceRuntime>();
        services = collection.BuildServiceProvider();
        runtime = services.GetRequiredService<DataSourceRuntime>();
    }

    public void Dispose()
    {
        services.Dispose();
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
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

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
