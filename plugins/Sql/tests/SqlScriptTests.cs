using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.SqlWorkspace;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Which text a run takes from the editor, and which UPDATE and DELETE it asks about first.</summary>
public sealed class SqlScriptTests
{
    private static string[] Split(DatabaseDialect dialect, string sql) => SqlScript.Split(sql.ReplaceLineEndings("\n"), dialect).Select(statement => statement.Text).ToArray();

    [Theory]
    [InlineData(DatabaseDialect.Sqlite)]
    [InlineData(DatabaseDialect.Postgres)]
    [InlineData(DatabaseDialect.SqlServer)]
    [InlineData(DatabaseDialect.Oracle)]
    public void A_semicolon_ends_a_statement_except_in_text_names_and_comments(DatabaseDialect dialect)
        => Assert.Equal(["SELECT ';' AS \"a;b\" /* ; */ FROM t;", "SELECT 2"],
            Split(dialect, "-- one; two\nSELECT ';' AS \"a;b\" /* ; */ FROM t;\n;\n-- last;\nSELECT 2\n"));

    [Fact]
    public void Each_database_reads_its_own_quotes()
    {
        Assert.Equal(2, Split(DatabaseDialect.Postgres, "DO $x$ BEGIN PERFORM 1; END; $x$; SELECT 1").Length);
        Assert.Equal(2, Split(DatabaseDialect.Postgres, @"SELECT E'it\'s; one'; SELECT 1").Length);
        Assert.Equal(2, Split(DatabaseDialect.Postgres, "/* a /* b; */ ; */ SELECT 1; SELECT 2").Length);
        Assert.Equal(2, Split(DatabaseDialect.Oracle, "SELECT q'[it's; one]' FROM dual; SELECT nq'{;}' FROM dual").Length);
        Assert.Equal(2, Split(DatabaseDialect.SqlServer, "SELECT 1 AS [a;b]; SELECT 2").Length);
        Assert.Equal(2, Split(DatabaseDialect.Sqlite, "/* a /* b */ SELECT 1; SELECT `;`").Length);
    }

    [Fact]
    public void A_body_keeps_its_semicolons()
    {
        Assert.Equal(2, Split(DatabaseDialect.Sqlite,
            "CREATE TEMP TRIGGER g AFTER UPDATE ON t BEGIN UPDATE t SET a = CASE WHEN 1 THEN 2 END; SELECT 1; END; SELECT 2").Length);
        Assert.Equal(2, Split(DatabaseDialect.Postgres,
            "CREATE OR REPLACE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1; SELECT CASE WHEN true THEN 2 END; END; SELECT 2").Length);
        Assert.Equal(2, Split(DatabaseDialect.Postgres, "CREATE RULE r AS ON INSERT TO t DO ALSO (SELECT 1; SELECT 2); SELECT 2").Length);
        Assert.Equal(3, Split(DatabaseDialect.SqlServer,
            "BEGIN TRY UPDATE t SET a = 1; END TRY BEGIN CATCH PRINT 1; END CATCH; IF 1 = 1 SELECT 1; ELSE SELECT 2; BEGIN TRAN; ").Length);
    }

    [Fact]
    public void Oracle_ends_a_block_at_a_line_with_only_a_slash()
    {
        var parts = Split(DatabaseDialect.Oracle, """
            CREATE OR REPLACE EDITIONABLE TRIGGER g BEFORE INSERT ON t FOR EACH ROW
            BEGIN
              :NEW.a := 4 / 2;
            END;
            /
            SELECT 4 / 2 FROM dual;
            DECLARE x NUMBER; BEGIN x := 1; END;
            /
            WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual
            """);
        Assert.Equal(4, parts.Length);
        Assert.EndsWith("END;", parts[0]);
        Assert.Equal("SELECT 4 / 2 FROM dual;", parts[1]);
    }

    [Fact]
    public void Sql_server_ends_a_batch_at_GO_and_keeps_a_procedure_whole()
    {
        var parts = Split(DatabaseDialect.SqlServer, "CREATE OR ALTER PROC p AS SELECT 1; SELECT 2;\nGO\nSELECT 3 AS go\n go \nSELECT 4");
        Assert.Equal(["CREATE OR ALTER PROC p AS SELECT 1; SELECT 2;", "SELECT 3 AS go", "SELECT 4"], parts);
    }

    [Theory]
    [InlineData(0, "SELECT 1;")]
    [InlineData(9, "SELECT 1;")]
    [InlineData(18, "SELECT 1;")] // In the comment after it, on its line.
    [InlineData(20, "SELECT\n 2;")]
    [InlineData(25, "SELECT\n 2;")]
    [InlineData(999, "SELECT 3")]
    public void Without_a_selection_the_statement_at_the_cursor_runs(int cursor, string expected)
        => Assert.Equal(expected, Assert.Single(SqlScript.Choose("SELECT 1; -- first\n\nSELECT\n 2;\n\nSELECT 3\n\n", cursor, cursor, DatabaseDialect.Sqlite)).Text);

    [Fact]
    public void A_selection_runs_each_statement_in_it_and_on_sql_server_each_batch()
    {
        const string sql = "SELECT 0;\nDECLARE @a int = 1;\nSELECT @a;\nGO\nSELECT 2;";
        var from = sql.IndexOf("DECLARE", StringComparison.Ordinal);
        var batches = SqlScript.Choose(sql, from, sql.Length, DatabaseDialect.SqlServer);
        Assert.Equal(["DECLARE @a int = 1;\nSELECT @a;", "SELECT 2;"], batches.Select(batch => batch.Text));
        Assert.Equal(from, batches[0].Start);
        Assert.Equal(["ELECT 0;", "DECLARE"], SqlScript.Choose(sql, from + 7, 1, DatabaseDialect.Sqlite).Select(statement => statement.Text));
        Assert.Empty(SqlScript.Choose(" -- nothing\n", 3, 3, DatabaseDialect.Sqlite));
    }

    [Theory]
    [InlineData("UPDATE t SET a = CASE WHEN b = 1 THEN 2 ELSE 3 END", true)]
    [InlineData("DELETE FROM t;", true)]
    [InlineData("DELETE t", true)]
    [InlineData("UPDATE t SET a = (SELECT 1 FROM u WHERE u.b = t.b)", true)]
    [InlineData("WITH x AS (DELETE FROM t RETURNING *) SELECT * FROM x WHERE a = 1", true)]
    [InlineData("WITH x AS (SELECT 1 FROM t WHERE a = 1) DELETE FROM t", true)]
    [InlineData("BEGIN IF 1 = 1 THEN DELETE FROM t; END IF; UPDATE t SET a = 1 WHERE b = 2; END;", true)]
    [InlineData("EXPLAIN ANALYZE DELETE FROM t", true)]
    [InlineData("DELETE FROM t /* WHERE */ -- WHERE", true)]
    [InlineData("UPDATE t SET a = 1 where b = 2", false)]
    [InlineData("UPDATE t SET a = 1 FROM t JOIN u ON u.b = t.b WHERE u.c = 1", false)]
    [InlineData("WITH x AS (DELETE FROM t WHERE a = 1 RETURNING *) SELECT * FROM x", false)]
    [InlineData("SELECT * FROM t FOR UPDATE", false)]
    [InlineData("SELECT * FROM t FOR NO KEY UPDATE", false)]
    [InlineData("INSERT INTO t (a) VALUES (1) ON CONFLICT (a) DO UPDATE SET a = 2", false)]
    [InlineData("MERGE INTO t USING u ON (t.a = u.a) WHEN MATCHED THEN UPDATE SET b = 1 WHEN NOT MATCHED BY SOURCE THEN DELETE;", false)]
    [InlineData("CREATE TRIGGER g AFTER DELETE ON t BEGIN DELETE FROM u; END", false)]
    [InlineData("CREATE TABLE c (a int REFERENCES t ON DELETE CASCADE)", false)]
    [InlineData("GRANT UPDATE, DELETE ON t TO x", false)]
    [InlineData("EXPLAIN DELETE FROM t", false)]
    [InlineData("SELECT 'DELETE FROM t', \"delete\", t.update FROM t", false)]
    public void An_update_or_delete_with_no_where_of_its_own_is_found(string sql, bool asks)
        => Assert.Equal(asks, Assert.Single(SqlScript.Choose(sql, 0, sql.Length, sql.StartsWith("BEGIN", StringComparison.Ordinal) ? DatabaseDialect.Oracle
            : sql.Contains("TRIGGER", StringComparison.Ordinal) ? DatabaseDialect.Sqlite : DatabaseDialect.Postgres)).Unfiltered() is not null);

    [Fact]
    public void A_batch_is_searched_past_its_first_statement()
    {
        const string sql = "UPDATE t SET a = 1 WHERE b = 2; DELETE FROM t\nSELECT 1 FROM t WHERE a = 1";
        Assert.Equal("DELETE FROM t", Assert.Single(SqlScript.Choose(sql, 0, sql.Length, DatabaseDialect.SqlServer)).Unfiltered());
    }
}
