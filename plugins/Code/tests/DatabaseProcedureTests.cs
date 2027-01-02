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
        foreach (object tenth in new object[] { 0.1, 0.1f }) Assert.Equal(0.1m, Assert.IsType<decimal>(DatabaseProcedureExecutor.ConvertValue(tenth, "numeric")));
        Assert.Equal(true, DatabaseProcedureExecutor.ConvertValue("1", "bit"));
        Assert.Equal(false, DatabaseProcedureExecutor.ConvertValue("0", "boolean"));
        Assert.Equal(true, DatabaseProcedureExecutor.ConvertValue(1m, "bool"));
    }

    [Fact]
    public void Convert_value_reads_request_text_the_same_under_any_culture_and_refuses_what_does_not_fit()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // French writes 3,5 and 23/10/2026. A request carries 3.5 and 2026-10-23 whatever the server's culture.
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal(3.5m, Assert.IsType<decimal>(DatabaseProcedureExecutor.ConvertValue("3.5", "decimal(9,2)")));
            Assert.Equal(3.5d, Assert.IsType<double>(DatabaseProcedureExecutor.ConvertValue("3.5", "float")));
            Assert.Equal(new DateTime(2026, 10, 23), DatabaseProcedureExecutor.ConvertValue("2026-10-23", "date"));
            Assert.Equal(new DateTime(2026, 10, 23), DatabaseProcedureExecutor.ConvertValue(new DateOnly(2026, 10, 23), "date"));
            Assert.Equal(new TimeSpan(14, 30, 0), DatabaseProcedureExecutor.ConvertValue("14:30:00", "time"));
            Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue("23/10/2026", "date"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }

        // A decimal takes a point and no thousands separator, so a decimal comma is refused instead of read as 35.
        foreach (var type in new[] { "decimal", "numeric(9,2)", "number", "money", "smallmoney" })
        {
            Assert.Equal(3.5m, Assert.IsType<decimal>(DatabaseProcedureExecutor.ConvertValue("3.5", type)));
            Assert.Equal(-3.5m, DatabaseProcedureExecutor.ConvertValue(" -3.5 ", type));
            Assert.Equal(1000m, DatabaseProcedureExecutor.ConvertValue("1000", type));
            foreach (var text in new[] { "3,5", "1,000", "1,000.50", "1 000", "3.5.1", "1e3", "" })
                Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue(text, type));
        }
        foreach (var type in new[] { "real", "float", "double precision" })
            Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue("3,5", type));
        Assert.Equal(42, Assert.IsType<int>(DatabaseProcedureExecutor.ConvertValue(42m, "int")));
        Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue(3.5m, "int"));
        Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue("3.5", "bigint"));
        Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue(2m, "bit"));
        Assert.Throws<FormatException>(() => DatabaseProcedureExecutor.ConvertValue("yes", "bit"));
        Assert.Throws<OverflowException>(() => DatabaseProcedureExecutor.ConvertValue("99999999999", "int"));
        Assert.Throws<OverflowException>(() => DatabaseProcedureExecutor.ConvertValue(99999999999m, "int"));
        Assert.Throws<OverflowException>(() => DatabaseProcedureExecutor.ConvertValue(300m, "tinyint"));
        Assert.Null(DatabaseProcedureExecutor.ConvertValue(null, "int"));
        Assert.Null(DatabaseProcedureExecutor.ConvertValue(DBNull.Value, "int"));
    }

    /// <summary>
    /// A database error as a provider reports it. SqlClient gives the first error's number with every error in a list, Npgsql a
    /// SQLSTATE with the message text apart, and Oracle a number with the ORA- lines as the message.
    /// </summary>
    private sealed class ProviderError(string message, int number = 0, string? state = null, string? text = null,
        (int Number, string Message)[]? errors = null) : DbException(message)
    {
        public int Number => number;
        public override string? SqlState => state;
        public string? MessageText => text;
        public IEnumerable<Item> Errors => (errors ?? []).Select(error => new Item(error.Number, error.Message));
        public sealed record Item(int Number, string Message);
    }

    [Fact]
    public void Only_an_error_the_routine_raised_itself_reaches_the_caller_and_in_its_own_words()
    {
        // SQL Server: THROW and RAISERROR numbers start at 50000. A later error in the same batch stays out of the answer.
        static string? SqlServer(ProviderError error) => DatabaseProcedureExecutor.Refusal(error, DatabaseDialect.SqlServer);
        Assert.Equal("Order closed.", SqlServer(new("Order closed.\nViolation of PRIMARY KEY constraint 'PK_Orders'.", 50001,
            errors: [(50001, "Order closed."), (2627, "Violation of PRIMARY KEY constraint 'PK_Orders'.")])));
        Assert.Equal("Order closed.", SqlServer(new("Order closed.", 50000)));
        Assert.Null(SqlServer(new("The INSERT statement conflicted with the FOREIGN KEY constraint \"FK_Lines_Orders\".", 547,
            errors: [(547, "The INSERT statement conflicted with the FOREIGN KEY constraint \"FK_Lines_Orders\".")])));
        Assert.Null(SqlServer(new("Invalid object name 'dbo.Orders'.", 208)));

        // PostgreSQL: RAISE EXCEPTION without its own code is P0001; a constraint or a missing table has another state.
        static string? Postgres(ProviderError error) => DatabaseProcedureExecutor.Refusal(error, DatabaseDialect.Postgres);
        Assert.Equal("Order closed.", Postgres(new("P0001: Order closed.", state: "P0001", text: "Order closed.")));
        Assert.Null(Postgres(new("23505: duplicate key value violates unique constraint \"orders_pkey\"",
            state: "23505", text: "duplicate key value violates unique constraint \"orders_pkey\"")));
        Assert.Null(Postgres(new("42P01: relation \"orders\" does not exist", state: "42P01", text: "relation \"orders\" does not exist")));

        // Oracle: raise_application_error takes -20000 to -20999, and the caller sees the message without its code or call stack.
        foreach (var oracle in new[] { DatabaseDialect.Oracle, DatabaseDialect.Oracle11g })
        {
            Assert.Equal("Order closed.", DatabaseProcedureExecutor.Refusal(new ProviderError(
                "ORA-20001: Order closed.\nORA-06512: at \"APP.CLOSE_ORDER\", line 4\nORA-06512: at line 1", 20001), oracle));
            Assert.Equal("Order closed.", DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-20000: Order closed.", 20000), oracle));
            Assert.Equal("Order closed.", DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-20999: Order closed.", 20999), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-00942: table or view does not exist", 942), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-00001: unique constraint (APP.ORDERS_PK) violated", 1), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-21000: error number argument to raise_application_error of -21000 is out of range", 21000), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-19999: skip_row procedure was called", 19999), oracle));
        }
    }

    [Fact]
    public void A_failures_log_entry_names_the_databases_error_and_the_stack_but_no_message()
    {
        static Exception Thrown(Exception error)
        {
            try { throw error; }
            catch (Exception thrown) { return thrown; }
        }
        foreach (var (error, code) in new (Exception, string)[] {
            (new ProviderError("Violation of UNIQUE KEY constraint 'UQ_Email'. The duplicate key value is (secret@example.test).", 2627), "ProviderError (error 2627)"),
            (new ProviderError("23505: Key (email)=(secret@example.test) already exists.", state: "23505"), "ProviderError (SQLSTATE 23505)"),
            (new Microsoft.Data.Sqlite.SqliteException("UNIQUE constraint failed: secret@example.test", 19, 2067), "SqliteException (error 2067)"),
        })
        {
            var detail = ProcedureRunner.FailureDetail(Thrown(new InvalidOperationException("Could not save secret@example.test.", Thrown(error))));
            Assert.StartsWith("System.InvalidOperationException" + Environment.NewLine + "   at ", detail);
            Assert.Contains("Caused by ", detail);
            Assert.Contains(code + Environment.NewLine + "   at ", detail);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(detail, nameof(Thrown)));
            Assert.DoesNotContain("secret", detail);
        }
        Assert.Null(DatabaseProcedureExecutor.ErrorCode(new InvalidOperationException("error 547")));
    }

    // Each range means "raised on purpose" in one database only. SQL Server has replication errors of its own from 20000, and
    // Oracle has errors of its own from 50000, so a number is read by the rule of the database that reported it and by no other.
    [Fact]
    public void A_number_one_database_keeps_for_routines_is_another_databases_own_error_and_stays_hidden()
    {
        var replication = new ProviderError("The row was not found at the Subscriber when applying the replicated UPDATE command for Table '[dbo].[Orders]' with Primary Key(s): [OrderId] = 4", 20598,
            errors: [(20598, "The row was not found at the Subscriber when applying the replicated UPDATE command for Table '[dbo].[Orders]' with Primary Key(s): [OrderId] = 4")]);
        Assert.Null(DatabaseProcedureExecutor.Refusal(replication, DatabaseDialect.SqlServer));
        Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("The updatable Subscriber stored procedure 'sp_MSsync_upd_Orders' does not exist.", 20500), DatabaseDialect.SqlServer));
        Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-20001: Order closed.", 20001), DatabaseDialect.SqlServer));

        foreach (var oracle in new[] { DatabaseDialect.Oracle, DatabaseDialect.Oracle11g })
        {
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-50001: a message of the database's own about APP.ORDERS", 50001), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-54013: INSERT operation disallowed on virtual columns", 54013,
                errors: [(54013, "ORA-54013: INSERT operation disallowed on virtual columns")]), oracle));
            Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("P0001: Order closed.", state: "P0001", text: "Order closed."), oracle));
        }

        // PostgreSQL goes by its state alone, and a state means nothing to the other two.
        Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("Order closed.", 50001), DatabaseDialect.Postgres));
        Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("ORA-20001: Order closed.", 20001), DatabaseDialect.Postgres));
        Assert.Null(DatabaseProcedureExecutor.Refusal(new ProviderError("P0001: Order closed.", state: "P0001", text: "Order closed."), DatabaseDialect.SqlServer));

        // SQLite runs no routines, so nothing it reports is a routine's own message.
        foreach (var error in new[] { new ProviderError("Order closed.", 50001), new ProviderError("ORA-20001: Order closed.", 20001),
            new ProviderError("P0001: Order closed.", state: "P0001", text: "Order closed.") })
            Assert.Null(DatabaseProcedureExecutor.Refusal(error, DatabaseDialect.Sqlite));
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

    [Theory]
    [InlineData("CREATE PROCEDURE p AS BEGIN SELECT 1; END", "p")]
    [InlineData("CREATE PROCEDURE p AS BEGIN SELECT 1; END;", "p")]
    [InlineData("CREATE PROCEDURE p AS BEGIN TRY SELECT 1; END TRY BEGIN CATCH SELECT 2; END CATCH", "p")]
    [InlineData("CREATE PROCEDURE p AS BEGIN TRY SELECT 1; END TRY BEGIN CATCH THROW; END CATCH;", "p")]
    [InlineData("CREATE PROCEDURE p @a int AS BEGIN SELECT CASE WHEN @a = 1 THEN 'one' ELSE 'other' END AS label; END", "p")]
    [InlineData("CREATE PROCEDURE p @a int AS BEGIN IF @a = 1 BEGIN SELECT 1; END; SELECT 2; END", "p")]
    [InlineData("CREATE PROCEDURE p AS BEGIN SELECT 'END; DROP TABLE t;' AS note; END", "p")]
    [InlineData("CREATE PROCEDURE p AS BEGIN SELECT 1; /* END; DROP TABLE t; */ END", "p")]
    [InlineData("/* a /* nested */ header */ CREATE PROC p AS SELECT 1", "p")]
    [InlineData("CREATE PROCEDURE [Odd]]Name] AS SELECT 1", "Odd]Name")]
    public void Accepts_one_sql_server_routine_however_its_body_is_delimited(string sql, string name)
        => Assert.Equal(name, RoutineSql.Parse(sql, DatabaseDialect.SqlServer).Name);

    [Theory]
    [InlineData("CREATE PROCEDURE p AS BEGIN TRY SELECT 1; END TRY BEGIN CATCH SELECT 2; END CATCH; DROP TABLE t;")]
    [InlineData("CREATE PROCEDURE p @a int AS BEGIN SELECT CASE WHEN @a = 1 THEN 1 ELSE 2 END AS n; END DROP TABLE t")]
    [InlineData("CREATE PROCEDURE p AS SELECT 1 /* never closed")]
    [InlineData("CREATE PROCEDURE [p AS SELECT 1")]
    [InlineData("ALTER PROCEDURE p AS SELECT 1")]
    [InlineData("CREATE TABLE t (id int)")]
    public void Rejects_a_statement_after_a_delimited_body_and_text_that_is_not_one_routine(string sql)
        => Assert.Throws<ArgumentException>(() => RoutineSql.Parse(sql, DatabaseDialect.SqlServer));

    // PostgreSQL 14 added a body written as statements between BEGIN ATOMIC and END, outside any quote. There the parser cannot
    // tell the body's semicolons from the start of a second statement, so it refuses the form. The same routine with a
    // dollar-quoted body, or a function that is one RETURN, is taken.
    [Fact]
    public void Postgres_refuses_a_begin_atomic_body_and_takes_the_same_routine_dollar_quoted()
    {
        foreach (var sql in new[] {
            "CREATE PROCEDURE close_order(id int) LANGUAGE sql BEGIN ATOMIC UPDATE orders SET closed = true WHERE order_id = id; DELETE FROM holds WHERE order_id = id; END;",
            "CREATE PROCEDURE close_order(id int) LANGUAGE sql BEGIN ATOMIC UPDATE orders SET closed = true WHERE order_id = id; END;",
            "CREATE FUNCTION totals() RETURNS SETOF int LANGUAGE sql BEGIN ATOMIC SELECT 1; SELECT 2; END" })
            Assert.Equal("Only one routine definition is allowed.", Assert.Throws<ArgumentException>(() => RoutineSql.Parse(sql, DatabaseDialect.Postgres)).Message);
        Assert.Equal("close_order", RoutineSql.Parse(
            "CREATE PROCEDURE close_order(id int) LANGUAGE sql AS $$ UPDATE orders SET closed = true WHERE order_id = id; DELETE FROM holds WHERE order_id = id; $$;",
            DatabaseDialect.Postgres).Name);
        Assert.Equal("total", RoutineSql.Parse("CREATE FUNCTION total() RETURNS int LANGUAGE sql RETURN 1;", DatabaseDialect.Postgres).Name);
    }

    [Fact]
    public void Postgres_rejects_a_second_statement_but_accepts_dollar_quoted_bodies()
    {
        Assert.Throws<ArgumentException>(() => RoutineSql.Parse(
            "CREATE PROCEDURE p() LANGUAGE sql AS $$ SELECT 1; $$; DROP TABLE t;", DatabaseDialect.Postgres));
        var h = RoutineSql.Parse("CREATE FUNCTION f() RETURNS SETOF int AS $body$ SELECT 1; $body$ LANGUAGE sql;", DatabaseDialect.Postgres);
        Assert.Equal("FUNCTION", h.Kind);
        Assert.Throws<ArgumentException>(() => RoutineSql.Parse("CREATE FUNCTION f() RETURNS int AS $body$ SELECT 1;", DatabaseDialect.Postgres));
        Assert.Throws<ArgumentException>(() => RoutineSql.Parse(
            "CREATE FUNCTION f() RETURNS int AS $a$ SELECT 1; $a$ LANGUAGE sql; CREATE FUNCTION g() RETURNS int AS $b$ SELECT 2; $b$ LANGUAGE sql;", DatabaseDialect.Postgres));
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

            // An error the routine raises itself reaches the caller in its words, any other database error stays one, and
            // the rows stop at the limit.
            await Run(cs, "ALTER PROCEDURE dbo.OrderList @id int, @status nvarchar(20) = NULL AS BEGIN SET NOCOUNT ON; "
                + "IF @id = 13 THROW 50001, 'Order closed.', 1; SELECT 100 / @id AS Id UNION ALL SELECT @id; END");
            Task<AurorisNet.AppBlocks.Procedures.ProcedureResult> Call(int id, int limit)
                => executor.ExecuteAsync(deployed, new Dictionary<string, object?> { ["id"] = id }, null, null, limit, default);
            Assert.Equal("Order closed.", (await Assert.ThrowsAsync<ProcedureRefusal>(() => Call(13, 10))).Message);
            await Assert.ThrowsAsync<SqlException>(() => Call(0, 10));
            await Assert.ThrowsAsync<ProcedureLimitException>(() => Call(5, 1));
            Assert.Equal(new object?[] { 20, 5 }, (await Call(5, 2)).Rows.Select(row => row["Id"]));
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
