using System.Data.Common;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Explicit tests against disposable databases with routine authoring privileges.</summary>
public sealed class DatabaseProcedureLiveTests
{
    private sealed class Connections(DatabaseDialect dialect, Func<DbConnection> create) : IApplicationConnectionFactory
    {
        public DbConnection CreateConnection(string name) => create();
        public DatabaseDialect Dialect(string name) => dialect;
        public void SetDetectedDialect(string name, DatabaseDialect detected) { }
    }

    private static async Task Execute(DbConnection c, string sql, CancellationToken ct)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    [Fact(Explicit = true)]
    public async Task Postgres_function_and_procedure_round_trip_in_a_private_schema()
    {
        var ct = TestContext.Current.CancellationToken;
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_POSTGRES_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_POSTGRES_CONNECTION to a disposable database with CREATE SCHEMA permission.");
        var options = new NpgsqlConnectionStringBuilder(supplied) { Pooling = false, Timeout = 10 };
        await using var control = new NpgsqlConnection(options.ConnectionString);
        await control.OpenAsync(ct);
        var schema = "ab_proc_" + Guid.NewGuid().ToString("N");
        await Execute(control, $"CREATE SCHEMA {schema}", ct);
        try
        {
            options.SearchPath = schema;
            var executor = new DatabaseProcedureExecutor(new Connections(DatabaseDialect.Postgres,
                () => new NpgsqlConnection(options.ConnectionString)), new ConfigurationBuilder().Build());
            var function = new ProcedureDefinition { Name = "orderlist", Location = ProcedureLocation.Database };
            const string functionSql = "CREATE FUNCTION orderlist(id integer, bonus integer DEFAULT 2) RETURNS SETOF integer LANGUAGE sql AS $$ SELECT id + bonus $$";
            var deployed = await executor.DeployAsync(function, functionSql, null, false, ct);
            Assert.Equal("FUNCTION", deployed.ObjectKind);
            Assert.True(deployed.Parameters.Single(p => p.Name == "bonus").HasDefault);
            var result = await executor.ExecuteAsync(deployed, new Dictionary<string, object?> { ["id"] = 4 }, null, null, 10, ct);
            Assert.Equal(6, Convert.ToInt32(Assert.Single(Assert.Single(result.Rows)).Value));
            Assert.Equal(deployed.CatalogSha256, (await executor.InspectAsync(deployed, ct))!.CatalogSha256);
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.DeployAsync(function, functionSql, null, false, ct));

            var procedure = new ProcedureDefinition { Name = "adjustorder", Location = ProcedureLocation.Database };
            var proc = await executor.DeployAsync(procedure,
                "CREATE PROCEDURE adjustorder(IN id integer, INOUT result integer) LANGUAGE plpgsql AS $$ BEGIN result := id + result; END $$",
                null, false, ct);
            var outputs = await executor.ExecuteAsync(proc, new Dictionary<string, object?> { ["id"] = 4, ["result"] = 3 }, null, null, 10, ct);
            Assert.Equal(7, Convert.ToInt32(outputs.Outputs["result"]));
            var json = await executor.DeployAsync(new ProcedureDefinition { Name = "jsonresult", Location = ProcedureLocation.Database },
                """CREATE FUNCTION jsonresult() RETURNS TABLE(doc jsonb, plain text) LANGUAGE sql AS $$ SELECT '{"x":1}'::jsonb, '{"x":1}'::text $$""",
                null, false, ct);
            var jsonRows = await executor.ExecuteAsync(json, new Dictionary<string, object?>(), null, null, 10, ct);
            var jsonRow = Assert.Single(jsonRows.Rows);
            Assert.Equal(1, Assert.IsType<System.Text.Json.JsonElement>(jsonRow["doc"]).GetProperty("x").GetInt32());
            Assert.Equal("{\"x\":1}", Assert.IsType<string>(jsonRow["plain"]));
            // As the SQL plugin hands a query over.
            var query = await executor.DeployAsync(new ProcedureDefinition { Name = "OpenOrders", Location = ProcedureLocation.Database }, """
                CREATE OR REPLACE FUNCTION openorders(region character varying(5), "from" integer) RETURNS TABLE (id integer, "Name" text)
                LANGUAGE sql STABLE AS $$
                -- open; only
                WITH o AS (SELECT 1 AS id, 'N'::text AS region)
                SELECT o.id, 'x'::text AS "Name" FROM o WHERE o.region = openorders.region AND o.id >= openorders."from" -- last
                $$;
                """, null, false, ct);
            Assert.Equal(["region", "from"], query.Parameters.Select(parameter => parameter.Name));
            var found = await executor.ExecuteAsync(query, new Dictionary<string, object?> { ["region"] = "N", ["from"] = 1 }, null, null, 10, ct);
            Assert.Equal("x", Assert.Single(found.Rows)["Name"]);
            await executor.DeleteAsync(query, ct);
            await executor.DeleteAsync(json, ct);
            await executor.DeleteAsync(proc, ct);
            await executor.DeleteAsync(deployed, ct);
            Assert.Null(await executor.InspectAsync(deployed, ct));
        }
        finally { await Execute(control, $"DROP SCHEMA {schema} CASCADE", CancellationToken.None); }
    }

    [Theory(Explicit = true)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Postgres_recreation_needs_a_preview_for_the_current_object_and_sql(bool changeArguments)
    {
        var ct = TestContext.Current.CancellationToken;
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_POSTGRES_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_POSTGRES_CONNECTION to a disposable database with CREATE SCHEMA permission.");
        var options = new NpgsqlConnectionStringBuilder(supplied) { Pooling = false, Timeout = 10 };
        await using var control = new NpgsqlConnection(options.ConnectionString);
        await control.OpenAsync(ct);
        var schema = "ab_proc_" + Guid.NewGuid().ToString("N");
        await Execute(control, $"CREATE SCHEMA {schema}", ct);
        try
        {
            options.SearchPath = schema;
            var executor = new DatabaseProcedureExecutor(new Connections(DatabaseDialect.Postgres,
                () => new NpgsqlConnection(options.ConnectionString)), new ConfigurationBuilder().Build());
            const string source = "CREATE FUNCTION orderlist(id integer) RETURNS SETOF integer LANGUAGE sql AS $$ SELECT id $$";
            var entry = new ProcedureDefinition { Name = "orderlist", Location = ProcedureLocation.Database };
            var deployed = await executor.DeployAsync(entry, source, null, false, ct);

            var arguments = changeArguments ? "bigint" : "integer";
            var replacement = $"CREATE FUNCTION orderlist(id {arguments}) RETURNS SETOF bigint LANGUAGE sql AS $$ SELECT id::bigint $$";
            var preview = (await Assert.ThrowsAsync<PostgresReplacementRequiredException>(() =>
                executor.DeployAsync(deployed, replacement, deployed, false, ct))).Preview;
            Assert.Contains($"{schema}\".\"orderlist\"(id integer) RETURNS SETOF integer", preview.CurrentIdentity);
            Assert.Contains($"{schema}\".\"orderlist\"(id {arguments}) RETURNS SETOF bigint", preview.ProposedIdentity);
            Assert.Equal(deployed.CatalogSha256, (await executor.InspectAsync(deployed, ct))!.CatalogSha256);

            var changed = (await Assert.ThrowsAsync<PostgresReplacementRequiredException>(() =>
                executor.DeployAsync(deployed, replacement + " /* edited */", deployed, false, ct, replacementToken: preview.Token))).Preview;
            Assert.NotEqual(preview.Token, changed.Token);
            Assert.Equal(deployed.CatalogSha256, (await executor.InspectAsync(deployed, ct))!.CatalogSha256);

            await Execute(control, $"REVOKE EXECUTE ON FUNCTION {schema}.orderlist(integer) FROM PUBLIC", ct);
            var refreshed = (await Assert.ThrowsAsync<PostgresReplacementRequiredException>(() =>
                executor.DeployAsync(deployed, replacement, deployed, false, ct, replacementToken: preview.Token))).Preview;
            Assert.NotEqual(preview.Token, refreshed.Token);
            var recreated = await executor.DeployAsync(deployed, replacement, deployed, false, ct, replacementToken: refreshed.Token);
            Assert.Equal($"id {arguments}", recreated.IdentityArguments);
            Assert.NotEqual(deployed.CatalogSha256, recreated.CatalogSha256);
            Assert.Equal(recreated.CatalogSha256, (await executor.InspectAsync(recreated, ct))!.CatalogSha256);
            using var grants = control.CreateCommand();
            grants.CommandText = $"""
                SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE n.nspname = '{schema}' AND p.proname = 'orderlist' AND a.grantee = 0 AND a.privilege_type = 'EXECUTE'
                """;
            Assert.Equal(0L, await grants.ExecuteScalarAsync(ct));
        }
        finally { await Execute(control, $"DROP SCHEMA {schema} CASCADE", CancellationToken.None); }
    }

    [Theory(Explicit = true)]
    [InlineData(DatabaseDialect.Oracle11g)]
    [InlineData(DatabaseDialect.Oracle)]
    public async Task Oracle_procedure_round_trips_in_the_supplied_test_schema(DatabaseDialect dialect)
    {
        var ct = TestContext.Current.CancellationToken;
        var supplied = Environment.GetEnvironmentVariable("APPBLOCKS_ORACLE_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(supplied), "Set APPBLOCKS_ORACLE_CONNECTION to a disposable schema with CREATE PROCEDURE permission.");
        var options = new OracleConnectionStringBuilder(supplied) { Pooling = false, ConnectionTimeout = 10 };
        await using var control = new OracleConnection(options.ConnectionString);
        await control.OpenAsync(ct);
        var name = "AB_PROC_" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
        using (var check = control.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM user_objects WHERE object_name=:name";
            var p = check.CreateParameter(); p.ParameterName = "name"; p.Value = name; check.Parameters.Add(p);
            Assert.Equal(0, Convert.ToInt32(await check.ExecuteScalarAsync(ct)));
        }
        try
        {
            var executor = new DatabaseProcedureExecutor(new Connections(dialect, () => new OracleConnection(options.ConnectionString)),
                new ConfigurationBuilder().Build());
            var entry = new ProcedureDefinition { Name = name, Location = ProcedureLocation.Database };
            var source = $"CREATE OR REPLACE PROCEDURE {name}(p_id IN NUMBER, p_result OUT NUMBER) AS BEGIN p_result := p_id + 1; END;";
            var deployed = await executor.DeployAsync(entry, source, null, false, ct);
            Assert.Equal(deployed.CatalogSha256, (await executor.InspectAsync(deployed, ct))!.CatalogSha256);
            var result = await executor.ExecuteAsync(deployed, new Dictionary<string, object?> { ["P_ID"] = 4 }, null, null, 10, ct);
            Assert.Equal(5m, Convert.ToDecimal(result.Outputs["P_RESULT"]));
            await executor.DeleteAsync(deployed, ct);
            Assert.Null(await executor.InspectAsync(deployed, ct));
        }
        finally
        {
            using var check = control.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM user_objects WHERE object_name=:name AND object_type='PROCEDURE'";
            var p = check.CreateParameter(); p.ParameterName = "name"; p.Value = name; check.Parameters.Add(p);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(CancellationToken.None)) != 0)
                await Execute(control, $"DROP PROCEDURE {name}", CancellationToken.None);
        }
    }
}
