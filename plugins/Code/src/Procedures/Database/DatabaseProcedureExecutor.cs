using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Databases;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace AurorisNet.AppBlocks.Procedures;

internal sealed partial record ProcedureParameter
{
    public string? StoreType { get; init; }
    public int Ordinal { get; init; }
    public bool IsCursor { get; init; }
}

internal sealed class DatabaseProcedureExecutor
{
    private readonly IApplicationConnectionFactory connections;
    private readonly int timeout;
    private readonly ProcedureValidator? validator;
    private readonly IDataProtector replacementProtector;
    public DatabaseProcedureExecutor(IApplicationConnectionFactory connections, IConfiguration configuration, ProcedureValidator? validator = null,
        IDataProtectionProvider? protection = null)
    {
        this.connections = connections;
        this.validator = validator;
        replacementProtector = (protection ?? new EphemeralDataProtectionProvider()).CreateProtector("AppBlocks.Procedures.PostgresReplacement.v1");
        timeout = configuration.GetValue<int?>("AppBlocks:Procedures:CommandTimeoutSeconds") ?? 30;
    }

    private static string ConnectionName(ProcedureDefinition entry) => entry.Connection ?? "AppBlocksDb";
    private DatabaseDialect Dialect(string name)
    {
        var d = connections.Dialect(name);
        if (d == DatabaseDialect.Sqlite) throw new InvalidOperationException("SQLite has no stored procedures. Use a C# procedure.");
        return d;
    }
    private static SqlDialect Sql(DatabaseDialect d) => SqlDialect.For(d) ?? throw new InvalidOperationException("Unsupported database.");
    private static DatabaseDialect FromEntry(ProcedureDefinition entry) => DatabaseKinds.FromProvider(entry.Dialect!);
    private static DatabaseRoutine Single(IReadOnlyList<DatabaseRoutine> rows) => rows.Count == 1 ? rows[0] :
        throw new InvalidOperationException("Overloaded or ambiguous routines are not supported.");

    internal async Task<int> NameLimitAsync(string connection, CancellationToken ct)
    {
        var d = Dialect(connection);
        if (d == DatabaseDialect.Oracle11g) return 30;
        if (d != DatabaseDialect.Oracle) return 63;
        using var c = connections.CreateConnection(connection);
        await c.OpenAsync(ct);
        return await OracleNameLimit(c, ct);
    }

    private async Task<int> OracleNameLimit(DbConnection c, CancellationToken ct)
    {
        try
        {
            using var cmd = DatabaseProcedureCatalog.Command(c, null, "SELECT value FROM v$parameter WHERE name='compatible'", timeout);
            var value = (await cmd.ExecuteScalarAsync(ct))?.ToString();
            var majorMinor = string.Join(".", (value ?? "").Split('.').Take(2));
            if (Version.TryParse(majorMinor, out var version) && version >= new Version(12, 2)) return 63;
        }
        catch (DbException) { /* Without access to compatibility, use Oracle's legacy limit. */ }
        return 30;
    }

    private static ProcedureDefinition Apply(ProcedureDefinition entry, DatabaseRoutine r, DatabaseDialect d)
        => entry with {
            Schema = r.Schema, ObjectName = r.Name, ObjectKind = r.Kind, Dialect = d.ProviderName(),
            IdentityArguments = r.Identity, Parameters = r.Parameters, Columns = r.Columns, DeployedSource = r.Source,
            CatalogSha256 = r.Hash
        };

    internal async Task<ProcedureDefinition?> InspectAsync(ProcedureDefinition entry, CancellationToken ct)
    {
        if (entry.ObjectName is null || entry.Schema is null) return null;
        var observed = await ObserveAsync(entry, ct);
        if (observed.IsInvalid) throw new InvalidOperationException($"Routine {observed.Schema}.{observed.ObjectName} is invalid.");
        return observed.Routine;
    }

    internal async Task<DatabaseProcedureObservation> ObserveAsync(ProcedureDefinition entry, CancellationToken ct)
    {
        var name = ConnectionName(entry);
        var d = Dialect(name);
        if (entry.Dialect is not null && entry.Dialect != d.ProviderName())
            throw new InvalidOperationException("The connection's database dialect has changed.");
        using var c = connections.CreateConnection(name);
        var connectionRevision = ProcedureStore.Hash(c.ConnectionString);
        await c.OpenAsync(ct);
        var header = entry.ObjectName is null && entry.PendingSource is { } pending ? RoutineSql.Parse(pending, d) : null;
        if (header is not null)
            CheckHeader(entry, header);
        var schema = entry.Schema ?? header?.Schema ?? await DatabaseProcedureCatalog.DefaultSchema(c, d, timeout, ct);
        var objectName = entry.ObjectName ?? header?.Name ?? entry.Name;
        var routine = await ReadTargetAsync(c, null, d, schema, objectName, ct);
        if (routine is not null && (entry.ObjectKind is not null && entry.ObjectKind != routine.Kind ||
            d == DatabaseDialect.Postgres && entry.IdentityArguments is not null && entry.IdentityArguments != routine.Identity))
            throw new InvalidOperationException("The registered routine identity has changed.");
        return DescribeTarget(entry, c, d, connectionRevision, schema, objectName, routine);
    }

    internal async Task RequireCurrentAsync(ProcedureDefinition entry, CancellationToken ct)
    {
        try
        {
            var observed = await ObserveAsync(entry, ct);
            if (observed.Routine is not null && observed.CatalogSha256 == entry.CatalogSha256) return;
        }
        catch (InvalidOperationException) { }
        throw new ProcedureConflictException("The routine changed in the database. Import or overwrite it before renaming.");
    }

    private async Task<DatabaseRoutine?> ReadTargetAsync(DbConnection c, DbTransaction? tx, DatabaseDialect d, string schema,
        string objectName, CancellationToken ct)
    {
        var rows = await DatabaseProcedureCatalog.Read(c, tx, d, schema, objectName, timeout, ct, includeInvalidOracle: true);
        return rows.Count == 0 ? null : Single(rows);
    }

    private static DatabaseProcedureObservation DescribeTarget(ProcedureDefinition entry, DbConnection c, DatabaseDialect d,
        string connectionRevision, string schema, string objectName, DatabaseRoutine? routine)
    {
        schema = routine?.Schema ?? schema;
        objectName = routine?.Name ?? objectName;
        var connection = ConnectionName(entry);
        var dialect = d.ProviderName();
        var revision = ProcedureStore.Hash(JsonSerializer.Serialize(new {
            Connection = connection.ToUpperInvariant(), Dialect = dialect, c.DataSource, c.Database, connectionRevision,
            Schema = schema, ObjectName = objectName, Kind = routine?.Kind, Identity = routine?.Identity,
            ObjectId = routine?.ObjectId, Hash = routine?.Hash, Valid = routine?.Valid,
            Parameters = routine?.Parameters, Columns = routine?.Columns,
        }));
        return new(connection, dialect, c.Database, schema, objectName, routine?.Kind, routine?.Identity,
            routine?.Hash, routine is { Valid: false }, routine is { Valid: true } ? Apply(entry, routine, d) : null, revision);
    }

    internal async Task<IReadOnlyList<ProcedureDefinition>> ListAsync(string connection, CancellationToken ct)
    {
        var d = Dialect(connection);
        using var c = connections.CreateConnection(connection);
        await c.OpenAsync(ct);
        var rows = await DatabaseProcedureCatalog.Read(c, null, d, null, null, timeout, ct, skipUnreadable: true);
        return rows.GroupBy(r => (r.Schema, r.Name)).Where(g => g.Count() == 1)
            .Select(g => {
                var r = g.Single();
                return Apply(new ProcedureDefinition { Name = r.Name, Location = ProcedureLocation.Database, Connection = connection }, r, d);
            }).ToArray();
    }

    internal async Task<ProcedureDefinition> DeployAsync(ProcedureDefinition proposed, string sql, ProcedureDefinition? previous,
        bool overwrite, CancellationToken ct, DatabaseProcedureObservation? expectedTarget = null, string? replacementToken = null,
        ProcedureDefinition? renameSource = null)
    {
        var connection = ConnectionName(proposed);
        var d = Dialect(connection);
        if (previous?.Dialect is not null && (previous.Dialect != d.ProviderName() ||
            !ConnectionName(previous).Equals(connection, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A deployed routine cannot be retargeted to another connection.");
        var dialect = Sql(d);
        var h = RoutineSql.Parse(sql, d);
        CheckHeader(proposed, h);
        using var c = connections.CreateConnection(connection);
        var connectionRevision = ProcedureStore.Hash(c.ConnectionString);
        await c.OpenAsync(ct);
        if (d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g)
        {
            var limit = d == DatabaseDialect.Oracle11g ? 30 : await OracleNameLimit(c, ct);
            if (proposed.Name.Length > limit) throw new ArgumentException($"Oracle routine names are limited to {limit} characters.");
        }
        var proposedSchema = string.IsNullOrWhiteSpace(proposed.Schema) ? null : proposed.Schema.Trim();
        var comparer = d == DatabaseDialect.SqlServer ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var schema = previous?.Schema ?? proposedSchema ?? h.Schema ?? await DatabaseProcedureCatalog.DefaultSchema(c, d, timeout, ct);
        if (proposedSchema is not null && !comparer.Equals(schema, proposedSchema) ||
            h.Schema is not null && !comparer.Equals(schema, h.Schema))
            throw new ArgumentException("The routine schema does not match the selected schema.");
        var objectName = previous?.ObjectName ?? proposed.ObjectName ?? h.Name;
        if (!comparer.Equals(objectName, h.Name))
            throw new ArgumentException("The routine identity cannot be changed by editing its source.");
        var oracle = d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        using var tx = oracle ? null : await c.BeginTransactionAsync(ct);
        try
        {
            if (renameSource is not null)
                await CheckRenameSourceAsync(c, tx, d, connection, renameSource, ct);
            DatabaseRoutine? old;
            try { old = await ReadTargetAsync(c, tx, d, schema, objectName, ct); }
            catch (InvalidOperationException) when (overwrite) { throw TargetChanged(); }
            var target = DescribeTarget(proposed, c, d, connectionRevision, schema, objectName, old);
            if (overwrite && (expectedTarget is null || target.Revision != expectedTarget.Revision))
                throw TargetChanged();
            if (old is not null)
            {
                if (old.Kind != h.Kind) throw new InvalidOperationException("The existing object has a different kind.");
                if (previous?.CatalogSha256 is null && !overwrite) throw new InvalidOperationException("An unmanaged routine already exists. Import or overwrite it.");
                if ((!old.Valid || previous?.CatalogSha256 != old.Hash) && !overwrite)
                    throw new InvalidOperationException("The routine changed in the database. Import or overwrite it.");
                if (previous?.IdentityArguments is not null && previous.IdentityArguments != old.Identity)
                    throw new InvalidOperationException("The routine signature changed in the database.");
                schema = old.Schema; objectName = old.Name;
            }
            else if (previous?.CatalogSha256 is not null && !overwrite)
                throw new InvalidOperationException("The registered routine is missing. Deploy again explicitly.");
            var ddl = RoutineSql.Emit(h, dialect, schema, objectName, d);
            if (d == DatabaseDialect.Postgres && old is not null)
                await ReplacePostgres(c, tx!, dialect, old, target, h, sql, ddl, replacementToken, ct);
            else
            {
                if (replacementToken is not null) throw TargetChanged();
                try { await ExecuteCommand(c, tx, ddl, ct); }
                catch when (oracle)
                {
                    // Oracle may commit an invalid object even when the provider reports compilation failure.
                    await OracleErrors(c, schema, objectName, h.Kind, ct);
                    throw;
                }
            }
            if (oracle) await OracleErrors(c, schema, objectName, h.Kind, ct);
            var read = Single(await DatabaseProcedureCatalog.Read(c, tx, d, schema, objectName, timeout, ct));
            var result = Apply(proposed, read, d) with { DeployedSource = sql, PendingSource = null };
            if (validator is not null) result = validator.Validate(result);
            if (tx is not null) await tx.CommitAsync(ct);
            return result;
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private static ProcedureConflictException TargetChanged() =>
        new("The target changed since preview. Refresh before deploying.");

    private static void CheckHeader(ProcedureDefinition entry, RoutineSql.Header header)
    {
        if (!header.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The routine name must match the procedure name.");
    }

    private async Task CheckRenameSourceAsync(DbConnection c, DbTransaction? tx, DatabaseDialect d, string connection,
        ProcedureDefinition original, CancellationToken ct)
    {
        DatabaseRoutine? current = null;
        if (d.ProviderName() == original.Dialect && original.Schema is not null && original.ObjectName is not null &&
            connection.Equals(ConnectionName(original), StringComparison.OrdinalIgnoreCase))
            current = await ReadTargetAsync(c, tx, d, original.Schema, original.ObjectName, ct);
        if (current is not { Valid: true } || current.Kind != original.ObjectKind ||
            current.Identity != original.IdentityArguments || current.Hash != original.CatalogSha256)
            throw new ProcedureConflictException("The routine changed in the database. Import or overwrite it before renaming.");
    }

    private sealed record PostgresGrant(string Grantee, bool IsPublic, bool Grantable);
    private sealed record PostgresRoutineAccess(string Owner, string? Result, IReadOnlyList<PostgresGrant> Grants);

    private async Task ReplacePostgres(DbConnection c, DbTransaction tx, SqlDialect dialect, DatabaseRoutine old,
        DatabaseProcedureObservation target, RoutineSql.Header header, string source, string ddl, string? confirmation,
        CancellationToken ct)
    {
        const string probe = "appblocks_replace";
        await tx.SaveAsync(probe, ct);
        string proposedSignature;
        try
        {
            await ExecuteCommand(c, tx, ddl, ct);
            var routines = await ReadTargetCandidates(c, tx, old, ct);
            if (routines.Count == 1 && routines[0].Id == old.ObjectId)
            {
                if (confirmation is not null) throw TargetChanged();
                return;
            }
            if (routines.Count != 2 || !routines.Any(r => r.Id == old.ObjectId))
                throw TargetChanged();
            var candidate = routines.Single(r => r.Id != old.ObjectId);
            if (!candidate.Supported)
                throw new InvalidOperationException("Functions must return a set of rows.");
            proposedSignature = PostgresSignature(candidate.Arguments, candidate.Result);
        }
        catch (DbException ex) when (Property(ex, "SqlState") as string == "42P13")
        {
            // The server recognized the existing signature but rejected an in-place change.
            proposedSignature = RoutineSql.PostgresDeclaration(header);
        }
        await tx.RollbackAsync(probe, ct);

        var current = await ReadTargetAsync(c, tx, DatabaseDialect.Postgres, old.Schema, old.Name, ct);
        if (current is null || current.ObjectId != old.ObjectId || current.Kind != old.Kind ||
            current.Identity != old.Identity || current.Hash != old.Hash ||
            !current.Parameters.SequenceEqual(old.Parameters) || !current.Columns.SequenceEqual(old.Columns))
            throw TargetChanged();
        var original = await ReadPostgresAccess(c, tx, old.ObjectId, ct);
        var database = $"{target.Connection} / {target.Database}";
        var name = dialect.Quote(new TableName(old.Schema, old.Name));
        var currentIdentity = $"{database} · {old.Kind} {name}{PostgresSignature(old.Identity, original.Result)}";
        var proposedIdentity = $"{database} · {header.Kind} {name}{proposedSignature}";
        using var session = DatabaseProcedureCatalog.Command(c, tx, """
            SELECT json_build_array(inet_server_addr(), inet_server_port(), current_user, current_setting('search_path'))::text
            """, timeout);
        var sessionIdentity = (string?)await session.ExecuteScalarAsync(ct);
        var replacementRevision = ProcedureStore.Hash(JsonSerializer.Serialize(new {
            target.Revision, source, ddl, proposedIdentity, original, sessionIdentity,
        }));
        if (!ConfirmedReplacement(confirmation, replacementRevision))
            throw new PostgresReplacementRequiredException(new(replacementProtector.Protect(replacementRevision), currentIdentity, proposedIdentity));

        var kind = old.Kind;
        await ExecuteCommand(c, tx, $"DROP {kind} {name}({old.Identity})", ct);
        await ExecuteCommand(c, tx, RoutineSql.Emit(header, dialect, old.Schema, old.Name, DatabaseDialect.Postgres, replace: false), ct);
        var fresh = Single(await DatabaseProcedureCatalog.Read(c, tx, DatabaseDialect.Postgres, old.Schema, old.Name, timeout, ct));
        var freshTarget = $"{name}({fresh.Identity})";
        var defaults = await ReadPostgresAccess(c, tx, fresh.ObjectId, ct);
        string Grantee(PostgresGrant grant) => grant.IsPublic ? "PUBLIC" : dialect.Quote(grant.Grantee);
        foreach (var grant in defaults.Grants.Where(g => g.IsPublic || g.Grantee != defaults.Owner))
            await ExecuteCommand(c, tx, $"REVOKE ALL ON {kind} {freshTarget} FROM {Grantee(grant)}", ct);
        if (defaults.Owner != original.Owner)
            await ExecuteCommand(c, tx, $"ALTER {kind} {freshTarget} OWNER TO {dialect.Quote(original.Owner)}", ct);

        var ownerHasExecute = original.Grants.Any(g => !g.IsPublic && g.Grantee == original.Owner);
        if (!ownerHasExecute)
            await ExecuteCommand(c, tx, $"REVOKE EXECUTE ON {kind} {freshTarget} FROM {dialect.Quote(original.Owner)}", ct);
        foreach (var grant in original.Grants.Where(g => g.IsPublic || g.Grantee != original.Owner || g.Grantable))
            await ExecuteCommand(c, tx, $"GRANT EXECUTE ON {kind} {freshTarget} TO {Grantee(grant)}{(grant.Grantable ? " WITH GRANT OPTION" : "")}", ct);
        var actual = await ReadPostgresAccess(c, tx, fresh.ObjectId, ct);
        if (actual.Owner != original.Owner || !actual.Grants.SequenceEqual(original.Grants))
            throw new InvalidOperationException("PostgreSQL could not preserve the routine owner and execute grants.");
    }

    private bool ConfirmedReplacement(string? confirmation, string revision)
    {
        if (confirmation is null) return false;
        try { return replacementProtector.Unprotect(confirmation) == revision; }
        catch (CryptographicException) { return false; }
    }

    private static string PostgresSignature(string? arguments, string? result) =>
        $"({arguments})" + (result is null ? "" : $" RETURNS {result}");

    private async Task<List<(string Id, string Arguments, string? Result, bool Supported)>> ReadTargetCandidates(
        DbConnection c, DbTransaction tx, DatabaseRoutine old, CancellationToken ct)
    {
        using var cmd = DatabaseProcedureCatalog.Command(c, tx, """
            SELECT p.oid::text, pg_get_function_identity_arguments(p.oid), pg_get_function_result(p.oid),
                (p.prokind = 'p' OR (p.prokind = 'f' AND p.proretset))
            FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            WHERE n.nspname=@schema AND p.proname=@name
            """, timeout);
        DatabaseProcedureCatalog.Bind(cmd, "schema", old.Schema);
        DatabaseProcedureCatalog.Bind(cmd, "name", old.Name);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var candidates = new List<(string, string, string?, bool)>();
        while (await reader.ReadAsync(ct))
            candidates.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetBoolean(3)));
        return candidates;
    }

    private async Task<PostgresRoutineAccess> ReadPostgresAccess(DbConnection c, DbTransaction tx, string id, CancellationToken ct)
    {
        // Grants from other grantors may have dependent grant chains that cannot be reproduced here.
        string owner;
        string? result;
        var grants = new List<PostgresGrant>();
        using (var cmd = DatabaseProcedureCatalog.Command(c, tx, """
            SELECT pg_get_userbyid(p.proowner), pg_get_function_result(p.oid), pg_get_userbyid(a.grantor),
                CASE WHEN a.grantee=0 THEN '' ELSE pg_get_userbyid(a.grantee)::text END, a.grantee=0, a.is_grantable
            FROM pg_proc p
            LEFT JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f',p.proowner))) a ON a.privilege_type='EXECUTE'
            WHERE p.oid=CAST(@oid AS oid)
            ORDER BY a.grantee, a.grantor
            """, timeout))
        {
            DatabaseProcedureCatalog.Bind(cmd, "oid", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("The old routine identity cannot be resolved.");
            owner = r.GetString(0);
            result = r.IsDBNull(1) ? null : r.GetString(1);
            do
            {
                if (r.IsDBNull(2)) continue;
                if (r.GetString(2) != owner) throw new InvalidOperationException("Cannot preserve grants issued by another grantor.");
                grants.Add(new(r.GetString(3), r.GetBoolean(4), r.GetBoolean(5)));
            } while (await r.ReadAsync(ct));
        }
        return new(owner, result, grants);
    }

    private async Task OracleErrors(DbConnection c, string schema, string name, string kind, CancellationToken ct)
    {
        using var cmd = DatabaseProcedureCatalog.Command(c, null, """
            SELECT line, position, text FROM all_errors
            WHERE owner=:owner AND name=:name AND type=:kind AND attribute='ERROR' ORDER BY sequence
            """, timeout);
        DatabaseProcedureCatalog.Bind(cmd, "owner", schema); DatabaseProcedureCatalog.Bind(cmd, "name", name);
        DatabaseProcedureCatalog.Bind(cmd, "kind", kind);
        var errors = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) errors.Add($"Line {r.GetValue(0)}, column {r.GetValue(1)}: {r.GetString(2).Trim()}");
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
    }

    private async Task ExecuteCommand(DbConnection c, DbTransaction? tx, string sql, CancellationToken ct)
    {
        using var cmd = DatabaseProcedureCatalog.Command(c, tx, sql, timeout);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task DeleteAsync(ProcedureDefinition entry, CancellationToken ct)
    {
        var name = ConnectionName(entry);
        var d = Dialect(name);
        if (entry.Dialect != d.ProviderName() || entry.Schema is null || entry.ObjectName is null)
            throw new InvalidOperationException("The registered routine identity is unavailable.");
        using var c = connections.CreateConnection(name);
        await c.OpenAsync(ct);
        using var tx = d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g ? null : await c.BeginTransactionAsync(ct);
        var r = Single(await DatabaseProcedureCatalog.Read(c, tx, d, entry.Schema, entry.ObjectName, timeout, ct));
        if (r.Kind != entry.ObjectKind || r.Identity != entry.IdentityArguments || r.Hash != entry.CatalogSha256)
            throw new InvalidOperationException("The routine changed. Import or overwrite it before deleting.");
        var target = Sql(d).Quote(new TableName(r.Schema, r.Name));
        if (d == DatabaseDialect.Postgres) target += "(" + r.Identity + ")";
        await ExecuteCommand(c, tx, $"DROP {r.Kind} {target}", ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    internal static string Rename(ProcedureDefinition entry, string name)
    {
        var d = FromEntry(entry);
        var h = RoutineSql.Parse(entry.DeployedSource ?? throw new InvalidOperationException("No deployed source."), d);
        var actual = d switch { DatabaseDialect.Postgres => name.ToLowerInvariant(),
            DatabaseDialect.Oracle or DatabaseDialect.Oracle11g => name.ToUpperInvariant(), _ => name };
        return RoutineSql.Emit(h, Sql(d), entry.Schema ?? throw new InvalidOperationException("No schema."), actual, d);
    }

    internal string FunctionSql(ProcedureDefinition entry, IReadOnlyDictionary<string, string> markers)
    {
        var d = FromEntry(entry);
        var dialect = Sql(d);
        if (entry.ObjectKind != "FUNCTION" || entry.Schema is null || entry.ObjectName is null)
            throw new InvalidOperationException("A verified table-returning function is required.");
        var args = new List<string>();
        foreach (var p in entry.Parameters.OrderBy(p => p.Ordinal).Where(p => p.Direction != ProcedureDirection.Out))
        {
            var marker = markers.FirstOrDefault(m => m.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Value;
            if (marker is null)
            {
                if (!p.HasDefault) throw new ArgumentException($"Missing input {p.Name}.");
                if (d == DatabaseDialect.SqlServer) args.Add("DEFAULT");
                continue;
            }
            args.Add(d == DatabaseDialect.SqlServer ? marker : dialect.Quote(p.Name) + " => " + marker);
        }
        var call = dialect.Quote(new TableName(entry.Schema, entry.ObjectName)) + "(" + string.Join(", ", args) + ")";
        return d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g ? "SELECT * FROM TABLE(" + call + ")" : "SELECT * FROM " + call;
    }

    private static object? Property(Exception ex, string name) => ex.GetType().GetProperty(name)?.GetValue(ex);

    internal async Task<ProcedureResult> ExecuteAsync(ProcedureDefinition entry, IReadOnlyDictionary<string, object?> arguments,
        DbConnection? connection, DbTransaction? transaction, int limit, CancellationToken ct)
    {
        var d = FromEntry(entry);
        var owned = connection is null;
        var c = connection ?? connections.CreateConnection(ConnectionName(entry));
        try
        {
            if (owned) await c.OpenAsync(ct);
            var dialect = Sql(d);
            if (entry.Schema is null || entry.ObjectName is null) throw new InvalidOperationException("The routine has no verified identity.");
            using var cmd = DatabaseProcedureCatalog.Command(c, transaction, "", timeout);
            dialect.ConfigureCommand(cmd);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var output = new List<(string Name, DbParameter Parameter, bool Cursor)>();
            var function = entry.ObjectKind == "FUNCTION";
            foreach (var p in entry.Parameters.OrderBy(p => p.Ordinal))
            {
                var supplied = arguments.FirstOrDefault(a => a.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
                var hasValue = supplied.Key is not null;
                if (p.Direction == ProcedureDirection.In && !hasValue)
                {
                    if (!p.HasDefault) throw new ArgumentException($"Missing input {p.Name}.");
                    continue;
                }
                if (function && p.Direction == ProcedureDirection.Out) continue;
                if (d == DatabaseDialect.Postgres && !function && p.Direction == ProcedureDirection.Out) continue;
                var param = cmd.CreateParameter();
                var markerName = function || d == DatabaseDialect.Postgres ? "p" + p.Ordinal.ToString(CultureInfo.InvariantCulture) : p.Name;
                param.ParameterName = markerName;
                SetType(param, p.StoreType ?? p.Kind, d, p.IsCursor);
                if (!function && d != DatabaseDialect.Postgres && p.Direction != ProcedureDirection.In)
                {
                    param.Direction = p.Direction == ProcedureDirection.InOut && hasValue ? ParameterDirection.InputOutput : ParameterDirection.Output;
                    output.Add((p.Name, param, p.IsCursor));
                }
                try { param.Value = hasValue ? ConvertValue(supplied.Value, p.StoreType ?? p.Kind) ?? DBNull.Value : DBNull.Value; }
                catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
                { throw new ProcedureBindingException(p.Name, $"Enter a valid value for {p.Name}."); }
                cmd.Parameters.Add(param);
                values[p.Name] = dialect.Marker(markerName);
            }
            if (function) cmd.CommandText = FunctionSql(entry, values);
            else if (d == DatabaseDialect.Postgres)
            {
                var args = new List<string>();
                foreach (var p in entry.Parameters.OrderBy(p => p.Ordinal))
                {
                    if (p.Direction == ProcedureDirection.Out) args.Add(dialect.Quote(p.Name) + " => NULL");
                    else if (values.TryGetValue(p.Name, out var marker)) args.Add(dialect.Quote(p.Name) + " => " + marker);
                }
                cmd.CommandText = "CALL " + dialect.Quote(new TableName(entry.Schema, entry.ObjectName)) + "(" + string.Join(", ", args) + ")";
            }
            else
            {
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.CommandText = dialect.Quote(new TableName(entry.Schema, entry.ObjectName));
            }
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var hasRows = false;
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                do
                {
                    if (reader.FieldCount <= 0) continue;
                    if (d == DatabaseDialect.Postgres && !function)
                    {
                        if (await reader.ReadAsync(ct))
                            for (var i = 0; i < reader.FieldCount; i++) outputs[reader.GetName(i)] = ReadValue(reader, i);
                        continue;
                    }
                    // A procedure may produce several results. Consume the first tabular result.
                    if (hasRows) continue;
                    hasRows = true;
                    while (await reader.ReadAsync(ct))
                    {
                        if (rows.Count >= limit) throw new ProcedureLimitException();
                        rows.Add(ReadRow(reader));
                    }
                } while (await reader.NextResultAsync(ct));
            }
            foreach (var (name, p, cursor) in output)
            {
                if (cursor && p.Value is not null && p.Value != DBNull.Value)
                {
                    var getReader = p.Value.GetType().GetMethod("GetDataReader", Type.EmptyTypes);
                    if (getReader?.Invoke(p.Value, null) is DbDataReader cursorReader)
                    {
                        await using (cursorReader)
                        {
                            if (!hasRows)
                            {
                                hasRows = true;
                                while (await cursorReader.ReadAsync(ct))
                                {
                                    if (rows.Count >= limit) throw new ProcedureLimitException();
                                    rows.Add(ReadRow(cursorReader));
                                }
                            }
                        }
                    }
                    else if (!hasRows) throw new InvalidOperationException("The provider did not return a readable cursor.");
                }
                else if (!cursor) outputs[name] = Normalize(p.Value);
            }
            return new ProcedureResult(rows, outputs, hasRows);
        }
        catch (DbException ex)
        {
            if (Refusal(ex, d) is { } message) throw new ProcedureRefusal(message);
            throw;
        }
        finally { if (owned) await c.DisposeAsync(); }
    }

    private static IReadOnlyDictionary<string, object?> ReadRow(DbDataReader reader)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            if (!row.TryAdd(reader.GetName(i), ReadValue(reader, i)))
                throw new InvalidOperationException("The routine returned duplicate column names.");
        return row;
    }

    private static object? ReadValue(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i)) return null;
        var value = Normalize(reader.GetValue(i));
        // Providers often return native JSON columns as strings. The declared
        // database type distinguishes them from SQL Server FOR JSON text.
        var type = reader.GetDataTypeName(i);
        if (type.Equals("json", StringComparison.OrdinalIgnoreCase) || type.Equals("jsonb", StringComparison.OrdinalIgnoreCase))
        {
            if (value is System.Text.Json.JsonDocument document) return document.RootElement.Clone();
            if (value is System.Text.Json.JsonElement element) return element.Clone();
            if (value is string json)
            {
                using var parsed = System.Text.Json.JsonDocument.Parse(json);
                return parsed.RootElement.Clone();
            }
        }
        return value;
    }
    private static object? Normalize(object? value)
    {
        if (value is null or DBNull) return null;
        var t = value.GetType();
        if (t.Namespace?.StartsWith("Oracle.ManagedDataAccess.Types", StringComparison.Ordinal) == true)
        {
            if (t.GetProperty("IsNull")?.GetValue(value) is true) return null;
            return t.GetProperty("Value")?.GetValue(value) ?? value.ToString();
        }
        return value;
    }

    /// <summary>
    /// How a decimal is written in a request: a sign, digits and a decimal point, with white space around it. No thousands
    /// separator, so 3,5 and 1,000 are refused instead of read as 35 and 1000.
    /// </summary>
    private const NumberStyles DecimalText = NumberStyles.Number & ~NumberStyles.AllowThousands;

    internal static object? ConvertValue(object? value, string type)
    {
        if (value is null or DBNull) return null;
        var t = type.ToLowerInvariant().Split('(')[0].Trim();
        if (value is System.Text.Json.JsonElement json)
            value = json.ValueKind == System.Text.Json.JsonValueKind.String ? json.GetString() : json.GetRawText();
        if (value is not string s)
        {
            if (value is DateOnly dateOnly) return dateOnly.ToDateTime(TimeOnly.MinValue);
            if (value is TimeOnly timeOnly) return timeOnly.ToTimeSpan();
            if (value is decimal number && decimal.Truncate(number) != number &&
                t is "int" or "integer" or "int4" or "smallint" or "int2" or "bigint" or "int8" or "tinyint")
                throw new FormatException("Enter a whole number.");
            if (t is "int" or "integer" or "int4") return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (t is "smallint" or "int2") return Convert.ToInt16(value, CultureInfo.InvariantCulture);
            if (t is "bigint" or "int8") return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            if (t == "tinyint") return Convert.ToByte(value, CultureInfo.InvariantCulture);
            // A floating-point number converts to the decimal of its exact binary value, so the digits it keeps are read instead.
            if (t is "numeric" or "decimal" or "number" or "money" or "smallmoney")
                return value is double or float ? decimal.Parse(((IFormattable)value).ToString(value is float ? "G7" : "G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)
                    : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (t is "real" or "float4" or "binary_float") return Convert.ToSingle(value, CultureInfo.InvariantCulture);
            if (t is "float" or "float8" or "double precision" or "binary_double") return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (t is "bit" or "boolean" or "bool")
                return value is bool flag ? flag : value is decimal bit ? bit == 1m ? true : bit == 0m ? false : throw new FormatException("Enter true or false.")
                    : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
            return value;
        }
        return t switch {
            "int" or "integer" or "int4" => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            "smallint" or "int2" => short.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            "bigint" or "int8" => long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            "tinyint" => byte.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            "numeric" or "decimal" or "number" or "money" or "smallmoney"
                => decimal.Parse(s, DecimalText, CultureInfo.InvariantCulture),
            "real" or "float4" or "binary_float"
                => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture),
            "float" or "float8" or "double precision" or "binary_double"
                => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture),
            "bit" or "boolean" or "bool" => s == "1" ? true : s == "0" ? false : bool.Parse(s),
            "uuid" or "uniqueidentifier" => Guid.Parse(s),
            "date" or "datetime" or "datetime2" or "smalldatetime" or "timestamp" or "timestamp without time zone"
                => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            "datetimeoffset" or "timestamp with time zone" or "timestamptz"
                => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            "time" or "time without time zone"
                => TimeSpan.Parse(s, CultureInfo.InvariantCulture),
            _ => s
        };
    }

    private static void SetType(DbParameter p, string type, DatabaseDialect d, bool cursor)
    {
        if (cursor && d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g)
        {
            var prop = p.GetType().GetProperty("OracleDbType") ?? throw new InvalidOperationException("The Oracle cursor type is unavailable.");
            prop.SetValue(p, Enum.Parse(prop.PropertyType, "RefCursor"));
            return;
        }
        var lower = type.ToLowerInvariant();
        var t = lower.Split('(')[0].Trim();
        if (t == "json" && d is DatabaseDialect.SqlServer or DatabaseDialect.Oracle or DatabaseDialect.Oracle11g)
        {
            var prop = p.GetType().GetProperty(d == DatabaseDialect.SqlServer ? "SqlDbType" : "OracleDbType");
            if (prop?.PropertyType.IsEnum == true && Enum.TryParse(prop.PropertyType, "Json", true, out var jsonType))
            {
                prop.SetValue(p, jsonType);
                return;
            }
        }
        // Npgsql needs an explicit provider type for JSON and other nonstandard types.
        if (d == DatabaseDialect.Postgres && t is "json" or "jsonb" or "uuid" or "xml")
        {
            var prop = p.GetType().GetProperty("NpgsqlDbType");
            if (prop is not null) { prop.SetValue(p, Enum.Parse(prop.PropertyType, t, true)); return; }
        }
        p.DbType = t switch {
            "bigint" or "int8" => DbType.Int64,
            "int" or "integer" or "int4" => DbType.Int32,
            "smallint" or "int2" => DbType.Int16,
            "tinyint" => DbType.Byte,
            "numeric" or "decimal" or "number" or "money" or "smallmoney" => DbType.Decimal,
            "real" or "float4" or "binary_float" => DbType.Single,
            "float" or "float8" or "double precision" or "binary_double" => DbType.Double,
            "bit" or "boolean" or "bool" => DbType.Boolean,
            "uuid" or "uniqueidentifier" => DbType.Guid,
            "date" => DbType.Date,
            "datetime" or "smalldatetime" => DbType.DateTime,
            "datetime2" or "timestamp" or "timestamp without time zone" => DbType.DateTime2,
            "datetimeoffset" or "timestamp with time zone" or "timestamptz" => DbType.DateTimeOffset,
            "time" or "time without time zone" => DbType.Time,
            "binary" or "varbinary" or "bytea" or "raw" or "blob" => DbType.Binary,
            "char" or "varchar" or "varchar2" => DbType.AnsiString,
            _ => DbType.String
        };
        if (d is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g && t is "varchar2" or "nvarchar2" or "char" or "nchar")
            p.Size = 32767;
        var open = lower.IndexOf('(');
        if (open >= 0)
        {
            var close = lower.IndexOf(')', open);
            if (close > open && int.TryParse(lower[(open + 1)..close], out var size) && size > 0) p.Size = size;
            else if (close > open && lower[(open + 1)..close] == "max") p.Size = -1;
        }
    }

    internal static bool IsTimeout(Exception error) => error is TimeoutException ||
        error is DbException db && (Property(db, "Number") is -2 || Property(db, "SqlState") as string == "57014" ||
            db.InnerException is TimeoutException);

    /// <summary>What the database calls an error: PostgreSQL's SQLSTATE, or the number SQL Server, Oracle and SQLite give it. Null for any other error.</summary>
    internal static string? ErrorCode(Exception error)
    {
        if (error is not DbException) return null;
        if (Property(error, "SqlState") is string { Length: > 0 } state) return "SQLSTATE " + state;
        return (Property(error, "Number") ?? Property(error, "SqliteExtendedErrorCode")) is int number ? "error " + number : null;
    }

    /// <summary>
    /// The message of an error the routine raised on purpose, which the caller may read; null for every other error, whose text stays
    /// in the log. Each database's rule reads only that database's errors: SQL Server numbers its own replication errors from 20000,
    /// where Oracle keeps its application errors, and Oracle has errors of its own from 50000, where SQL Server keeps a routine's.
    /// </summary>
    internal static string? Refusal(DbException error, DatabaseDialect dialect)
    {
        var number = Property(error, "Number") as int?;
        switch (dialect)
        {
            case DatabaseDialect.Postgres:
                return Property(error, "SqlState") as string == "P0001" ? Property(error, "MessageText") as string : null;
            case DatabaseDialect.SqlServer when number is >= 50000:
                // SqlException can contain several errors. Only the application error is public.
                if (Property(error, "Errors") is System.Collections.IEnumerable errors)
                    foreach (var item in errors)
                        if (item?.GetType().GetProperty("Number")?.GetValue(item) is int n && n >= 50000)
                            return item.GetType().GetProperty("Message")?.GetValue(item) as string;
                return error.Message;
            case DatabaseDialect.Oracle or DatabaseDialect.Oracle11g when number is >= 20000 and <= 20999:
                var line = error.Message.Split('\n')[0].Trim();
                return System.Text.RegularExpressions.Regex.Replace(line, @"^ORA-\d{5}:\s*", "");
            default:
                return null;
        }
    }
}
