using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Connections;
using Microsoft.Data.Sqlite;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// An application's own database: a connection registered with AppBlocks by name, whose schema is ensured
/// the first time the process opens it. An application with its own tables uses this rather than its own
/// create-if-missing code; the sample orders database is one.
/// </summary>
public static partial class ApplicationDatabase
{
    private static readonly ConcurrentDictionary<(string ConnectionString, string Dialect, string Schema), Memo> Ensured = new();
    private static long schemaRevision;
    /// <summary>A process-wide revision that changes when an application schema is ensured, invalidating cached plans.</summary>
    public static long SchemaRevision => Volatile.Read(ref schemaRevision);

    /// <summary>SQLite has no <c>ADD COLUMN IF NOT EXISTS</c>; such a statement whose column is there counts as applied.</summary>
    private static readonly Regex AddColumn = new(@"^(?:\s|--[^\n]*|/\*.*?\*/)*ALTER\s+TABLE\s.+\sADD\s",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private sealed class Memo
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile bool Done;

        public void Complete()
        {
            Interlocked.Increment(ref schemaRevision);
            Done = true;
        }
    }

    /// <summary>
    /// Registers connection <paramref name="name"/> with AppBlocks. The connection string is a connection saved under that
    /// name, or <c>ConnectionStrings:&lt;name&gt;</c> with <c>ConnectionStrings:&lt;name&gt;_ProviderName</c>, which takes every name
    /// <see cref="ConnectionCatalog.Provider"/> does and is SQL Server when a connection string is set without one, as Umbraco reads it,
    /// read from the provider's configuration when a connection is created. Without a connection string it is a SQLite file
    /// <paramref name="defaultFile"/> (default <c>&lt;name&gt;.sqlite.db</c>) in the instance data folder, resolved as
    /// <see cref="ApplicationDatabase.DataFile(IServiceProvider, string)"/> resolves it, with its folder created.
    /// The first time a connection to a given connection string opens in this process, wherever that string came from, the
    /// schema is ensured on a separate connection to the same database before the caller proceeds; a failed ensure fails
    /// that open and the next open tries again. Testing the connection in the backoffice opens it without ensuring anything.
    /// </summary>
    public static ConnectionRegistry AddApplicationDatabase(this ConnectionRegistry connections, string name, ApplicationSchema? schema = null,
        string? defaultFile = null)
    {
        connections.AddConnection(name, provider => Create(provider, name, defaultFile, forUse: true));
        connections.LookOnlyConnections[name] = provider => Create(provider, name, defaultFile, forUse: false);
        if (schema is not null) connections.Schemas[name] = schema;
        return connections;
    }

    /// <summary>Ensures the schema when <paramref name="connection"/> opens, on another connection from <paramref name="create"/>.</summary>
    internal static DbConnection EnsureOnOpen(DbConnection connection, Func<DbConnection> create, string name, ApplicationSchema schema, IServiceProvider provider)
    {
        RegisterTimeZoneFunction(connection);
        // Startup validation creates and disposes a connection without opening it, so nothing happens before an open.
        connection.StateChange += (sender, change) => {
            if (change.CurrentState != ConnectionState.Open || sender is not DbConnection opened || IsEnsured(opened, schema)) return;
            try
            {
                using var separate = create();
                separate.Open();
                if (EnsureOnceAsync(separate, schema, sync: true, default).GetAwaiter().GetResult() is { } scripts)
                    provider.GetService<ILoggerFactory>()?.CreateLogger(typeof(ApplicationDatabase)).LogInformation(
                        "Ensured the schema of connection {Connection} ({Dialect}): {Scripts} scripts.", name, Dialect(separate), scripts);
            }
            catch
            {
                opened.Close();
                throw;
            }
        };
        return connection;
    }

    /// <summary>
    /// Ensures a schema on an open connection, once per process per connection string and schema id. A release schema installs its
    /// selected snapshot or applies the transitions after the recorded release. A plain script directory creates the
    /// version table (<see cref="ApplicationSchema.Table"/>, <c>APP_SCHEMA</c> by default, with <c>SCRIPT</c>, <c>HASH</c> and
    /// <c>APPLIED_AT</c>) if missing, runs every script of the connection's dialect in file-name order, each in its own transaction
    /// with its row, then the run-once scripts of its <c>migrations</c> folder that have no row yet, then the C# steps. Ensure
    /// scripts are idempotent, so every process start runs them all; the table records each one's SHA-256 and when the last start
    /// applied it. A run-once script or step runs once per database. Every row begins with the schema's <see cref="ApplicationSchema.Name"/>:
    /// <c>&lt;name&gt;/&lt;file&gt;</c>, <c>&lt;name&gt;/migrations/&lt;file&gt;</c> or <c>&lt;name&gt;/once/&lt;step&gt;</c>, so schemas
    /// sharing a database keep their own rows. A row written before rows carried the name, such as <c>migrations/&lt;file&gt;</c>, is taken
    /// over by the first schema that expects it, so an existing database runs nothing again. A run-once script whose text no longer
    /// matches its recorded hash stops the ensure with an <see cref="ApplicationSchemaException"/> naming it. So does a database that
    /// has run a run-once script later than any the schema has, before anything runs: another build of the application changed it
    /// (<see cref="ApplicationSchemaException.DatabaseFromAnotherBuild"/>). Any failure throws
    /// <see cref="ApplicationSchemaException"/> naming the script, and the next call tries again.
    /// </summary>
    public static Task EnsureAsync(DbConnection connection, ApplicationSchema schema, CancellationToken ct = default)
        => EnsureOnceAsync(connection, schema, sync: false, ct);

    /// <summary>The synchronous <see cref="EnsureAsync(DbConnection, ApplicationSchema, CancellationToken)"/>, for code that runs inside an open.</summary>
    public static void Ensure(DbConnection connection, ApplicationSchema schema) => EnsureOnceAsync(connection, schema, sync: true, default).GetAwaiter().GetResult();

    /// <summary>
    /// Ensures a feature's own schema as <see cref="EnsureAsync(DbConnection, ApplicationSchema, CancellationToken)"/> does, except that an account
    /// without the rights to do so still gets on with tables an administrator created by hand: when the ensure fails and every
    /// one of <paramref name="tables"/> can be read, they count as ensured for this process, for that manually managed installation. A failed managed upgrade still needs to succeed before the application uses the tables. A failure that leaves the tables unusable throws as the ensure did, and the next call tries again.
    /// </summary>
    public static async Task EnsureOrAcceptAsync(DbConnection connection, ApplicationSchema schema, IReadOnlyList<string> tables, CancellationToken ct)
    {
        try { await EnsureOnceAsync(connection, schema, sync: false, ct); }
        // Tables another build has taken further are not tables to get on with, however readable they are.
        catch (DbException error) when (!ct.IsCancellationRequested && error is not ApplicationSchemaException { DatabaseFromAnotherBuild: true }
            && error is not ApplicationSchemaException { UpgradeFailed: true } && (schema.Releases is null || DatabaseInspector.Refusal(error) == DatabaseRefusal.Denied))
        {
            if (!await DatabaseInspector.TablesReadableAsync(connection, tables, ct)) throw;
            Ensured[(connection.ConnectionString, Dialect(connection), schema.Id)].Complete();
        }
    }

    /// <summary>A dialect's scripts as the ensure runs them, one after another, for a person to run by hand. The version table is not part of them.</summary>
    public static string Script(ApplicationSchema schema, string dialect)
    {
        var files = schema.Scripts(dialect).AsEnumerable();
        if (schema.Releases is not null) files = files.Concat(schema.Migrations(dialect));
        return string.Concat(files.Select(script => Encoding.UTF8.GetString(script.Content).TrimStart('﻿')));
    }

    /// <summary>The schema folder name for a connection, by its type (<see cref="DatabaseKinds.Of"/> and <see cref="DatabaseKinds.SchemaFolder"/>).</summary>
    public static string Dialect(DbConnection connection) => DatabaseKinds.Of(connection).SchemaFolder();

    /// <summary>
    /// Creates a command on <paramref name="connection"/> with <paramref name="sql"/> and named <paramref name="parameters"/>
    /// bound using AppBlocks' cross-database conventions (UTC <c>yyyy-MM-dd HH:mm:ss[.fffffff]</c> on SQLite, <see cref="DbType.DateTime2"/>
    /// on SQL Server, and <see cref="DBNull.Value"/> for nulls). Parameter names may include or omit a leading <c>@</c> or <c>:</c>.
    /// </summary>
    public static DbCommand CreateCommand(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
        => CreateCommand(connection, null, sql, parameters);

    /// <summary>
    /// Creates a command on <paramref name="connection"/> inside <paramref name="transaction"/> with <paramref name="sql"/> and named
    /// <paramref name="parameters"/> bound using AppBlocks' cross-database conventions.
    /// </summary>
    public static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) AddParameter(command, name, value);
        return command;
    }

    /// <summary>
    /// Adds a named parameter to <paramref name="command"/> using AppBlocks' cross-database conventions:
    /// <see cref="DateTime"/> values format as UTC <c>yyyy-MM-dd HH:mm:ss[.fffffff]</c> on SQLite and bind as <see cref="DbType.DateTime2"/>
    /// on SQL Server; <see cref="DateTimeOffset"/> formats as UTC <c>yyyy-MM-dd HH:mm:ss[.fffffff]</c> on SQLite; <see cref="DateOnly"/>
    /// formats as <c>yyyy-MM-dd</c> on SQLite; <c>null</c> binds as <see cref="DBNull.Value"/>. The SQLite text is the form
    /// Microsoft.Data.Sqlite writes a <see cref="DateTime"/> in, with trailing zeros of the fraction removed, which data source writes
    /// and Interactive Reports' parameters also use, so stamps compare as text with them, an exact tie included.
    /// </summary>
    public static DbParameter AddParameter(DbCommand command, string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var kind = command.Connection is { } connection && DatabaseKinds.TryOf(connection, out var detected) ? detected : (DatabaseDialect?)null;
        var isOracle = kind is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        var parameter = command.CreateParameter();
        var bare = name.TrimStart('@', ':');
        parameter.ParameterName = isOracle ? bare : name.StartsWith('@') ? name : "@" + bare;
        if (value is null or DBNull)
        {
            parameter.Value = DBNull.Value;
        }
        else if (kind == DatabaseDialect.Sqlite)
        {
            parameter.Value = value switch
            {
                DateTime dt => SqliteText(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime()),
                DateTimeOffset dto => SqliteText(dto.UtcDateTime),
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => value,
            };
        }
        else if (kind == DatabaseDialect.SqlServer)
        {
            parameter.Value = value;
            if (value is DateTime) parameter.DbType = DbType.DateTime2;
            else if (value is byte[]) { parameter.DbType = DbType.Binary; parameter.Size = -1; }
        }
        else
        {
            parameter.Value = value;
            if (isOracle && value is DateTime) parameter.DbType = DbType.DateTime;
            else if (isOracle && value is byte[] && parameter.GetType().GetProperty("OracleDbType") is { CanWrite: true } type && type.PropertyType.IsEnum)
                type.SetValue(parameter, Enum.Parse(type.PropertyType, "Blob"));
        }
        command.Parameters.Add(parameter);
        return parameter;
    }

    /// <summary>A UTC date and time as SQLite stores it: <c>yyyy-MM-dd HH:mm:ss</c>, then a fraction only when it is not zero, without trailing zeros.</summary>
    private static string SqliteText(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.');

    private static DbConnection Create(IServiceProvider provider, string name, string? defaultFile, bool forUse)
    {
        // A catalog has already answered for a configured or saved string by the time this runs; a builder with no catalog behind it still has the configuration.
        if (ConnectionCatalog.Configured(provider.GetRequiredService<IConfiguration>(), name) is { } configured) return ConnectionCatalog.Create(configured, applicationDatabase: forUse);
        var file = ApplicationDatabase.DataFile(provider, defaultFile ?? name + ".sqlite.db");
        // SQLite creates the file on open but not its folder. Something only looking, such as the setup screen, leaves the disk as it found it.
        var value = LocalDatabaseFiles.ConnectionString(file);
        return forUse ? LocalDatabaseFiles.Create(value) : new SqliteConnection(value);
    }

    /// <summary>A named application's SQLite file beside the CMS SQLite file, or under App_Data without a file-backed SQLite CMS.</summary>
    public static string DataFile(IServiceProvider provider, string fileName)
    {
        var configuration = provider.GetRequiredService<IConfiguration>();
        var environment = provider.GetRequiredService<IWebHostEnvironment>();
        var path = LocalDatabaseFiles.PathFor(configuration, environment, fileName);
        var previous = LocalDatabaseFiles.FallbackPath(configuration, environment, fileName);
        // Changing the default location must not silently replace an existing application's data with an empty file.
        return !File.Exists(path) && File.Exists(previous) ? previous : path;
    }

    // SQLite's built-in localtime modifier only knows the server's zone. Application views can convert UTC
    // with the same time-zone rules as .NET, including the offset in effect at the stored instant.
    /// <summary>
    /// Registers what AppBlocks adds to a SQLite connection: <c>appblocks_at_time_zone(value, zone)</c> and the functions and collation
    /// of <see cref="SqliteText"/>. Every connection AppBlocks opens has them already; call it for one the site opens itself. Any other
    /// database's connection is returned as it is.
    /// </summary>
    public static T RegisterTimeZoneFunction<T>(T connection) where T : DbConnection
    {
        if (connection is SqliteConnection sqlite)
            sqlite.CreateFunction<string?, string?, string?>("appblocks_at_time_zone", (value, zone) =>
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant)
                    && !string.IsNullOrWhiteSpace(zone) && TimeZoneInfo.TryFindSystemTimeZoneById(zone.Trim(), out var timeZone)
                    ? TimeZoneInfo.ConvertTime(instant, timeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : null);
        Databases.SqliteText.Register(connection);
        return connection;
    }

    private static bool IsEnsured(DbConnection connection, ApplicationSchema schema)
        => Ensured.TryGetValue((connection.ConnectionString, Dialect(connection), schema.Id), out var memo) && memo.Done;

    /// <summary>
    /// The one implementation of both forms. With <paramref name="sync"/> every call is synchronous and the task is
    /// complete when it returns, so <see cref="Ensure"/> never blocks on asynchronous work. Returns the number of
    /// scripts run, or null when this process had already ensured the schema.
    /// </summary>
    private static async Task<int?> EnsureOnceAsync(DbConnection connection, ApplicationSchema schema, bool sync, CancellationToken ct, HashSet<string>? visiting = null)
    {
        if (connection.State != ConnectionState.Open) throw new InvalidOperationException("A schema is ensured on an open connection.");
        if (visiting is null) RegisterTimeZoneFunction(connection);
        foreach (var dependency in schema.Dependencies)
        {
            visiting ??= new HashSet<string>(StringComparer.Ordinal) { schema.Id };
            if (!visiting.Add(dependency.Id)) continue;
            await EnsureOnceAsync(connection, dependency, sync, ct, visiting);
        }
        // Read after the open, which is when SqlClient drops a password the string does not persist.
        var memo = Ensured.GetOrAdd((connection.ConnectionString, Dialect(connection), schema.Id), _ => new Memo());
        if (memo.Done) return null;
        if (sync) memo.Gate.Wait(ct); else await memo.Gate.WaitAsync(ct);
        try
        {
            if (memo.Done) return null;
            var dialect = Dialect(connection);
            schema.CheckDialect(dialect);
            var table = schema.Table;
            await ExecuteAsync(connection, null, dialect, VersionTable(dialect, table), sync, ct);
            var applied = await AppliedAsync(connection, table, sync, ct);
            var ran = schema.Releases is { } releases
                ? await ApplyReleaseAsync(connection, schema, releases, dialect, applied, sync, ct)
                : await ApplyScriptsAsync(connection, schema, dialect, applied, sync, ct);
            foreach (var step in schema.Steps)
            {
                if (step.Once is { } once)
                {
                    var legacy = "once/" + step.Name;
                    var hash = MigrationHash(Encoding.UTF8.GetBytes(step.Name!));
                    if (await RecordedAsync(connection, dialect, table, applied, schema.Name + "/" + legacy, legacy, hash, sync, ct) is not null) continue;
                    await RunOnceAsync(connection, dialect, table, schema.Name + "/" + legacy, hash, $"run-once step {step.Name} of schema {schema.Name}",
                        transaction => { once(connection, transaction, dialect); return Task.CompletedTask; }, sync, ct);
                    continue;
                }
                try { step.Always!(connection, dialect); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new ApplicationSchemaException($"A step of schema {schema.Id} failed: {error.Message}", error);
                }
            }
            memo.Complete();
            return ran;
        }
        finally { memo.Gate.Release(); }
    }

    private static async Task<int> ApplyScriptsAsync(DbConnection connection, ApplicationSchema schema, string dialect,
        Dictionary<string, string> applied, bool sync, CancellationToken ct)
    {
        var table = schema.Table;
        var scripts = schema.Scripts(dialect);
        var migrations = schema.Migrations(dialect);
        // Before anything runs: a database another build has taken further is left exactly as it is.
        FromThisBuild(schema, dialect, migrations, applied);
        foreach (var (name, content) in scripts) await RunAsync(connection, dialect, table, schema.Name + "/" + name, name, content, sync, ct);
        var ran = scripts.Count;
        foreach (var (name, content) in migrations)
        {
            var legacy = ApplicationSchema.MigrationsFolder + "/" + name;
            var key = schema.Name + "/" + legacy;
            var label = $"run-once script {dialect}/{legacy} of schema {schema.Name}";
            var hash = MigrationHash(content);
            if (await RecordedAsync(connection, dialect, table, applied, key, legacy, hash, sync, ct) is { } recorded) { Unchanged(label, table, recorded, hash); continue; }
            var statements = Statements(dialect, Text(content)).ToArray();
            if (await RunOnceAsync(connection, dialect, table, key, hash, label, async transaction => {
                    foreach (var statement in statements) await ExecuteAsync(connection, transaction, dialect, statement, sync, ct);
                }, sync, ct)) ran++;
        }
        return ran;
    }

    /// <summary>
    /// Stops the ensure when the database has run a run-once script of this schema that the build does not have and that sorts after
    /// the build's last one. Run-once scripts are numbered in the order they are written, so such a script came from another build of
    /// the application, usually a newer one, and that build's tables may not fit this build's statements. A recorded script that
    /// sorts before the build's last one is a script the application has since retired, and is passed over, as every recorded script
    /// is when the build has no run-once scripts to compare with.
    /// </summary>
    private static void FromThisBuild(ApplicationSchema schema, string dialect, IReadOnlyList<(string Name, byte[] Content)> migrations, Dictionary<string, string> applied)
    {
        if (migrations.Count == 0) return;
        var prefix = schema.Name + "/" + ApplicationSchema.MigrationsFolder + "/";
        var last = migrations[^1].Name;
        var later = applied.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Select(key => key[prefix.Length..])
            .Where(name => string.CompareOrdinal(name, last) > 0).Order(StringComparer.Ordinal).FirstOrDefault();
        if (later is null) return;
        throw new ApplicationSchemaException($"This database has run {dialect}/{ApplicationSchema.MigrationsFolder}/{later} of schema {schema.Name}, which this build does not have "
            + $"and which sorts after its last run-once script, {last}. Another build of the application, usually a newer one, changed this database, "
            + "so nothing was run against it. Install that build, or restore the database backup taken before it was installed.") { DatabaseFromAnotherBuild = true };
    }

    /// <summary>
    /// One script with its version row <paramref name="key"/> in one transaction, so a failed script leaves neither. The row the
    /// script had before rows carried the schema's name, its bare file name <paramref name="name"/>, goes with it.
    /// </summary>
    private static async Task RunAsync(DbConnection connection, string dialect, string table, string key, string name, byte[] content, bool sync, CancellationToken ct)
    {
        var transaction = sync ? connection.BeginTransaction() : await connection.BeginTransactionAsync(ct);
        try
        {
            foreach (var statement in Statements(dialect, Text(content)))
            {
                try { await ExecuteAsync(connection, transaction, dialect, statement, sync, ct); }
                catch (SqliteException error) when (error.Message.Contains("duplicate column name", StringComparison.OrdinalIgnoreCase) && AddColumn.IsMatch(statement)) { }
            }
            // Replaced rather than updated, because a row count is not reliable under SQL Server's NOCOUNT.
            await ExecuteAsync(connection, transaction, dialect, $"DELETE FROM {table} WHERE SCRIPT IN ({Marker(dialect, "script")}, {Marker(dialect, "legacy")})",
                sync, ct, ("script", key), ("legacy", name));
            await ExecuteAsync(connection, transaction, dialect,
                $"INSERT INTO {table} (SCRIPT, HASH, APPLIED_AT) VALUES ({Marker(dialect, "script")}, {Marker(dialect, "hash")}, {Marker(dialect, "at")})",
                sync, ct, ("script", key), ("hash", Convert.ToHexString(SHA256.HashData(content))), ("at", DateTime.UtcNow));
            if (sync) transaction.Commit(); else await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new ApplicationSchemaException($"The schema script {dialect}/{name} failed: {error.Message}", error);
        }
        finally
        {
            if (sync) transaction.Dispose(); else await transaction.DisposeAsync();
        }
    }

    private static string Text(byte[] content) => Encoding.UTF8.GetString(content).TrimStart('﻿');

    /// <summary>
    /// A run-once script's hash, as the version table records it: SHA-256 of its text with any byte order mark removed and CRLF line
    /// endings read as LF, so a checkout that converts line endings is the same script. A test or a release step can compare a
    /// script's bytes with the hash a database or a list of shipped scripts holds.
    /// </summary>
    public static string MigrationHash(byte[] content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text(content).Replace("\r\n", "\n"))));

    /// <summary>A run-once script that ran under one hash and now has another is not run again, and the ensure stops until someone decides.</summary>
    private static void Unchanged(string label, string table, string recorded, string hash)
    {
        if (!recorded.Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new ApplicationSchemaException($"The {label} has changed since it ran (recorded hash {recorded}, now {hash}). A script that ran once is not run again: "
                + $"restore it as it was and put the change in a new script, or, after checking the database by hand, delete its {table} row so it runs again.");
    }

    /// <summary>The hashes of what the version table records, by script.</summary>
    private static async Task<Dictionary<string, string>> AppliedAsync(DbConnection connection, string table, bool sync, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT SCRIPT, HASH FROM {table}";
        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = sync ? command.ExecuteReader() : await command.ExecuteReaderAsync(ct);
        while (sync ? reader.Read() : await reader.ReadAsync(ct)) applied[reader.GetString(0)] = reader.GetString(1);
        return applied;
    }

    /// <summary>
    /// The hash recorded for <paramref name="key"/>, or null when nothing has run under it. A row written before rows carried the schema's
    /// name, <paramref name="legacy"/>, with the same hash is renamed to <paramref name="key"/> and counts; one with another hash is left for
    /// the schema it belongs to and is returned, so the caller stops as for a changed script rather than run something that may have run.
    /// </summary>
    private static async Task<string?> RecordedAsync(DbConnection connection, string dialect, string table, Dictionary<string, string> applied,
        string key, string legacy, string hash, bool sync, CancellationToken ct)
    {
        if (applied.TryGetValue(key, out var recorded)) return recorded;
        if (!applied.TryGetValue(legacy, out var earlier)) return null;
        if (!earlier.Equals(hash, StringComparison.OrdinalIgnoreCase)) return earlier;
        // Another process may have renamed it first, which leaves this one renaming nothing.
        await ExecuteAsync(connection, null, dialect, $"UPDATE {table} SET SCRIPT = {Marker(dialect, "key")} WHERE SCRIPT = {Marker(dialect, "legacy")}",
            sync, ct, ("key", key), ("legacy", legacy));
        applied.Remove(legacy);
        applied[key] = earlier;
        return earlier;
    }

    /// <summary>
    /// Runs something once with its version row in one transaction. The row goes in first, so a second process starting at the same
    /// moment waits on it and then finds it, rather than running the work twice. Oracle commits around DDL, so there the row goes in last,
    /// as only a finished script may leave one. Returns false when another process had already recorded it.
    /// </summary>
    private static async Task<bool> RunOnceAsync(DbConnection connection, string dialect, string table, string key, string hash, string label,
        Func<DbTransaction, Task> work, bool sync, CancellationToken ct)
    {
        var rowFirst = dialect != "oracle";
        var transaction = sync ? connection.BeginTransaction() : await connection.BeginTransactionAsync(ct);
        try
        {
            if (rowFirst)
            {
                try { await RecordAsync(connection, transaction, dialect, table, key, hash, sync, ct); }
                catch (DbException) when (!ct.IsCancellationRequested)
                {
                    // Most likely another process recorded it while this one waited; its row decides.
                    if (sync) transaction.Rollback(); else await transaction.RollbackAsync(ct);
                    if ((await AppliedAsync(connection, table, sync, ct)).TryGetValue(key, out var recorded)) { Unchanged(label, table, recorded, hash); return false; }
                    throw;
                }
            }
            await work(transaction);
            if (!rowFirst) await RecordAsync(connection, transaction, dialect, table, key, hash, sync, ct);
            if (sync) transaction.Commit(); else await transaction.CommitAsync(ct);
            return true;
        }
        catch (Exception error) when (error is not (OperationCanceledException or ApplicationSchemaException))
        {
            throw new ApplicationSchemaException($"The {label} failed: {error.Message}", error);
        }
        finally
        {
            if (sync) transaction.Dispose(); else await transaction.DisposeAsync();
        }
    }

    private static Task<int> RecordAsync(DbConnection connection, DbTransaction transaction, string dialect, string table, string key, string hash, bool sync, CancellationToken ct)
        => ExecuteAsync(connection, transaction, dialect,
            $"INSERT INTO {table} (SCRIPT, HASH, APPLIED_AT) VALUES ({Marker(dialect, "script")}, {Marker(dialect, "hash")}, {Marker(dialect, "at")})",
            sync, ct, ("script", key), ("hash", hash), ("at", DateTime.UtcNow));

    /// <summary>
    /// A script as the provider can run it: SQL Server batches between lines that are exactly <c>GO</c>, SQLite one
    /// statement at a time, Oracle blocks between lines that are exactly <c>/</c> as SQL*Plus reads them, and PostgreSQL
    /// the whole file, which Npgsql sends as one batch.
    /// </summary>
    private static IEnumerable<string> Statements(string dialect, string script) => dialect switch {
        "sqlserver" => Batches(script, "GO"),
        "oracle" => Batches(script, "/"),
        "sqlite" => SqliteStatements(script),
        _ => string.IsNullOrWhiteSpace(script) ? [] : [script],
    };

    private static IEnumerable<string> Batches(string script, string separator)
    {
        var batches = new List<StringBuilder> { new() };
        foreach (var line in script.Split('\n'))
            if (line.Trim().Equals(separator, StringComparison.OrdinalIgnoreCase)) batches.Add(new());
            else batches[^1].Append(line).Append('\n');
        return batches.Select(batch => batch.ToString()).Where(batch => !string.IsNullOrWhiteSpace(batch));
    }

    /// <summary>
    /// SQLite's own test for a complete statement splits the script, so semicolons in strings, comments and trigger
    /// bodies stay where they are; each statement runs alone so a column that is already there skips only its own.
    /// </summary>
    private static IEnumerable<string> SqliteStatements(string script)
    {
        SQLitePCL.Batteries_V2.Init();
        var start = 0;
        for (var end = script.IndexOf(';'); end >= 0; end = script.IndexOf(';', end + 1))
        {
            if (SQLitePCL.raw.sqlite3_complete(script[start..(end + 1)]) == 0) continue;
            yield return script[start..(end + 1)];
            start = end + 1;
        }
        if (!string.IsNullOrWhiteSpace(script[start..])) yield return script[start..];
    }

    /// <summary>The version table's creation; <paramref name="table"/> is a checked identifier (<see cref="ApplicationSchema.RecordIn"/>).</summary>
    private static string VersionTable(string dialect, string table) => dialect switch {
        "sqlite" => $"CREATE TABLE IF NOT EXISTS {table} (SCRIPT TEXT NOT NULL PRIMARY KEY, HASH TEXT NOT NULL, APPLIED_AT TEXT NOT NULL)",
        "sqlserver" => $"IF OBJECT_ID(N'{table}', N'U') IS NULL CREATE TABLE {table} (SCRIPT nvarchar(400) NOT NULL PRIMARY KEY, HASH nvarchar(64) NOT NULL, APPLIED_AT datetime2 NOT NULL)",
        "postgresql" => $"CREATE TABLE IF NOT EXISTS {table} (SCRIPT varchar(400) NOT NULL PRIMARY KEY, HASH varchar(64) NOT NULL, APPLIED_AT timestamptz NOT NULL)",
        // ORA-00955: the name is already used, which is the table this creates.
        _ => $"BEGIN EXECUTE IMMEDIATE 'CREATE TABLE {table} (SCRIPT VARCHAR2(400) NOT NULL PRIMARY KEY, HASH VARCHAR2(64) NOT NULL, APPLIED_AT TIMESTAMP NOT NULL)'; "
            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;",
    };

    private static string Marker(string dialect, string name) => (dialect == "oracle" ? ":" : "@") + name;

    /// <summary>Runs one statement; Oracle binds by position, so parameters are given in the order the text uses them.</summary>
    private static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction? transaction, string dialect, string text, bool sync, CancellationToken ct,
        params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = dialect == "oracle" ? name : "@" + name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return sync ? command.ExecuteNonQuery() : await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// A schema script or step that failed, or a run-once script that changed after it ran. It is a <see cref="DbException"/>, so the
/// data source engine answers as it does for a database it cannot open, and the next open tries the schema again.
/// </summary>
public sealed class ApplicationSchemaException(string message, Exception? inner = null) : DbException(message, inner)
{
    /// <summary>
    /// True when the ensure stopped because the database has run a run-once script that this build does not have and that sorts after
    /// its last one: another build of the application, usually a newer one, changed the database, and nothing was run against it.
    /// </summary>
    public bool DatabaseFromAnotherBuild { get; init; }

    internal bool UpgradeFailed { get; init; }
}
