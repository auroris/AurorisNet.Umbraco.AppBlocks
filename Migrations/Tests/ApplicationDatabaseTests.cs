using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Application databases: schema folders, the version table, once per process, and the engine over them.</summary>
public sealed class ApplicationDatabaseTests
{
    [Fact]
    public void ApplicationDatabase_CreateCommand_formats_parameters_and_DependsOn_ensures_dependencies_first()
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("schema-depends-").FullName;
        try
        {
            var depDir = Path.Combine(root, "dep");
            var appDir = Path.Combine(root, "app");
            Directory.CreateDirectory(Path.Combine(depDir, "sqlite"));
            Directory.CreateDirectory(Path.Combine(appDir, "sqlite"));
            System.IO.File.WriteAllText(Path.Combine(depDir, "sqlite", "001.sql"), "CREATE TABLE IF NOT EXISTS PARENT_T (ID INTEGER PRIMARY KEY);");
            System.IO.File.WriteAllText(Path.Combine(appDir, "sqlite", "001.sql"), "CREATE TABLE IF NOT EXISTS CHILD_T (ID INTEGER PRIMARY KEY, CREATED_AT TEXT, NOTE TEXT, PARENT_ID INTEGER REFERENCES PARENT_T(ID));");

            var depSchema = ApplicationSchema.FromDirectory(depDir, "dep");
            var appSchema = ApplicationSchema.FromDirectory(appDir, "app").DependsOn(depSchema);
            // Cycles are safely ignored without stack overflow.
            depSchema.DependsOn(appSchema);

            var dbFile = Path.Combine(root, "db.sqlite");
            using var connection = new SqliteConnection($"Data Source={dbFile};Pooling=False");
            connection.Open();
            ApplicationDatabase.Ensure(connection, appSchema);

            var stamp = new DateTime(2026, 11, 25, 14, 30, 5, 123, DateTimeKind.Utc);
            using (var insert = ApplicationDatabase.CreateCommand(connection,
                "INSERT INTO CHILD_T (ID, CREATED_AT, NOTE) VALUES (@id, @at, @note)",
                ("id", 1), ("@at", stamp), ("note", null)))
            {
                Assert.Equal("2026-11-25 14:30:05.123", insert.Parameters["@at"].Value);
                Assert.Equal(DBNull.Value, insert.Parameters["@note"].Value);
                insert.ExecuteNonQuery();
            }

            using var sqlServer = new SqlConnection();
            using var sqlCmd = ApplicationDatabase.CreateCommand(sqlServer, "SELECT @at, @bin", ("at", stamp), ("bin", new byte[] { 1, 2 }));
            Assert.Equal(DbType.DateTime2, sqlCmd.Parameters["@at"].DbType);
            Assert.Equal(DbType.Binary, sqlCmd.Parameters["@bin"].DbType);
            Assert.Equal(-1, sqlCmd.Parameters["@bin"].Size);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_stamp_CreateCommand_writes_on_SQLite_equals_the_same_instant_a_data_source_or_the_provider_binds()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var create = ApplicationDatabase.CreateCommand(connection, "CREATE TABLE STAMPS (ID INTEGER PRIMARY KEY, AT TEXT)")) create.ExecuteNonQuery();
        var sqlite = SqlDialect.For(AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite)!;
        foreach (var (id, utc) in new[] {
            (1, new DateTime(2026, 10, 19, 13, 0, 0, DateTimeKind.Utc)),
            (2, new DateTime(2026, 10, 19, 13, 0, 0, 120, DateTimeKind.Utc)),
            (3, new DateTime(2026, 10, 19, 13, 0, 0, DateTimeKind.Utc).AddTicks(1234567)) })
        {
            // A DateTime and a DateTimeOffset at another offset write the same text: UTC, without a zero fraction or trailing zeros.
            using (var insert = ApplicationDatabase.CreateCommand(connection, "INSERT INTO STAMPS VALUES (@id, @at)", ("id", id), ("at", utc)))
            {
                Assert.Equal(utc.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture), insert.Parameters["@at"].Value);
                insert.ExecuteNonQuery();
            }
            var moment = new DateTimeOffset(utc).ToOffset(TimeSpan.FromHours(-6));
            using (var offset = ApplicationDatabase.CreateCommand(connection, "SELECT @at", ("at", moment)))
                Assert.Equal(offset.Parameters["@at"].Value, Stamp(connection, id));

            // A data source's date-time field in the UTC convention, as its writes bind it.
            Assert.Equal(sqlite.ToDatabase(moment, FieldKinds.DateTime, null, DataSourceDateTimes.Utc), Stamp(connection, id));
            // Microsoft.Data.Sqlite's own DateTime text, which Interactive Reports' parameters and the attachments store bind.
            using var native = connection.CreateCommand();
            native.CommandText = "SELECT COUNT(*) FROM STAMPS WHERE ID = @id AND AT = @at AND AT <= @at AND NOT AT > @at";
            native.Parameters.AddWithValue("@id", id);
            native.Parameters.AddWithValue("@at", utc);
            Assert.Equal(1L, native.ExecuteScalar());
        }
        Assert.Equal("2026-10-19 13:00:00", Stamp(connection, 1));
        Assert.Equal("2026-10-19 13:00:00.12", Stamp(connection, 2));
        Assert.Equal("2026-10-19 13:00:00.1234567", Stamp(connection, 3));

        static string Stamp(SqliteConnection connection, int id)
        {
            using var read = ApplicationDatabase.CreateCommand(connection, "SELECT AT FROM STAMPS WHERE ID = @id", ("id", id));
            return (string)read.ExecuteScalar()!;
        }
    }

    [Fact]
    public void Edited_first_release_sql_names_the_development_database_remedy()
    {
        const string script = "CREATE TABLE ITEMS (ID INTEGER PRIMARY KEY);";
        var root = Folder(("1.0.0-Base/Items/sqlite/install.sql", script), ("1.0.0-Current/Items/sqlite/install.sql", script));
        try
        {
            var database = Path.Combine(root, "items.db");
            using (var connection = Open(database))
                ApplicationDatabase.Ensure(connection, ApplicationSchema.FromReleaseDirectory(root, "Items", "items"));
            foreach (var path in Directory.GetFiles(root, "install.sql", SearchOption.AllDirectories))
                File.AppendAllText(path, "\n-- revised");
            using var restart = new SqliteConnection($"Data Source={database};Pooling=False;Default Timeout=19");
            restart.Open();
            var error = Assert.Throws<ApplicationSchemaException>(() =>
                ApplicationDatabase.Ensure(restart, ApplicationSchema.FromReleaseDirectory(root, "Items", "items")));
            Assert.Contains("fresh development database", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Release_routes_install_current_upgrade_in_order_and_retry_a_failed_transition()
    {
        const string original = "CREATE TABLE REQUEST (ID INTEGER PRIMARY KEY);";
        const string current = "CREATE TABLE REQUEST (ID INTEGER PRIMARY KEY, NOTE TEXT, CLOSED INTEGER);";
        const string addNote = "ALTER TABLE REQUEST ADD NOTE TEXT;";
        const string addClosed = "ALTER TABLE REQUEST ADD CLOSED INTEGER;";
        var root = Folder(("1.0.0-Base/Portal/sqlite/install.sql", original),
            ("1.0.10-Current/Portal/sqlite/install.sql", current),
            ("1.0.0-1.0.2/Portal/sqlite/01.sql", addNote),
            ("1.0.2-1.0.10/Portal/sqlite/01.sql", addClosed + " INVALID SQL;"));
        var old = ApplicationSchema.FromReleaseDirectory(root, "Portal", "requests", "1.0.0-Base");
        var latest = ApplicationSchema.FromReleaseDirectory(root, "Portal", "requests");
        var clean = Path.Combine(root, "clean.db");
        var existing = Path.Combine(root, "existing.db");
        using (var db = Open(clean)) ApplicationDatabase.Ensure(db, latest);
        Assert.Equal(0L, Scalar(clean, "SELECT COUNT(*) FROM APP_SCHEMA WHERE SCRIPT LIKE 'requests/history/%-%' AND SCRIPT NOT LIKE '%-Current'"));
        using (var db = Open(existing))
        {
            ApplicationDatabase.Ensure(db, old);
            using var insert = db.CreateCommand();
            insert.CommandText = "INSERT INTO REQUEST VALUES (42)";
            insert.ExecuteNonQuery();
            await Assert.ThrowsAsync<ApplicationSchemaException>(() => ApplicationDatabase.EnsureAsync(db, latest));
            Assert.Equal(1L, Scalar(existing, "SELECT COUNT(*) FROM APP_SCHEMA WHERE SCRIPT = 'requests/release/1.0.2'"));
            Assert.Equal(0L, Scalar(existing, "SELECT COUNT(*) FROM pragma_table_info('REQUEST') WHERE name = 'CLOSED'"));
            File.WriteAllText(Path.Combine(root, "1.0.2-1.0.10/Portal/sqlite/01.sql"), addClosed);
            await ApplicationDatabase.EnsureAsync(db, latest);
        }
        Assert.Equal(42L, Scalar(existing, "SELECT ID FROM REQUEST"));
        const string columns = "SELECT group_concat(name) FROM pragma_table_info('REQUEST')";
        Assert.Equal(Scalar(clean, columns), Scalar(existing, columns));
        // Different connection strings stand for a new process, bypassing the process-local memo.
        using var restart = new SqliteConnection($"Data Source={existing};Pooling=False;Default Timeout=19");
        restart.Open();
        await ApplicationDatabase.EnsureAsync(restart, latest);
        Assert.True((await Assert.ThrowsAsync<ApplicationSchemaException>(() => ApplicationDatabase.EnsureAsync(restart, old))).DatabaseFromAnotherBuild);
        File.WriteAllText(Path.Combine(root, "1.0.0-1.0.2/Portal/sqlite/01.sql"), addNote + "-- edited");
        using var changed = new SqliteConnection($"Data Source={existing};Pooling=False;Default Timeout=20");
        changed.Open();
        Assert.Contains("has changed", (await Assert.ThrowsAsync<ApplicationSchemaException>(() => ApplicationDatabase.EnsureAsync(changed, latest))).Message);
    }

    /// <summary>Folders that do not lead from the base to the clean installer one release at a time are refused when they are read, before any database is opened.</summary>
    [Theory]
    [InlineData("1.0.0-Base|1.0.2-Current|1.0.1-1.0.2", null, "Migration 1.0.1-1.0.2 does not continue the chain from 1.0.0.")]
    [InlineData("1.0.0-Base|1.0.2-Current|1.0.0-1.0.1", null, "Migrations end at 1.0.1, but the clean installer is 1.0.2.")]
    [InlineData("1.0.0-Base|1.0.1-Current", null, "Migrations end at 1.0.0, but the clean installer is 1.0.1.")]
    [InlineData("1.0.0-Base|1.0.1-Current|1.0.0-1.0.0", null, "Migration 1.0.0-1.0.0 does not continue the chain from 1.0.0.")]
    [InlineData("1.0.0-Base|1.0.1-Current|1.0.0-1.0.1-rc", null, "Invalid migration folder 1.0.0-1.0.1-rc.")]
    [InlineData("1.0.0-Base|1.0.1-Current|1.0.0-1.0.1", "1.0.5-Base", "Unknown installation snapshot 1.0.5-Base.")]
    [InlineData("1.0-Base|1.0.1-Current", null, "Expected a major.minor.patch migration version, found 1.0.")]
    [InlineData("1.0.0-Base|1.0.01-Current", null, "Expected a major.minor.patch migration version, found 1.0.01.")]
    [InlineData("1.0.0-Base|1.0.1-Current|1.0.2-Current", null, "Migrations must have exactly one *-Current folder.")]
    [InlineData("1.0.1-Current", null, "Migrations must have exactly one *-Base folder.")]
    public void A_release_chain_that_does_not_lead_to_the_clean_installer_is_refused(string folders, string? snapshot, string problem)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ReleasePlan(folders.Split('|'), snapshot, folder => ApplicationSchema.FromDirectory(folder, "requests")));
        Assert.Equal(problem, error.Message);
    }

    [Fact]
    public void A_release_chain_is_followed_in_version_order_whatever_order_its_folders_are_listed_in()
    {
        var plan = new ReleasePlan(["1.0.2-1.0.10", "1.0.10-Current", "notes", "1.0.0-1.0.2", "1.0.0-Base"], null, folder => ApplicationSchema.FromDirectory(folder, "requests"));
        Assert.Equal(["1.0.0-1.0.2", "1.0.2-1.0.10"], plan.Transitions.Select(release => release.Folder).ToArray());
        Assert.Equal(("1.0.0-Base", "1.0.10-Current", false), (plan.Base.Folder, plan.Install.Folder, plan.IsFirstRelease));
        // The base snapshot installs the first release as it shipped, with no transitions of its own.
        var first = new ReleasePlan(["1.0.0-Base", "1.0.10-Current", "1.0.0-1.0.2", "1.0.2-1.0.10"], "1.0.0-Base", folder => ApplicationSchema.FromDirectory(folder, "requests"));
        Assert.Same(first.Base, first.Install);
        Assert.Empty(first.Transitions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_database_with_the_original_per_file_records_keeps_its_rows_and_runs_only_the_upgrade(bool bareRecord)
    {
        const string create = "CREATE TABLE ITEMS (ID INTEGER PRIMARY KEY); INSERT INTO ITEMS VALUES (7);";
        var root = Folder(("1.0.0-Base/Items/sqlite/migrations/0001.sql", create),
            ("1.0.1-Current/Items/sqlite/migrations/0001.sql", "CREATE TABLE ITEMS (ID INTEGER PRIMARY KEY, LABEL TEXT);"),
            ("1.0.0-1.0.1/Items/sqlite/01.sql", "ALTER TABLE ITEMS ADD LABEL TEXT;"));
        using var connection = Open(Path.Combine(root, "items.db"));
        await ApplicationDatabase.EnsureAsync(connection, ApplicationSchema.FromDirectory(Path.Combine(root, "1.0.0-Base", "Items"), "items"));
        if (bareRecord)
        {
            using var oldRecord = connection.CreateCommand();
            oldRecord.CommandText = "UPDATE APP_SCHEMA SET SCRIPT='migrations/0001.sql' WHERE SCRIPT='items/migrations/0001.sql'";
            Assert.Equal(1, oldRecord.ExecuteNonQuery());
        }
        await ApplicationDatabase.EnsureAsync(connection, ApplicationSchema.FromReleaseDirectory(root, "Items", "items"));
        Assert.Equal(7L, Scalar(connection.DataSource, "SELECT ID FROM ITEMS WHERE LABEL IS NULL"));
        Assert.Equal(1L, Scalar(connection.DataSource, "SELECT COUNT(*) FROM APP_SCHEMA WHERE SCRIPT='items/migrations/0001.sql'"));
    }

    [Fact]
    public async Task Sqlite_scripts_run_statement_by_statement_in_file_order_once_per_process()
    {
        var root = Folder(("sqlite/001-tables.sql", """
            CREATE TABLE IF NOT EXISTS ITEMS (ID INTEGER PRIMARY KEY, NAME TEXT NOT NULL);
            ALTER TABLE ITEMS ADD COLUMN NOTE TEXT NULL; -- a semicolon; inside a comment
            CREATE TABLE IF NOT EXISTS ITEM_LOG (ID INTEGER PRIMARY KEY, ENTRY TEXT NOT NULL);
            /* A trigger body holds semicolons of its own; */
            CREATE TRIGGER IF NOT EXISTS ITEMS_ADDED AFTER INSERT ON ITEMS
            BEGIN
                INSERT INTO ITEM_LOG (ENTRY) VALUES ('added; ' || NEW.NAME);
            END;
            """), ("sqlite/002-seed.sql", "INSERT OR IGNORE INTO ITEMS (ID, NAME, NOTE) VALUES (1, 'First; with a semicolon', 'seeded');"),
            ("sqlite/notes.txt", "Not a script."), ("sqlserver/001-tables.sql", "THIS IS NOT SQLITE"));
        var steps = new List<string>();
        var schema = ApplicationSchema.FromDirectory(root).Then((_, dialect) => steps.Add(dialect));
        var file = Path.Combine(root, "items.db");
        Assert.Equal(Path.GetFullPath(root), schema.Id);
        var name = Path.GetFileName(root);
        Assert.Equal(name, schema.Name);

        using (var first = Open(file)) ApplicationDatabase.Ensure(first, schema);
        using (var second = Open(file)) await ApplicationDatabase.EnsureAsync(second, schema);
        Assert.Equal(["sqlite"], steps); // The second ensure in this process was skipped.
        Assert.Equal("seeded", Scalar(file, "SELECT NOTE FROM ITEMS WHERE ID = 1"));
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'ITEMS_ADDED'"));
        Assert.Equal("added; First; with a semicolon", Scalar(file, "SELECT ENTRY FROM ITEM_LOG"));
        Assert.Equal($"{name}/001-tables.sql|{name}/002-seed.sql", Scalar(file, "SELECT group_concat(SCRIPT, '|') FROM (SELECT SCRIPT FROM APP_SCHEMA ORDER BY SCRIPT)"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA WHERE length(HASH) = 64 AND APPLIED_AT IS NOT NULL"));

        // A new process runs every script again: the column the ALTER adds is there, which counts as applied. A copy elsewhere under the same name is the same schema.
        var copy = Folder(("sqlite/001-tables.sql", File.ReadAllText(Path.Combine(root, "sqlite", "001-tables.sql"))),
            ("sqlite/002-seed.sql", File.ReadAllText(Path.Combine(root, "sqlite", "002-seed.sql"))));
        using (var again = Open(file)) await ApplicationDatabase.EnsureAsync(again, ApplicationSchema.FromDirectory(copy, name));
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM ITEM_LOG"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));
    }

    [Fact]
    public void A_failing_script_names_itself_leaves_nothing_behind_and_runs_again_once_fixed()
    {
        var root = Folder(("sqlite/001-good.sql", "CREATE TABLE IF NOT EXISTS GOOD (ID INTEGER PRIMARY KEY);"),
            ("sqlite/002-broken.sql", "CREATE TABLE IF NOT EXISTS HALF (ID INTEGER PRIMARY KEY);\nCREATE TABEL NOPE (ID INTEGER);"));
        var steps = 0;
        var schema = ApplicationSchema.FromDirectory(root).Then((_, _) => steps++);
        var file = Path.Combine(root, "broken.db");

        using (var connection = Open(file))
        {
            var error = Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, schema));
            Assert.Contains("002-broken.sql", error.Message);
            Assert.IsType<SqliteException>(error.InnerException);
        }
        Assert.Equal(0, steps);
        Assert.Equal(Path.GetFileName(root) + "/001-good.sql", Scalar(file, "SELECT group_concat(SCRIPT) FROM APP_SCHEMA"));
        Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'HALF'"));

        File.WriteAllText(Path.Combine(root, "sqlite", "002-broken.sql"), "CREATE TABLE IF NOT EXISTS HALF (ID INTEGER PRIMARY KEY);\nCREATE TABLE IF NOT EXISTS NOPE (ID INTEGER);");
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, schema);
        Assert.Equal(1, steps);
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('HALF', 'NOPE')"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));

        // A duplicate column counts as applied only for ALTER TABLE ... ADD; anywhere else it fails the script.
        var duplicate = Folder(("sqlite/001-twice.sql", "CREATE TABLE TWICE (A TEXT, A TEXT);"));
        using (var connection = Open(file))
            Assert.Contains("001-twice.sql", Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(duplicate))).Message);
    }

    [Fact]
    public async Task Run_once_scripts_and_steps_run_once_per_database_after_the_ensure_scripts()
    {
        var root = Folder(("sqlite/001-tables.sql", "CREATE TABLE IF NOT EXISTS ITEMS (ID INTEGER PRIMARY KEY, NAME TEXT NOT NULL);"),
            ("sqlite/migrations/002-rename.sql", "UPDATE ITEMS SET NAME = NAME || '!';"),
            ("sqlite/migrations/001-seed.sql", "INSERT INTO ITEMS (ID, NAME) VALUES (1, 'First');\nINSERT INTO ITEMS (ID, NAME) VALUES (2, 'Second');"),
            ("sqlite/migrations/readme.txt", "Not a script."));
        var order = new List<string>();
        ApplicationSchema Schema(string folder) => ApplicationSchema.FromDirectory(folder, "orders")
            .Then((_, _) => order.Add("every start"))
            .Once("count-items", (connection, transaction, dialect) => {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO ITEMS (ID, NAME) VALUES (3, 'From C#')";
                command.ExecuteNonQuery();
                order.Add("once " + dialect);
            });
        var file = Path.Combine(root, "once.db");
        using (var first = Open(file)) await ApplicationDatabase.EnsureAsync(first, Schema(root));
        Assert.Equal(["every start", "once sqlite"], order);
        Assert.Equal("First!|Second!|From C#", Scalar(file, "SELECT group_concat(NAME, '|') FROM (SELECT NAME FROM ITEMS ORDER BY ID)"));
        Assert.Equal("orders/001-tables.sql|orders/migrations/001-seed.sql|orders/migrations/002-rename.sql|orders/once/count-items",
            Scalar(file, "SELECT group_concat(SCRIPT, '|') FROM (SELECT SCRIPT FROM APP_SCHEMA ORDER BY SCRIPT)"));

        // A new process, or a copy of the schema elsewhere, finds the rows and runs only the ensure scripts and the every-start step.
        var copy = Folder(("sqlite/001-tables.sql", File.ReadAllText(Path.Combine(root, "sqlite", "001-tables.sql"))),
            // The same script with Windows line endings and a byte order mark is the same script.
            ("sqlite/migrations/001-seed.sql", "﻿" + File.ReadAllText(Path.Combine(root, "sqlite", "migrations", "001-seed.sql")).Replace("\n", "\r\n")),
            ("sqlite/migrations/002-rename.sql", File.ReadAllText(Path.Combine(root, "sqlite", "migrations", "002-rename.sql"))),
            ("sqlite/migrations/003-more.sql", "INSERT INTO ITEMS (ID, NAME) VALUES (4, 'Later');"));
        order.Clear();
        using (var again = Open(file)) ApplicationDatabase.Ensure(again, Schema(copy));
        Assert.Equal(["every start"], order);
        Assert.Equal("First!|Second!|From C#|Later", Scalar(file, "SELECT group_concat(NAME, '|') FROM (SELECT NAME FROM ITEMS ORDER BY ID)"));
        Assert.Equal(5L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));
    }

    [Fact]
    public void A_run_once_script_that_changed_after_it_ran_stops_the_ensure_and_names_itself()
    {
        var root = Folder(("sqlite/migrations/001-table.sql", "CREATE TABLE NOTES (ID INTEGER PRIMARY KEY);"));
        var file = Path.Combine(root, "changed.db");
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(root, "notes"));
        var changed = Folder(("sqlite/migrations/001-table.sql", "CREATE TABLE NOTES (ID INTEGER PRIMARY KEY, BODY TEXT);"),
            ("sqlite/migrations/002-after.sql", "CREATE TABLE AFTER_IT (ID INTEGER PRIMARY KEY);"));
        using (var connection = Open(file))
        {
            var error = Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(changed, "notes")));
            Assert.Contains("sqlite/migrations/001-table.sql", error.Message);
            Assert.Contains("has changed since it ran", error.Message);
        }
        // Nothing after it ran, and the original row stands.
        Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'AFTER_IT'"));
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));
    }

    [Fact]
    public void A_database_another_build_took_further_stops_the_ensure_before_anything_runs()
    {
        var root = Folder(("sqlite/migrations/0001-base.sql", "CREATE TABLE NOTES (ID INTEGER PRIMARY KEY);"),
            ("sqlite/migrations/0002-body.sql", "ALTER TABLE NOTES ADD COLUMN BODY TEXT NULL;"));
        var file = Path.Combine(root, "newer.db");
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(root, "notes"));

        // An older build has the first script only, with an ensure script and a step that would otherwise run.
        const string view = "DROP VIEW IF EXISTS NOTE_IDS; CREATE VIEW NOTE_IDS AS SELECT ID FROM NOTES;";
        var older = Folder(("sqlite/migrations/0001-base.sql", "CREATE TABLE NOTES (ID INTEGER PRIMARY KEY);"), ("sqlite/010-views.sql", view));
        var steps = 0;
        using (var connection = Open(file))
        {
            var error = Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(older, "notes").Then((_, _) => steps++)));
            Assert.True(error.DatabaseFromAnotherBuild);
            Assert.Contains("sqlite/migrations/0002-body.sql", error.Message);
            Assert.Contains("its last run-once script, 0001-base.sql", error.Message);
        }
        Assert.Equal(0, steps);
        Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'NOTE_IDS'"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));

        // A build that retired the first script and has later ones finds nothing ahead of it. Nor does a schema with no run-once scripts to compare.
        var retired = Folder(("sqlite/migrations/0002-body.sql", "ALTER TABLE NOTES ADD COLUMN BODY TEXT NULL;"),
            ("sqlite/migrations/0003-title.sql", "ALTER TABLE NOTES ADD COLUMN TITLE TEXT NULL;"));
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(retired, "notes"));
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM pragma_table_info('NOTES') WHERE name = 'TITLE'"));
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(Folder(("sqlite/010-views.sql", view)), "notes"));
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'NOTE_IDS'"));
    }

    [Fact]
    public void Two_schemas_in_one_database_keep_their_own_rows()
    {
        // Both have a 001-init.sql of their own, ensure and run-once, and a step of the same name.
        ApplicationSchema Schema(string name, string table) => ApplicationSchema.FromDirectory(Folder(
                ($"sqlite/001-init.sql", $"CREATE TABLE IF NOT EXISTS {table} (ID INTEGER PRIMARY KEY);"),
                ($"sqlite/migrations/001-init.sql", $"INSERT INTO {table} (ID) VALUES (1);")), name)
            .Once("seed", (connection, transaction, _) => {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"INSERT INTO {table} (ID) VALUES (2)";
                command.ExecuteNonQuery();
            });
        var file = Path.Combine(Folder(), "shared.db");
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, Schema("orders", "ORDERS"));
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, Schema("parts", "PARTS"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM ORDERS"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM PARTS"));
        Assert.Equal("orders/001-init.sql|orders/migrations/001-init.sql|orders/once/seed|parts/001-init.sql|parts/migrations/001-init.sql|parts/once/seed",
            Scalar(file, "SELECT group_concat(SCRIPT, '|') FROM (SELECT SCRIPT FROM APP_SCHEMA ORDER BY SCRIPT)"));

        // A schema may keep its rows in a table of its own.
        var own = ApplicationSchema.FromDirectory(Folder(("sqlite/migrations/001-notes.sql", "CREATE TABLE NOTES (ID INTEGER PRIMARY KEY);")), "notes").RecordIn("NOTES_VERSION");
        Assert.Equal("NOTES_VERSION", own.Table);
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, own);
        Assert.Equal("notes/migrations/001-notes.sql", Scalar(file, "SELECT SCRIPT FROM NOTES_VERSION"));
        Assert.Equal(6L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));
        Assert.Throws<ArgumentException>(() => own.RecordIn("NOTES; DROP TABLE ORDERS"));
        Assert.Throws<ArgumentException>(() => ApplicationSchema.FromDirectory(Folder(), "with\nnewline"));
    }

    [Fact]
    public void Rows_written_before_they_carried_the_schema_name_are_taken_over_and_nothing_runs_again()
    {
        var root = Folder(("sqlite/001-tables.sql", "CREATE TABLE IF NOT EXISTS ITEMS (ID INTEGER PRIMARY KEY);"),
            ("sqlite/migrations/001-seed.sql", "INSERT INTO ITEMS (ID) VALUES (1);"));
        var file = Path.Combine(Folder(), "legacy.db");
        var steps = 0;
        ApplicationSchema Schema() => ApplicationSchema.FromDirectory(root, "items").Once("count", (_, _, _) => steps++);
        // The database as the earlier ledger left it: the scripts and the step ran, under keys without the schema's name.
        using (var connection = Open(file))
        using (var command = connection.CreateCommand())
        {
            var seed = ApplicationDatabase.MigrationHash(File.ReadAllBytes(Path.Combine(root, "sqlite", "migrations", "001-seed.sql")));
            var step = ApplicationDatabase.MigrationHash(System.Text.Encoding.UTF8.GetBytes("count"));
            command.CommandText = $"""
                CREATE TABLE APP_SCHEMA (SCRIPT TEXT NOT NULL PRIMARY KEY, HASH TEXT NOT NULL, APPLIED_AT TEXT NOT NULL);
                CREATE TABLE ITEMS (ID INTEGER PRIMARY KEY); INSERT INTO ITEMS (ID) VALUES (1);
                INSERT INTO APP_SCHEMA VALUES ('001-tables.sql', 'X', '2026-01-01'), ('migrations/001-seed.sql', '{seed}', '2026-01-01'),
                    ('once/count', '{step}', '2026-01-01'), ('migrations/999-other.sql', 'ABC', '2026-01-01');
                """;
            command.ExecuteNonQuery();
        }
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, Schema());
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM ITEMS"));
        Assert.Equal(0, steps);
        // Another schema's earlier row is left for it to take.
        Assert.Equal("items/001-tables.sql|items/migrations/001-seed.sql|items/once/count|migrations/999-other.sql",
            Scalar(file, "SELECT group_concat(SCRIPT, '|') FROM (SELECT SCRIPT FROM APP_SCHEMA ORDER BY SCRIPT)"));
    }

    [Fact]
    public void A_failing_run_once_script_leaves_no_row_and_runs_again_once_fixed()
    {
        var root = Folder(("sqlite/migrations/001-broken.sql", "CREATE TABLE HALF (ID INTEGER PRIMARY KEY);\nCREATE TABEL NOPE (ID INTEGER);"));
        var file = Path.Combine(root, "broken-once.db");
        using (var connection = Open(file))
            Assert.Contains("migrations/001-broken.sql", Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(root))).Message);
        Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA"));
        Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'HALF'"));
        File.WriteAllText(Path.Combine(root, "sqlite", "migrations", "001-broken.sql"), "CREATE TABLE HALF (ID INTEGER PRIMARY KEY);\nCREATE TABLE NOPE (ID INTEGER);");
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(root, "notes"));
        Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('HALF', 'NOPE')"));

        // A step that throws leaves no row either.
        var attempts = 0;
        var flaky = ApplicationSchema.FromDirectory(Folder()).Once("flaky", (_, _, _) => { if (++attempts == 1) throw new InvalidOperationException("Not yet."); });
        using (var connection = Open(file))
            Assert.Contains("flaky", Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, flaky)).Message);
        using (var connection = Open(file)) ApplicationDatabase.Ensure(connection, flaky);
        Assert.Equal(2, attempts);
        Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM APP_SCHEMA WHERE SCRIPT LIKE '%/once/flaky'"));
    }

    [Fact]
    public void A_run_once_step_needs_a_unique_plain_name()
    {
        var schema = ApplicationSchema.FromDirectory(Folder()).Once("seed-1", (_, _, _) => { });
        Assert.Throws<ArgumentException>(() => schema.Once("seed-1", (_, _, _) => { }));
        Assert.Throws<ArgumentException>(() => schema.Once("", (_, _, _) => { }));
        Assert.Throws<ArgumentException>(() => schema.Once("a/b", (_, _, _) => { }));
    }

    [Fact]
    public void The_dialect_comes_from_the_connection_type()
    {
        Assert.Equal("sqlite", ApplicationDatabase.Dialect(new SqliteConnection()));
        Assert.Equal("sqlserver", ApplicationDatabase.Dialect(new SqlConnection()));
        Assert.Contains(nameof(OtherConnection), Assert.Throws<InvalidOperationException>(() => ApplicationDatabase.Dialect(new OtherConnection())).Message);
    }

    [Fact]
    public async Task The_data_source_engine_finds_the_schema_ensured_before_its_first_statement()
    {
        var schema = ApplicationSchema.FromDirectory(Folder(("sqlite/001-notes.sql",
            "CREATE TABLE IF NOT EXISTS NOTES (NOTE_ID INTEGER PRIMARY KEY, BODY TEXT NOT NULL, VERSION INTEGER NOT NULL DEFAULT 1);")));
        var dataRoot = Folder();
        using var provider = Services(dataRoot, schema);
        var file = Path.Combine(dataRoot, "App_Data", "TestDb.sqlite.db");
        Assert.False(File.Exists(file));

        var errors = new List<string>();
        var values = new Dictionary<string, object?> {
            ["alias"] = "notes", ["access"] = "Public", ["connection"] = "TestDb", ["source"] = "NOTES", ["keyColumns"] = "NOTE_ID",
            ["allowInsert"] = "1", ["allowUpdate"] = "1",
        };
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Notes", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        var source = new SqlDataSource(definition, provider.GetRequiredService<DataSourceRuntime>(), new OneUser(), []);
        Assert.True(source.Problem is null, source.Problem);

        var context = new FormExecutionContext(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "1")], IdentityConstants.ApplicationScheme)),
            Guid.NewGuid(), Guid.NewGuid(), "1", Guid.NewGuid().ToString());
        var created = await source.CreateAsync(JsonSerializer.SerializeToElement(new { body = "Kept in the application database" }), context, default);
        Assert.True(created.Status == 200, JsonSerializer.Serialize(created.Errors));
        var loaded = await source.LoadAsync(created.Record!.Key!, context, default);
        Assert.Equal("Kept in the application database", loaded.Record!.Values["body"]);
        Assert.EndsWith("/001-notes.sql", (string)Scalar(file, "SELECT SCRIPT FROM APP_SCHEMA")!);
    }

    [LocalDbFact]
    public async Task Sql_server_scripts_run_in_go_batches()
    {
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Connect Timeout=90;TrustServerCertificate=true";
        var database = "app_db_test_" + Guid.NewGuid().ToString("N")[..12];
        ExecuteSqlServer(master, $"CREATE DATABASE [{database}]");
        var connectionString = master + $";Initial Catalog={database};Pooling=false";
        try { await ExerciseSqlServerSchema(connectionString); }
        finally
        {
            SqlConnection.ClearAllPools();
            ExecuteSqlServer(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    internal static async Task ExerciseSqlServerSchema(string connectionString)
    {
        var root = Folder(("sqlserver/001-tables.sql", """
            IF OBJECT_ID(N'dbo.ITEMS', N'U') IS NULL
            CREATE TABLE dbo.ITEMS (ID int IDENTITY(1, 1) NOT NULL PRIMARY KEY, NAME nvarchar(50) NOT NULL);
            GO
            CREATE OR ALTER VIEW dbo.ITEM_NAMES AS SELECT NAME FROM dbo.ITEMS;
              go
            IF COL_LENGTH('dbo.ITEMS', 'NOTE') IS NULL ALTER TABLE dbo.ITEMS ADD NOTE nvarchar(100) NULL;
            """), ("sqlserver/migrations/001-seed.sql", "INSERT INTO dbo.ITEMS (NAME) VALUES (N'Seeded once');\nGO\nUPDATE dbo.ITEMS SET NOTE = N'once';"));
        var steps = 0;
        var schema = ApplicationSchema.FromDirectory(root, "items").Then((_, dialect) => { Assert.Equal("sqlserver", dialect); steps++; });
        // Two connection strings to one database are two memo entries, so the second ensure runs every batch again.
        foreach (var name in new[] { "first", "second" })
        {
            await using var connection = new SqlConnection(connectionString + $";Application Name={name}");
            await connection.OpenAsync();
            await ApplicationDatabase.EnsureAsync(connection, schema);
        }
        Assert.Equal(2, steps);
        Assert.Equal(1, ScalarSqlServer(connectionString, "SELECT COUNT(*) FROM sys.views WHERE name = 'ITEM_NAMES'"));
        Assert.Equal(1, ScalarSqlServer(connectionString, "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.ITEMS') AND name = 'NOTE'"));
        Assert.Equal(64L, Convert.ToInt64(ScalarSqlServer(connectionString, "SELECT LEN(HASH) FROM APP_SCHEMA WHERE SCRIPT = 'items/001-tables.sql'")));
        // The run-once script ran for the first connection string only: the second found its row.
        Assert.Equal(1, ScalarSqlServer(connectionString, "SELECT COUNT(*) FROM dbo.ITEMS WHERE NAME = N'Seeded once' AND NOTE = N'once'"));
        Assert.Equal(1, ScalarSqlServer(connectionString, "SELECT COUNT(*) FROM APP_SCHEMA WHERE SCRIPT = 'items/migrations/001-seed.sql'"));
    }

    private static ServiceProvider Services(string dataRoot, ApplicationSchema schema)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AppBlocks:DataRoot"] = dataRoot }).Build();
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(configuration);
        collection.AddTestConnections(connections => connections.AddApplicationDatabase("TestDb", schema));
        collection.AddSingleton<DataSourceRuntime>();
        return collection.BuildServiceProvider();
    }

    [Fact]
    public async Task Sql_for_another_dialect_refuses_before_creating_the_tracking_table()
    {
        var folder = Directory.CreateTempSubdirectory("appblocks-dialect-");
        try
        {
            var sql = folder.CreateSubdirectory("sqlserver");
            await File.WriteAllTextAsync(Path.Combine(sql.FullName, "001.sql"), "SELECT 1", TestContext.Current.CancellationToken);
            var schema = ApplicationSchema.FromDirectory(folder.FullName);
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            Assert.Throws<ApplicationSchemaException>(() => ApplicationDatabase.Ensure(connection, schema));
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'";
            Assert.Equal(0L, cmd.ExecuteScalar());
            File.Delete(Path.Combine(sql.FullName, "001.sql"));
            ApplicationDatabase.Ensure(connection, ApplicationSchema.FromDirectory(folder.FullName));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>A new temporary folder holding the given files, by path relative to it.</summary>
    private static string Folder(params (string Path, string Content)[] files)
    {
        var root = SiteDiagnostics.CreateTempSubdirectory("app-db-test-").FullName;
        foreach (var (path, content) in files)
        {
            var target = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, content);
        }
        return root;
    }

    private static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        return connection;
    }

    private static object? Scalar(string file, string sql)
    {
        using var connection = Open(file);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void ExecuteSqlServer(string connection, string sql)
    {
        using var database = new SqlConnection(connection);
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 90;
        command.ExecuteNonQuery();
    }

    private static object? ScalarSqlServer(string connection, string sql)
    {
        using var database = new SqlConnection(connection);
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class OneUser : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct)
            => Task.FromResult<DataSourceUser?>(new("1", "S-1-5-21-1", "jsmith", null, [], false));
    }

    private sealed class OtherConnection : System.Data.Common.DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override System.Data.ConnectionState State => System.Data.ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override System.Data.Common.DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
