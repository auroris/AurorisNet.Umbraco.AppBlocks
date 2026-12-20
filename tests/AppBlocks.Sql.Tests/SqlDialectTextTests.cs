using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Statement text and value conversions that differ by database and need no connection.</summary>
public sealed class SqlDialectTextTests
{
    private static List<string> RowSourceErrors(string sql, SqlDialect dialect)
    {
        var errors = new List<string>();
        var template = SqlTemplate.ParseFor(sql, SqlUse.RowSource, "The row source", errors, dialect);
        if (template is not null) dialect.CheckRowSource(template, errors);
        return errors;
    }

    [Theory]
    [InlineData("WITH recent AS (SELECT ID FROM ORDERS) SELECT ID FROM recent")]
    [InlineData("-- the recent orders\nwith recent AS (SELECT ID FROM ORDERS) SELECT ID FROM recent")]
    [InlineData("/* recent */ (WITH recent AS (SELECT ID FROM ORDERS) SELECT ID FROM recent)")]
    public void A_SQL_Server_row_source_starting_with_WITH_is_refused_with_a_plain_message(string sql)
    {
        var error = Assert.Single(RowSourceErrors(sql, SqlServerDialect.Instance));
        Assert.Contains("cannot start with WITH", error);
        Assert.Contains("view", error);
        // The other databases accept a common table expression in a subquery.
        foreach (var kind in new[] { DatabaseDialect.Sqlite, DatabaseDialect.Postgres, DatabaseDialect.Oracle })
            Assert.Empty(RowSourceErrors(sql, SqlDialect.For(kind)!));
    }

    [Fact]
    public void A_SQL_Server_row_source_is_refused_when_it_plans_through_the_planner_before_any_connection_is_used()
    {
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Recent", Alias = "recent", Connection = "Orders", Access = DataSourceAccess.Public,
            Source = "WITH recent AS (SELECT ID FROM ORDERS) SELECT ID FROM recent",
        };
        var errors = new List<string>();
        Assert.Null(DataSourcePlanner.Build(definition, SqlServerDialect.Instance, null!, errors));
        Assert.Contains(errors, error => error.Contains("cannot start with WITH", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SELECT ID, NAME FROM ORDERS ORDER BY NAME", true)]
    [InlineData("SELECT ID FROM ORDERS WHERE STATE = 1 order  by ID DESC", true)]
    [InlineData("SELECT TOP (50) ID, NAME FROM ORDERS ORDER BY NAME", false)]
    [InlineData("SELECT ID, NAME FROM ORDERS ORDER BY NAME OFFSET 0 ROWS", false)]
    [InlineData("SELECT ID, ROW_NUMBER() OVER (ORDER BY NAME) AS POSITION FROM ORDERS", false)]
    [InlineData("SELECT ID, (SELECT TOP 1 NAME FROM LINES l WHERE l.ORDER_ID = o.ID ORDER BY NAME) AS FIRST_LINE FROM ORDERS o", false)]
    [InlineData("SELECT ID FROM ORDERS WHERE NOTE <> 'ORDER BY' -- ORDER BY ID", false)]
    [InlineData("SELECT ID FROM ORDERS /* ORDER BY ID */", false)]
    [InlineData("SELECT [ORDER], [BY] FROM ORDERS", false)]
    public void A_SQL_Server_row_source_sorted_at_its_outer_level_without_TOP_or_OFFSET_is_refused(string sql, bool refused)
    {
        var errors = RowSourceErrors(sql, SqlServerDialect.Instance);
        if (refused) Assert.Contains("ORDER BY", Assert.Single(errors));
        else Assert.Empty(errors);
        // Only SQL Server refuses an ORDER BY in a derived table.
        Assert.Empty(RowSourceErrors(sql, SqliteDialect.Instance));
    }

    [Theory]
    [InlineData(DatabaseDialect.Sqlite, false)]
    [InlineData(DatabaseDialect.Oracle, false)]
    [InlineData(DatabaseDialect.Oracle11g, false)]
    [InlineData(DatabaseDialect.SqlServer, true)]
    [InlineData(DatabaseDialect.Postgres, true)]
    public void Block_comments_nest_only_where_the_database_nests_them(DatabaseDialect kind, bool nests)
    {
        var dialect = SqlDialect.For(kind)!;
        // SQLite and Oracle end the comment at the first */, so the semicolon and what follows are code there.
        var errors = new List<string>();
        var template = SqlTemplate.ParseFor("SELECT 1 AS A FROM T /* /* */ ; DELETE FROM T; -- */", SqlUse.RowSource, "The row source", errors, dialect);
        if (nests) { Assert.NotNull(template); Assert.Empty(errors); }
        else { Assert.Null(template); Assert.Contains("one statement", Assert.Single(errors)); }

        var statement = SqlTemplate.ParseFor("UPDATE T SET A = 1 /* /* */ ; DELETE FROM T; -- */", SqlUse.Statement, "The custom update statement", [], dialect);
        Assert.Equal(nests ? 1 : 2, Assert.IsType<SqlTemplate>(statement).Statements.Count);

        // A nested comment closed once is still open where comments nest.
        var open = new List<string>();
        var unterminated = SqlTemplate.ParseFor("SELECT 1 AS A FROM T /* /* */", SqlUse.RowSource, "The row source", open, dialect);
        Assert.Equal(nests, unterminated is null);
    }

    [Fact]
    public void The_dialect_free_parser_keeps_reading_comments_as_nested()
    {
        var errors = new List<string>();
        Assert.NotNull(SqlTemplate.Parse("SELECT 1 AS A FROM T /* /* */ ; */", SqlUse.RowSource, "The row source", errors));
        Assert.Empty(errors);
        Assert.True(SqlTemplate.IsQuery("/* /* */ DELETE */ SELECT 1"));
    }

    [Fact]
    public void A_bind_variable_after_a_comment_SQLite_has_closed_is_bound()
    {
        var template = SqlTemplate.ParseFor("SELECT ID FROM T WHERE /* /* */ OWNER = :USER_KEY -- */", SqlUse.RowSource, "The row source", [], SqliteDialect.Instance);
        Assert.Contains(new BindVariable(BindVariableKind.UserKey), Assert.IsType<SqlTemplate>(template).Variables);
        var nested = SqlTemplate.ParseFor("SELECT ID FROM T WHERE 1 = 1 /* /* */ OWNER = :USER_KEY */", SqlUse.RowSource, "The row source", [], SqlServerDialect.Instance);
        Assert.Empty(Assert.IsType<SqlTemplate>(nested).Variables);
    }

    /// <summary>What the database reads as text is text here too: a variable written inside it is not bound, and a semicolon or quote inside it ends nothing.</summary>
    [Theory]
    [InlineData("SELECT ID FROM T WHERE NOTE = q'[:USER_SID; it's]' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = Q'{:USER_SID}' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = nq'<:USER_SID>' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = q'!:USER_SID!' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = $$:USER_SID; '$$ AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = $note$:USER_SID $$ $note$ AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = E'it\\'s :USER_SID' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE NOTE = 'it''s :USER_SID' AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE \"a:USER_SID\" = `:USER_SID` AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID FROM T WHERE [:USER_SID] = 1 AND OWNER = :USER_KEY")]
    [InlineData("SELECT ID::text FROM T WHERE OWNER = :USER_KEY")]
    public void A_variable_written_inside_a_literal_or_a_quoted_name_is_text(string sql)
    {
        var errors = new List<string>();
        var template = SqlTemplate.Parse(sql, SqlUse.RowSource, "The SQL", errors);
        Assert.Empty(errors);
        Assert.Equal(new BindVariable(BindVariableKind.UserKey), Assert.Single(Assert.IsType<SqlTemplate>(template).Variables));
    }

    [Theory]
    [InlineData("SELECT ID FROM T WHERE (A = 1", SqlUse.RowSource, "The SQL leaves a parenthesis open.")]
    [InlineData("SELECT ID FROM T WHERE A = 1)", SqlUse.RowSource, "The SQL closes a parenthesis it never opened.")]
    [InlineData("SELECT ID FROM T WHERE A = 'open", SqlUse.RowSource, "The SQL has an unterminated string or quoted name.")]
    [InlineData("SELECT ID FROM T WHERE A = q'[open", SqlUse.RowSource, "The SQL has an unterminated quoted string.")]
    [InlineData("SELECT ID FROM T WHERE A = $tag$ open $other$", SqlUse.RowSource, "The SQL has an unterminated quoted string.")]
    [InlineData("SELECT ID FROM T WHERE A = :ARG.limit", SqlUse.RowSource, "The SQL cannot use :ARG.limit: :ARG. values are what a backing class passes with its own statements.")]
    [InlineData("SELECT ID FROM T WHERE A = :FIELD.title", SqlUse.RowSource, "The SQL cannot use :FIELD.title: the row source is read before any field has a value.")]
    [InlineData("DELETE FROM T", SqlUse.RowSource, "The SQL must start with SELECT or WITH.")]
    [InlineData("UPDATE T SET A = 1 WHERE G IN (:USER_GROUPS, 'x')", SqlUse.Statement, "The SQL uses :USER_GROUPS outside IN (:USER_GROUPS); it stands for a list of groups.")]
    [InlineData("SET FMTONLY ON; UPDATE T SET A = 1", SqlUse.Statement, "The SQL cannot use SET FMTONLY: publishing sets it to check the statement without running it.")]
    public void Sql_the_scanner_cannot_take_is_refused_with_the_reason(string sql, SqlUse use, string problem)
    {
        var errors = new List<string>();
        Assert.Null(SqlTemplate.Parse(sql, use, "The SQL", errors));
        Assert.Equal(problem, Assert.Single(errors));
    }

    [Fact]
    public void A_variable_name_is_an_identifier_of_at_most_64_characters()
    {
        Assert.True(SqlTemplate.IsIdentifier(new string('a', 64)));
        Assert.False(SqlTemplate.IsIdentifier(new string('a', 65)));
        Assert.True(SqlTemplate.IsIdentifier("_x9"));
        foreach (var name in new[] { "", "9x", "a-b", "a.b", "a b", "\u00e9" }) Assert.False(SqlTemplate.IsIdentifier(name));
        // A variable written in SQL is held to the same rule.
        Assert.NotNull(SqlTemplate.Parse("SELECT :PARAM." + new string('a', 64) + " AS A", SqlUse.RowSource, "The SQL", new List<string>()));
        var errors = new List<string>();
        Assert.Null(SqlTemplate.Parse("SELECT :PARAM." + new string('a', 65) + " AS A", SqlUse.RowSource, "The SQL", errors));
        Assert.Contains("is not a bind variable", Assert.Single(errors));
    }

    [Fact]
    public void A_statement_binds_no_more_values_than_every_database_takes()
    {
        var parameters = new SqlParameters(SqliteDialect.Instance);
        for (var i = 0; i < SqlParameters.Max; i++) parameters.Add(i);
        Assert.Equal(SqlParameters.Max, parameters.Bindings.Count);
        Assert.Equal("ds1999", parameters.Bindings[SqlParameters.Max - 1].Name);
        var error = Assert.Throws<DataSourceException>(() => parameters.Add(0));
        Assert.Equal("A data source statement may bind at most 2000 values.", error.Message);
        Assert.Equal(SqlParameters.Max, parameters.Bindings.Count);
    }

    [Theory]
    [InlineData("INTEGER")]
    [InlineData("integer")]
    [InlineData("INT")]
    [InlineData("BIGINT")]
    [InlineData("INT(11)")]
    [InlineData("UNSIGNED BIG INT")]
    public void SQLite_refuses_a_fraction_for_a_column_declared_as_an_integer(string storeType)
    {
        var column = new TableColumn("QUANTITY", storeType, true, false, false, false, false);
        Assert.Throws<DataSourceException>(() => SqliteDialect.Instance.ToDatabase(1.5m, FieldKinds.Number, column));
        Assert.Equal(2L, SqliteDialect.Instance.ToDatabase(2m, FieldKinds.Number, column));
        Assert.Equal(2L, SqliteDialect.Instance.ToDatabase(2.00m, FieldKinds.Number, column));
    }

    [Theory]
    [InlineData("FLOATING POINT")]
    [InlineData("REAL")]
    [InlineData("DOUBLE")]
    public void SQLite_keeps_a_fraction_where_the_type_only_happens_to_have_integer_affinity_or_is_real(string storeType)
    {
        var column = new TableColumn("RATE", storeType, true, false, false, false, false);
        Assert.Equal(1.5d, SqliteDialect.Instance.ToDatabase(1.5m, FieldKinds.Number, column));
    }

    [Fact]
    public void SQLite_keeps_a_fraction_for_numeric_and_text_columns_and_without_a_column()
    {
        Assert.Equal(1.5m, SqliteDialect.Instance.ToDatabase(1.5m, FieldKinds.Number, new TableColumn("PRICE", "NUMERIC(10,2)", true, false, false, false, false)));
        Assert.Equal("1.5", SqliteDialect.Instance.ToDatabase(1.5m, FieldKinds.Number, new TableColumn("NOTE", "TEXT", true, false, false, false, false)));
        Assert.Equal(1.5d, SqliteDialect.Instance.ToDatabase(1.5m, FieldKinds.Number, null));
    }

    [Fact]
    public void A_PostgreSQL_time_with_time_zone_reads_as_its_clock_time()
    {
        // Npgsql returns timetz as a DateTimeOffset on a nominal date; the field shows the time as written, at its own offset.
        var stored = new DateTimeOffset(1, 1, 2, 9, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234);
        Assert.Equal(new TimeOnly(9, 30, 15).Add(TimeSpan.FromTicks(1234)), FieldValues.FromDatabase(stored, FieldKinds.Time));
        Assert.Equal(new TimeOnly(23, 0), FieldValues.FromDatabase(new DateTimeOffset(1, 1, 2, 23, 0, 0, TimeSpan.FromHours(-5)), FieldKinds.Time));
    }
}
