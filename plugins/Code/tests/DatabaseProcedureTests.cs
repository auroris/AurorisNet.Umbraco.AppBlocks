using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Procedures;
using Microsoft.Extensions.Configuration;
using Microsoft.Data.SqlClient;
using System.Data.Common;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DatabaseProcedureTests
{
    [Fact]
    public void Convert_value_matches_provider_parameter_types()
    {
        Assert.Equal(new TimeSpan(14, 30, 0), DatabaseProcedureExecutor.ConvertValue("14:30:00", "time"));
        Assert.Equal(new TimeSpan(9, 15, 0), DatabaseProcedureExecutor.ConvertValue(new TimeOnly(9, 15), "time without time zone"));
        Assert.Equal(3.5f, Assert.IsType<float>(DatabaseProcedureExecutor.ConvertValue(3.5m, "real")));
        Assert.Equal(3.5f, Assert.IsType<float>(DatabaseProcedureExecutor.ConvertValue("3.5", "float4")));
        Assert.Equal(3.5d, Assert.IsType<double>(DatabaseProcedureExecutor.ConvertValue(3.5m, "double precision")));
        Assert.Equal(true, DatabaseProcedureExecutor.ConvertValue("1", "bit"));
        Assert.Equal(false, DatabaseProcedureExecutor.ConvertValue("0", "boolean"));
        Assert.Equal(true, DatabaseProcedureExecutor.ConvertValue(1m, "bool"));
    }

    [Theory]
    [InlineData(DatabaseDialect.SqlServer, "CREATE OR ALTER PROCEDURE [dbo].[OrderTotals] @id int AS SELECT 'GO'", "dbo", "OrderTotals")]
    [InlineData(DatabaseDialect.Postgres, "CREATE OR REPLACE FUNCTION public.OrderTotals(id int) RETURNS SETOF integer AS $$ SELECT 1; $$ LANGUAGE sql;", "public", "ordertotals")]
    [InlineData(DatabaseDialect.Oracle, "CREATE OR REPLACE PROCEDURE orderTotals AS BEGIN NULL; END;\n/", null, "ORDERTOTALS")]
    [InlineData(DatabaseDialect.Oracle11g, "/* header */ CREATE PROCEDURE \"Mixed\" AS BEGIN NULL; END;", null, "Mixed")]
    public void Reads_qualified_and_quoted_headers(DatabaseDialect dialect, string sql, string? schema, string name)
    {
        var header = RoutineSql.Parse(sql, dialect);
        Assert.Equal(schema, header.Schema);
        Assert.Equal(name, header.Name);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE p AS SELECT 1\nGO\nSELECT 2")]
    [InlineData("CREATE PROCEDURE p AS SELECT 1\nGO 2\nSELECT 2")]
    [InlineData("CREATE PROCEDURE p AS SELECT 1; CREATE PROCEDURE q AS SELECT 2")]
    [InlineData("CREATE PROCEDURE p AS BEGIN SELECT 1; END; DROP TABLE t;")]
    [InlineData("CREATE PROCEDURE p AS SELECT 'unterminated")]
    public void Rejects_batches_and_malformed_headers(string sql)
        => Assert.Throws<ArgumentException>(() => RoutineSql.Parse(sql, DatabaseDialect.SqlServer));

    [Fact]
    public void Postgres_rejects_a_second_statement_but_accepts_dollar_quoted_bodies()
    {
        Assert.Throws<ArgumentException>(() => RoutineSql.Parse(
            "CREATE PROCEDURE p() LANGUAGE sql AS $$ SELECT 1; $$; DROP TABLE t;", DatabaseDialect.Postgres));
        var h = RoutineSql.Parse("CREATE FUNCTION f() RETURNS SETOF int AS $body$ SELECT 1; $body$ LANGUAGE sql;", DatabaseDialect.Postgres);
        Assert.Equal("FUNCTION", h.Kind);
    }

    [Fact]
    public void Tsql_defaults_ignore_comments_strings_and_type_commas()
    {
        var defaults = DatabaseProcedureCatalog.SqlServerDefaults(
            "CREATE PROCEDURE dbo.p @a decimal(18, 2), @b nvarchar(20) = N'@x, =', @c int /* = 2 */ OUTPUT AS SELECT @a");
        Assert.Single(defaults);
        Assert.Contains("b", defaults);
    }

    [Theory]
    [InlineData(DatabaseDialect.SqlServer, "SELECT * FROM [dbo].[f](@p1, DEFAULT)")]
    [InlineData(DatabaseDialect.Postgres, "SELECT * FROM \"dbo\".\"f\"(\"id\" => @p1)")]
    [InlineData(DatabaseDialect.Oracle, "SELECT * FROM TABLE(\"dbo\".\"f\"(\"id\" => :p1))")]
    public void Function_sql_uses_typed_markers_and_defaults(DatabaseDialect d, string expected)
    {
        var executor = new DatabaseProcedureExecutor(new UnusedConnections(), new ConfigurationBuilder().Build());
        var entry = new ProcedureDefinition {
            Name = "f", Location = ProcedureLocation.Database, Dialect = d.ProviderName(),
            Schema = "dbo", ObjectName = "f", ObjectKind = "FUNCTION",
            Parameters = [
                new("id", ParameterSource.DataSource, "int", ProcedureDirection.In, true, false) { Ordinal = 1 },
                new("status", ParameterSource.DataSource, "text", ProcedureDirection.In, false, true) { Ordinal = 2 }
            ]
        };
        Assert.Equal(expected, executor.FunctionSql(entry, new Dictionary<string, string> { ["id"] = d == DatabaseDialect.Oracle ? ":p1" : "@p1" }));
    }

    private sealed class UnusedConnections : IApplicationConnectionFactory
    {
        public DbConnection CreateConnection(string name) => throw new NotSupportedException();
        public DatabaseDialect Dialect(string name) => throw new NotSupportedException();
        public void SetDetectedDialect(string name, DatabaseDialect dialect) => throw new NotSupportedException();
    }

    private sealed class SqlConnections(string connectionString) : IApplicationConnectionFactory
    {
        public DbConnection CreateConnection(string name) => new SqlConnection(connectionString);
        public DatabaseDialect Dialect(string name) => DatabaseDialect.SqlServer;
        public void SetDetectedDialect(string name, DatabaseDialect dialect) { }
    }

    [LocalDbFact]
    public async Task Sql_server_deploys_verifies_executes_and_deletes_only_its_routine()
    {
        SiteDiagnostics.SweepLocalDb();
        const string master = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Pooling=false";
        var database = "procedure_test_" + Guid.NewGuid().ToString("N")[..12];
        static async Task Run(string cs, string sql)
        {
            await using var c = new SqlConnection(cs);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }
        await Run(master, $"CREATE DATABASE [{database}]");
        try
        {
            var cs = master + ";Initial Catalog=" + database;
            var executor = new DatabaseProcedureExecutor(new SqlConnections(cs), new ConfigurationBuilder().Build());
            var entry = new ProcedureDefinition { Name = "OrderList", Location = ProcedureLocation.Database };
            const string source = "CREATE PROCEDURE dbo.OrderList @id int, @status nvarchar(20) = NULL AS BEGIN SET NOCOUNT ON; SELECT @id AS Id, @status AS Status, (SELECT @id AS id FOR JSON PATH) AS Payload; END";
            var deployed = await executor.DeployAsync(entry, source, null, false, default);
            Assert.Equal(["Id", "Status", "Payload"], deployed.Columns.Select(column => column.Name));
            Assert.True(deployed.Parameters.Single(p => p.Name == "status").HasDefault);
            var inspected = Assert.IsType<ProcedureDefinition>(await executor.InspectAsync(deployed, default));
            Assert.Equal(deployed.CatalogSha256, inspected.CatalogSha256);
            var result = await executor.ExecuteAsync(deployed, new Dictionary<string, object?> { ["id"] = 42 }, null, null, 10, default);
            Assert.Equal(42, Assert.Single(result.Rows)["Id"]);
            Assert.IsType<string>(result.Rows[0]["Payload"]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.DeployAsync(entry, source, null, false, default));
            await Run(cs, "ALTER PROCEDURE dbo.OrderList @id int, @status nvarchar(20) = NULL AS SELECT @id + 1 AS Id");
            var drifted = Assert.IsType<ProcedureDefinition>(await executor.InspectAsync(deployed, default));
            Assert.NotEqual(deployed.CatalogSha256, drifted.CatalogSha256);
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.DeleteAsync(deployed, default));
            await executor.DeleteAsync(drifted, default);
            Assert.Null(await executor.InspectAsync(deployed, default));
        }
        finally { await Run(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]"); }
    }
}
