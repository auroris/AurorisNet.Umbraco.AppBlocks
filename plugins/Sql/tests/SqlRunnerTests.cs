using System.Data.Common;
using System.Globalization;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.SqlWorkspace;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// One set of checks on each database: what a run reads, writes, rolls back and refuses. SQLite always runs, SQL Server where LocalDB is
/// installed, and PostgreSQL and Oracle with <c>--explicit only</c> and a connection to a disposable schema.
/// </summary>
public sealed class SqlRunnerTests
{
    private static readonly DataSourceUser Editor = new("backoffice:1", null, "jsmith", "jsmith@example.invalid", ["Editors", "Planners"], IsBackOfficeUser: true);

    [Fact]
    public Task Sqlite() => WithSqliteAsync(CheckAsync);

    [LocalDbFact]
    public async Task Sql_server()
    {
        SiteDiagnostics.SweepLocalDb();
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true";
        var database = "ds_test_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(new SqlConnection(master), $"CREATE DATABASE [{database}]");
        try { await CheckAsync(new(DatabaseDialect.SqlServer, () => new SqlConnection(master + $";Initial Catalog={database}"))); }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(new SqlConnection(master), $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    [Fact(Explicit = true)]
    public async Task Postgres()
    {
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_POSTGRES_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_POSTGRES_CONNECTION to a disposable database with CREATE SCHEMA permission.");
        var schema = "ab_sql_" + Guid.NewGuid().ToString("N");
        var options = new NpgsqlConnectionStringBuilder(supplied) { SearchPath = schema };
        await ExecuteAsync(new NpgsqlConnection(supplied), $"CREATE SCHEMA {schema}");
        try { await CheckAsync(new(DatabaseDialect.Postgres, () => new NpgsqlConnection(options.ConnectionString))); }
        finally { await ExecuteAsync(new NpgsqlConnection(supplied), $"DROP SCHEMA {schema} CASCADE"); }
    }

    [Fact(Explicit = true)]
    public async Task Oracle()
    {
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_ORACLE_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_ORACLE_CONNECTION to a disposable schema with CREATE TABLE, TRIGGER and PROCEDURE permission.");
        await CheckAsync(new(DatabaseDialect.Oracle, () => new OracleConnection(supplied)));
    }

    [Fact]
    public Task A_query_that_runs_too_long_is_stopped_and_a_run_can_be_cancelled() => WithSqliteAsync(async bench => {
        const string endless = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT count(*) FROM n";
        await StopsAsync(bench, endless);
    });

    [Fact]
    public Task A_transaction_left_open_is_rolled_back_so_the_next_writer_is_not_kept_waiting() => WithSqliteAsync(async bench => {
        await bench.RunAsync("CREATE TABLE t (a INTEGER)");
        var open = await bench.RunAsync("BEGIN; INSERT INTO t VALUES (1);");
        Assert.True(open.RolledBack);
        Assert.NotNull(open.Error);
        var ended = await bench.RunAsync("BEGIN; INSERT INTO t VALUES (2); COMMIT;");
        Assert.False(ended.RolledBack);
        Assert.Null(ended.Error);
        Assert.Equal("2", await bench.ValueAsync("SELECT group_concat(a) FROM t"));
    });

    [Fact]
    public Task What_a_run_sets_on_its_connection_does_not_reach_the_next_one() => WithSqliteAsync(async bench => {
        var set = await bench.RunAsync("PRAGMA cache_size = -123; ATTACH ':memory:' AS other; CREATE TEMP TABLE kept (a); SELECT count(*) FROM pragma_database_list;");
        Assert.All(set.Outcomes, outcome => { Assert.Null(outcome.Error); Assert.Null(outcome.Affected); });
        Assert.Equal("3", set.Outcomes[^1].Results[0].Rows[0][0]);
        Assert.Equal("1", await bench.ValueAsync("SELECT count(*) FROM pragma_database_list"));
        Assert.NotEqual("-123", await bench.ValueAsync("PRAGMA cache_size"));
    });

    [Fact]
    public Task Only_the_statement_at_the_cursor_runs_and_its_error_names_the_editor_line() => WithSqliteAsync(async bench => {
        const string sql = "CREATE TABLE a (x);\n\nSELECT *\nFROM missing;\nCREATE TABLE b (x);";
        var result = await bench.RunAsync(new(Guid.NewGuid(), "Test", sql, 25, 25));
        var outcome = Assert.Single(result.Outcomes);
        Assert.Equal(3, outcome.Line);
        Assert.Contains("no such table: missing", outcome.Error);
        Assert.Equal("0", await bench.ValueAsync("SELECT count(*) FROM sqlite_schema"));
    });

    [Fact]
    public Task Limits_outside_their_range_are_refused() => WithSqliteAsync(async bench => {
        Assert.NotNull((await bench.RunAsync(new(Guid.NewGuid(), "Test", "SELECT 1", 0, 0, Rows: 0))).Error);
        Assert.NotNull((await bench.RunAsync(new(Guid.NewGuid(), "Test", "SELECT 1", 0, 0, Seconds: 3601))).Error);
        Assert.Equal("There is no statement here.", (await bench.RunAsync("-- nothing")).Error);
    });

    private static async Task CheckAsync(Bench bench)
    {
        var kind = bench.Kind;
        var (number, dual) = kind == DatabaseDialect.Oracle ? ("NUMBER(10)", " FROM dual") : ("int", "");
        var table = kind == DatabaseDialect.Oracle ? "AB" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant() : "orders";
        try
        {
            var created = await bench.RunAsync($"CREATE TABLE {table} (id {number} PRIMARY KEY, name varchar(50), qty {number});");
            Assert.Null(Assert.Single(created.Outcomes).Error);
            Assert.Null(created.Outcomes[0].Affected);

            // Each statement of a selection commits by itself and says how many rows it wrote, up to the first that fails.
            var inserts = string.Join("\n", Enumerable.Range(1, 12).Select(id => $"INSERT INTO {table} VALUES ({id}, 'Item {id}', {id * 10});"));
            var inserted = await bench.RunAsync(inserts + $"\nINSERT INTO {table} VALUES (1, 'Twice', 0);\nDELETE FROM {table} WHERE id = 2;");
            if (kind == DatabaseDialect.SqlServer)
            {
                // A batch is SQL Server's own to run: a duplicate key ends its statement, and the batch goes on.
                Assert.NotNull(Assert.Single(inserted.Outcomes).Error);
                Assert.Equal("11", await bench.ValueAsync($"SELECT count(*) FROM {table}"));
                Assert.Equal(1, (await bench.RunAsync($"INSERT INTO {table} VALUES (2, 'Item 2', 20)")).Outcomes[0].Affected);
            }
            else
            {
                Assert.Equal(13, inserted.Outcomes.Count);
                Assert.All(inserted.Outcomes.Take(12), outcome => { Assert.Null(outcome.Error); Assert.Equal(1, outcome.Affected); });
                Assert.NotNull(inserted.Outcomes[^1].Error);
                Assert.Equal(13, inserted.Outcomes[^1].Line);
                Assert.Equal("12", await bench.ValueAsync($"SELECT count(*) FROM {table}"));
            }

            // A query stops at the row limit and says there is more. Names and values come back as the database has them.
            var limited = await bench.RunAsync($"SELECT id, name, qty AS \"Quantity\", NULL AS none FROM {table} ORDER BY id", rows: 5);
            Assert.Null(limited.Error);
            Assert.Null(limited.Outcomes[0].Error);
            var page = Assert.Single(Assert.Single(limited.Outcomes).Results);
            Assert.True(page.More);
            Assert.Equal(5, page.Rows.Count);
            Assert.Equal("Quantity", page.Columns[2].Name);
            Assert.Equal([true, false, true], page.Columns.Take(3).Select(column => column.Number));
            Assert.Equal(["5", "Item 5", "50", null], page.Rows[4]);
            Assert.False((await bench.RunAsync($"SELECT id FROM {table}", rows: 12)).Outcomes[0].Results[0].More);

            // A parameter needs a sample before anything runs. The user's facts do not.
            var asks = await bench.RunAsync($"SELECT name, :USER_NAME AS who FROM {table} WHERE id = :PARAM.id AND qty > :FIELD.least");
            Assert.True(asks.Missing);
            Assert.Empty(asks.Outcomes);
            Assert.Equal([":USER_NAME", ":PARAM.id", ":FIELD.least"], asks.Variables.Select(variable => variable.Name));
            Assert.Equal(["jsmith", null, null], asks.Variables.Select(variable => variable.Value));
            var answered = await bench.RunAsync($"SELECT name, :USER_NAME AS who FROM {table} WHERE id = :PARAM.id AND qty > :FIELD.least AND (:PARAM.none IS NULL OR name = :PARAM.none)",
                samples: new() { [":PARAM.id"] = "7", [":field.least"] = "5", [":PARAM.none"] = null });
            Assert.Null(answered.Outcomes[0].Error);
            Assert.Equal(["Item 7", "jsmith"], Assert.Single(answered.Outcomes[0].Results[0].Rows));
            Assert.Equal("1", await bench.ValueAsync("SELECT 1" + (dual.Length > 0 ? dual : "") + " WHERE 'Editors' IN (:USER_GROUPS)"));
            var groups = await bench.RunAsync($"SELECT 1{dual} WHERE 'Cooks' IN (:USER_GROUPS)", samples: new() { [":USER_GROUPS"] = "Pilots, Cooks" });
            Assert.Single(groups.Outcomes[0].Results[0].Rows);
            Assert.Contains(":NOPE", (await bench.RunAsync($"SELECT :NOPE{dual}")).Error);
            var timed = await bench.RunAsync($"UPDATE {table} SET name = 'x' WHERE id = 1 AND :NOW IS NULL", samples: new() { [":NOW"] = "soon" });
            Assert.Equal(":NOW needs a date and time.", timed.Error);

            // Without a WHERE nothing runs until it is confirmed. A trial writes nothing that stays, so it does not ask.
            var unfiltered = await bench.RunAsync($"UPDATE {table} SET qty = 0;");
            Assert.Equal([$"UPDATE {table} SET qty = 0"], unfiltered.Unfiltered!);
            Assert.Empty(unfiltered.Outcomes);
            var trial = await bench.RunAsync($"DELETE FROM {table}; SELECT count(*) AS n FROM {table};", trial: true);
            Assert.True(trial.RolledBack);
            Assert.All(trial.Outcomes, outcome => Assert.Null(outcome.Error));
            Assert.Equal(12, trial.Outcomes[0].Affected);
            Assert.Equal("0", trial.Outcomes[^1].Results[^1].Rows[0][0]);
            Assert.Equal("12", await bench.ValueAsync($"SELECT count(*) FROM {table}"));
            var confirmed = await bench.RunAsync($"UPDATE {table} SET qty = 0;", confirmed: true);
            Assert.Equal(12, confirmed.Outcomes[0].Affected);
            Assert.Equal("0", await bench.ValueAsync($"SELECT sum(qty) FROM {table}"));
            Assert.Contains("COMMIT", (await bench.RunAsync($"DELETE FROM {table} WHERE id = 1; COMMIT;", trial: true)).Error);

            // A trial's tables go with it, except on Oracle, which would commit them.
            var made = await bench.RunAsync($"CREATE TABLE {table}_2 (id {number});", trial: true);
            if (kind == DatabaseDialect.Oracle) { Assert.NotNull(made.Error); Assert.Empty(made.Outcomes); }
            else
            {
                Assert.Null(made.Outcomes[0].Error);
                Assert.NotNull((await bench.RunAsync($"SELECT * FROM {table}_2")).Outcomes[0].Error);
            }

            // The line of a mistake, where the database says it, past a bind variable and a statement before it.
            if (kind is DatabaseDialect.Postgres or DatabaseDialect.SqlServer)
            {
                var sql = $"SELECT 1;\n\nSELECT :USER_NAME AS a,\n  missing\nFROM {table};";
                var wrong = (await bench.RunAsync(new(Guid.NewGuid(), "Test", sql, sql.Length - 3, sql.Length - 3))).Outcomes[0];
                Assert.Equal(3, wrong.Line);
                Assert.Contains("missing", wrong.Error);
                Assert.DoesNotContain("POSITION", wrong.Error);
                Assert.InRange(wrong.ErrorLine!.Value, kind == DatabaseDialect.Postgres ? 4 : 3, 4);
            }
            if (kind == DatabaseDialect.Postgres) await PostgresAsync(bench);
            if (kind == DatabaseDialect.SqlServer) await SqlServerAsync(bench);
            if (kind == DatabaseDialect.Oracle) await OracleAsync(bench, table);
        }
        finally { if (kind == DatabaseDialect.Oracle) await bench.RunAsync($"DROP TABLE {table} PURGE"); }
    }

    private static async Task PostgresAsync(Bench bench)
    {
        // What a query's functions wrote for the rows shown is kept, and the query goes no further than them.
        await bench.RunAsync("""
            CREATE TABLE seen (id int);
            CREATE FUNCTION see(i int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN INSERT INTO seen VALUES (i); RETURN i; END $$;
            """);
        var many = await bench.RunAsync("SELECT see(i) FROM (SELECT generate_series(1, 1000000000) AS i) n", rows: 3);
        Assert.Null(many.Outcomes[0].Error);
        Assert.True(many.Outcomes[0].Results[0].More);
        Assert.Equal("4", await bench.ValueAsync("SELECT count(*) FROM seen"));
        var written = await bench.RunAsync("WITH gone AS (DELETE FROM seen WHERE id > 1 RETURNING id) SELECT * FROM gone ORDER BY id", rows: 2);
        Assert.True(written.Outcomes[0].Results[0].More);
        Assert.Equal("1", await bench.ValueAsync("SELECT count(*) FROM seen"));
        var values = await bench.RunAsync("""
            SET TIME ZONE 'UTC';
            SELECT 12345678901234567890.1230::numeric, 1e40::numeric, '2026-01-02'::date, '2026-01-02 03:04:05.5'::timestamp, '2026-01-02 03:04:05+00'::timestamptz, 'infinity'::timestamp,
                true, '{1,NULL,3}'::int[], '\x0aff'::bytea, '{"a":1}'::jsonb, '1 mon 2 days'::interval, ROW(1, 'a'), 9007199254740993::bigint, repeat('x', 5000)
            """);
        Assert.Null(values.Outcomes[1].Error);
        var row = values.Outcomes[1].Results[0].Rows[0];
        Assert.Equal("12345678901234567890.1230", row[0]);
        Assert.Equal(["2026-01-02", "2026-01-02 03:04:05.5", "2026-01-02 03:04:05+00", "infinity"], row[2..6]);
        Assert.Equal(["true", "{1,NULL,3}", "\\x0aff", "{\"a\": 1}", "1 mon 2 days", "(1,a)"], row[6..12]);
        Assert.Equal([true, true, false], values.Outcomes[1].Results[0].Columns.Take(3).Select(column => column.Number));
        Assert.Equal("9007199254740993", row[12]);
        Assert.Equal(4001, row[13]!.Length);
        Assert.Equal(41, row[1]!.Length);
        var left = await bench.RunAsync("BEGIN; INSERT INTO seen VALUES (9);");
        Assert.True(left.RolledBack);
        Assert.Equal("1", await bench.ValueAsync("SELECT count(*) FROM seen"));
        Assert.Null((await bench.RunAsync("BEGIN; INSERT INTO seen VALUES (9); SELECT * FROM seen; COMMIT;")).Error);
        Assert.Equal("2", await bench.ValueAsync("SELECT count(*) FROM seen"));
        await StopsAsync(bench, "SELECT pg_sleep(60)");
    }

    private static async Task SqlServerAsync(Bench bench)
    {
        var batch = await bench.RunAsync("DECLARE @a int = 4;\nSELECT @a AS a;\nSELECT @a + 1 AS b, 'x' AS c;\nGO\nSELECT 6 AS d;");
        Assert.Equal(2, batch.Outcomes.Count);
        Assert.Equal(["4", "5"], batch.Outcomes[0].Results.Select(result => result.Rows[0][0]));
        // Reading stops at the limit without stopping what the batch does next.
        var long1 = await bench.RunAsync("SELECT TOP 5000 a.object_id FROM sys.all_objects a CROSS JOIN sys.all_objects b; CREATE TABLE after_rows (id int);", rows: 3);
        Assert.Null(long1.Outcomes[0].Error);
        Assert.Equal("0", await bench.ValueAsync("SELECT count(*) FROM after_rows"));
        Assert.Null((await bench.RunAsync("CREATE PROCEDURE p AS SELECT 1 AS one; SELECT 2 AS two;")).Outcomes[0].Error);
        Assert.Equal(2, (await bench.RunAsync("EXEC p")).Outcomes[0].Results.Count);
        var left = await bench.RunAsync("BEGIN TRAN; INSERT INTO after_rows VALUES (1);");
        Assert.True(left.RolledBack);
        Assert.Equal("0", await bench.ValueAsync("SELECT count(*) FROM after_rows"));
        var values = await bench.RunAsync("SELECT CAST('99999999999999999999999999999999999999' AS decimal(38,0)), CAST('2026-01-02' AS date), CAST('2026-01-02T03:04:05' AS datetime2), 0x0aff, CAST(1 AS bit)");
        Assert.Equal(["99999999999999999999999999999999999999", "2026-01-02", "2026-01-02 03:04:05", "0x0AFF", "true"], values.Outcomes[0].Results[0].Rows[0]);
        await StopsAsync(bench, "WAITFOR DELAY '00:01:00'");
    }

    private static async Task OracleAsync(Bench bench, string table)
    {
        // :NEW is the trigger's own, not a bind variable.
        var trigger = await bench.RunAsync($"CREATE OR REPLACE TRIGGER {table}_T BEFORE INSERT ON {table} FOR EACH ROW\nBEGIN\n  :NEW.qty := 7;\nEND;\n/\nINSERT INTO {table} (id, name) VALUES (99, 'Trigger');");
        Assert.All(trigger.Outcomes, outcome => Assert.Null(outcome.Error));
        Assert.Equal("7", await bench.ValueAsync($"SELECT qty FROM {table} WHERE id = 99"));
        var wrong = (await bench.RunAsync($"CREATE OR REPLACE PROCEDURE {table}_P AS\nBEGIN\n  missing_thing;\nEND;")).Outcomes[0];
        Assert.Contains("MISSING_THING", wrong.Error);
        Assert.Equal(3, wrong.ErrorLine);
        await bench.RunAsync($"DROP PROCEDURE {table}_P");
        var block = await bench.RunAsync($"BEGIN\n  UPDATE {table} SET qty = 8 WHERE id = :PARAM.id;\nEND;", samples: new() { [":PARAM.id"] = "99" });
        Assert.Null(block.Outcomes[0].Error);
        Assert.Equal("8", await bench.ValueAsync($"SELECT qty FROM {table} WHERE id = 99"));
        await StopsAsync(bench, "SELECT count(*) FROM all_objects a, all_objects b, all_objects c, all_objects d");
    }

    private static async Task StopsAsync(Bench bench, string endless)
    {
        var late = await bench.RunAsync(new(Guid.NewGuid(), "Test", endless, 0, 0, Seconds: 1));
        Assert.Equal("Stopped after 1 second.", Assert.Single(late.Outcomes).Error);
        Assert.InRange(late.Outcomes[0].Milliseconds, 900, 15_000);
        var id = Guid.NewGuid();
        var running = Task.Run(() => bench.RunAsync(new(id, "Test", endless, 0, 0, Seconds: 60)));
        Assert.False(bench.Runs.Cancel(Guid.NewGuid()));
        for (var i = 0; i < 100 && !running.IsCompleted; i++)
        {
            bench.Runs.Cancel(id);
            await Task.Delay(100);
        }
        var cancelled = await running.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(cancelled.Cancelled);
        Assert.Empty(cancelled.Outcomes);
        Assert.False(bench.Runs.Cancel(id));
    }

    private static async Task WithSqliteAsync(Func<Bench, Task> body)
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("sql-").FullName, "test.db");
        try { await body(new(DatabaseDialect.Sqlite, () => new SqliteConnection($"Data Source={file}"))); }
        finally { SqliteConnection.ClearAllPools(); }
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class Bench(DatabaseDialect kind, Func<DbConnection> create) : IApplicationConnectionFactory
    {
        public DatabaseDialect Kind => kind;
        public SqlRuns Runs { get; } = new();
        public DbConnection CreateConnection(string name) => create();
        public DatabaseDialect Dialect(string name) => kind;
        public void SetDetectedDialect(string name, DatabaseDialect detected) { }

        public Task<SqlRunResult> RunAsync(SqlRunRequest request)
            => new SqlRunner(this, new ConnectionCatalog(new ConfigurationBuilder().Build(), new Host(), new EphemeralDataProtectionProvider()), Runs)
                .RunAsync(request, Editor, TestContext.Current.CancellationToken);

        public Task<SqlRunResult> RunAsync(string sql, int rows = 500, Dictionary<string, string?>? samples = null, bool trial = false, bool confirmed = false)
            => RunAsync(new(Guid.NewGuid(), "Test", sql, 0, sql.Length, samples, rows, Trial: trial, Confirmed: confirmed));

        public async Task<string?> ValueAsync(string sql)
        {
            var result = await RunAsync(sql);
            Assert.Null(result.Error);
            Assert.Null(result.Outcomes[0].Error);
            return result.Outcomes[0].Results[0].Rows[0][0];
        }
    }

    private sealed class Host : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Development";
    }
}
