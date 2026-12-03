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

/// <summary>The data source engine on SQLite, without Umbraco: every operation, the bind variables and publish validation.</summary>
public sealed partial class DataSourceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 14, 30, 0, TimeSpan.Zero);
    private static readonly DataSourceUser Owner = new("1001", "S-1-5-21-1", "jsmith", "jsmith@example.invalid", ["Planners"], false);
    private static readonly DataSourceUser Other = new("1002", "S-1-5-21-2", "kjones", "kjones@example.invalid", ["Crew"], false);
    private static readonly DataSourceUser Administrator = new("backoffice:admin", null, "admin", "admin@example.invalid", ["Administrators"], true) { UserGroupAliases = ["admin"] };
    private static readonly DataSourceUser Editor = new("backoffice:editor", null, "editor", "editor@example.invalid", ["Planners"], true) { UserGroupAliases = ["editor"] };
    private readonly string file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("data-source-test-").FullName, "tasks.db");
    private readonly ServiceProvider services;
    private readonly DataSourceRuntime runtime;

    public DataSourceTests()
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
            CREATE TABLE PAIRS (A INTEGER NOT NULL, B TEXT NOT NULL, LABEL TEXT NULL, PRIMARY KEY (A, B));
            CREATE TABLE LOOSE (ID INTEGER NOT NULL, LABEL TEXT NULL);
            CREATE VIEW OPEN_TASKS AS SELECT TASK_ID, TITLE FROM TASKS WHERE DONE = 0;
            INSERT INTO PROJECTS (PROJECT_ID, NAME) VALUES (1, 'Hangar'), (2, 'Runway');
            INSERT INTO TASKS (TITLE, OWNER_SID, PRIORITY, DUE_DATE, PROJECT_ID, TAG) VALUES
                ('Paint the hangar', 'S-1-5-21-1', 2, '2026-11-01', 1, 'Planners'),
                ('Sweep the runway', 'S-1-5-21-2', 1, '2026-11-02', 2, 'Crew'),
                ('Order cones', 'S-1-5-21-1', 3, NULL, NULL, 'Stores');
            INSERT INTO PAIRS (A, B, LABEL) VALUES (1, 'x', 'One x'), (1, 'y', 'One y');
            INSERT INTO LOOSE (ID, LABEL) VALUES (1, 'a'), (1, 'b');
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

}
