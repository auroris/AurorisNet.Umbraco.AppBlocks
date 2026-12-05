using AurorisNet.AppBlocks.DataSources;
using Npgsql;
using NpgsqlTypes;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>How request parameters are bound on PostgreSQL, against the other databases, without a server.</summary>
public sealed class PostgreSqlParameterTests
{
    private static SqlTemplate Template(string sql, SqlDialect dialect)
        => Assert.IsType<SqlTemplate>(SqlTemplate.ParseFor(sql, SqlUse.RowSource, "The row source", [], dialect));

    [Fact]
    public void A_request_parameter_is_one_untyped_parameter_however_often_PostgreSQL_SQL_compares_it()
    {
        var template = Template("SELECT id FROM items WHERE id = :PARAM.id OR parent = :PARAM.id OR :PARAM.id < 0", PostgreSqlDialect.Instance);
        var parameters = new SqlParameters(PostgreSqlDialect.Instance);
        Assert.Equal("SELECT id FROM items WHERE id = @ds0 OR parent = @ds0 OR @ds0 < 0", template.Render(parameters, _ => "2"));
        Assert.Equal(new UntypedText("2"), Assert.Single(parameters.Bindings).Value);
    }

    [Fact]
    public void A_null_test_of_a_parameter_gets_its_own_text_parameter_with_the_same_value()
    {
        var template = Template("SELECT id, title FROM items WHERE (:PARAM.title IS NULL OR title = :PARAM.title)", PostgreSqlDialect.Instance);
        var parameters = new SqlParameters(PostgreSqlDialect.Instance);
        Assert.Equal("SELECT id, title FROM items WHERE (@ds0 IS NULL OR title = @ds1)", template.Render(parameters, _ => "two"));
        Assert.Equal(new object?[] { new TypedValue("two", System.Data.DbType.String), new UntypedText("two") }, parameters.Bindings.Select(b => b.Value));

        // An absent parameter, as publishing binds every variable.
        var absent = new SqlParameters(PostgreSqlDialect.Instance);
        template.Render(absent, _ => null);
        Assert.Equal(new object?[] { new TypedValue(null, System.Data.DbType.String), new UntypedText(null) }, absent.Bindings.Select(b => b.Value));

        foreach (var test in new[] { ":PARAM.x IS NOT NULL", ":PARAM.x is  null", ":PARAM.x ISNULL", ":PARAM.x NOTNULL" })
        {
            var each = new SqlParameters(PostgreSqlDialect.Instance);
            Template($"SELECT id FROM items WHERE {test}", PostgreSqlDialect.Instance).Render(each, _ => null);
            Assert.IsType<TypedValue>(Assert.Single(each.Bindings).Value);
        }
        // A comparison with NULL in it is not a null test of the parameter.
        var compared = new SqlParameters(PostgreSqlDialect.Instance);
        Template("SELECT id FROM items WHERE id = :PARAM.x OR title IS NULL", PostgreSqlDialect.Instance).Render(compared, _ => null);
        Assert.IsType<UntypedText>(Assert.Single(compared.Bindings).Value);
    }

    [Fact]
    public void The_untyped_parameter_reaches_Npgsql_as_unknown_and_null_as_DBNull()
    {
        var parameters = new SqlParameters(PostgreSqlDialect.Instance);
        Template("SELECT id FROM items WHERE id = :PARAM.id AND (:PARAM.from IS NULL OR at >= :PARAM.from)", PostgreSqlDialect.Instance)
            .Render(parameters, variable => variable.Name == "id" ? "2" : null);
        using var connection = new NpgsqlConnection();
        using var command = (NpgsqlCommand)parameters.Command(connection, null, "SELECT 1");
        Assert.Equal(3, command.Parameters.Count);
        Assert.Equal((NpgsqlDbType.Unknown, (object)"2"), (command.Parameters[0].NpgsqlDbType, command.Parameters[0].Value));
        Assert.Equal((NpgsqlDbType.Text, (object)DBNull.Value), (command.Parameters[1].NpgsqlDbType, command.Parameters[1].Value));
        Assert.Equal((NpgsqlDbType.Unknown, (object)DBNull.Value), (command.Parameters[2].NpgsqlDbType, command.Parameters[2].Value));
    }

    [Fact]
    public void Other_variables_keep_their_types_and_share_a_parameter_only_with_the_same_value()
    {
        var template = Template("SELECT id FROM notes WHERE (:USER_SID IS NULL OR sid = :USER_SID) AND created_at <= :NOW AND :NOW >= updated_at",
            PostgreSqlDialect.Instance);
        var parameters = new SqlParameters(PostgreSqlDialect.Instance);
        var now = PostgreSqlDialect.Instance.Now(new DateTime(2026, 12, 4, 9, 0, 0));
        var text = template.Render(parameters, variable => variable.Kind == BindVariableKind.UserSid ? "sid-1" : now);
        Assert.Equal("SELECT id FROM notes WHERE (@ds0 IS NULL OR sid = @ds1) AND created_at <= @ds2 AND @ds2 >= updated_at", text);
        Assert.Equal(new object?[] { new TypedValue("sid-1", System.Data.DbType.String), "sid-1", now }, parameters.Bindings.Select(binding => binding.Value));

        // A field rendered with two values in one command, such as written and stored values, keeps a parameter for each.
        var field = Assert.IsType<SqlTemplate>(SqlTemplate.ParseFor("UPDATE t SET a = :FIELD.a", SqlUse.Statement, "The statement", [], PostgreSqlDialect.Instance));
        var both = new SqlParameters(PostgreSqlDialect.Instance);
        field.Render(both, _ => 1m);
        field.Render(both, _ => 2m);
        Assert.Equal(new object?[] { 1m, 2m }, both.Bindings.Select(binding => binding.Value));
    }

    [Theory]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite)]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.SqlServer)]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.Oracle)]
    [InlineData(AurorisNet.AppBlocks.Connections.DatabaseDialect.Oracle11g)]
    public void The_other_databases_bind_each_occurrence_as_plain_text(AurorisNet.AppBlocks.Connections.DatabaseDialect kind)
    {
        var dialect = SqlDialect.For(kind)!;
        var parameters = new SqlParameters(dialect);
        Template("SELECT id FROM items WHERE (:PARAM.title IS NULL OR title = :PARAM.title)", dialect).Render(parameters, _ => "two");
        Assert.Equal(new object?[] { "two", "two" }, parameters.Bindings.Select(binding => binding.Value));
    }

    [Fact]
    public void A_parameter_PostgreSQL_cannot_type_is_named_in_the_publishing_message()
    {
        var parameters = new SqlParameters(PostgreSqlDialect.Instance);
        Template("SELECT :PARAM.title AS asked, id FROM items", PostgreSqlDialect.Instance).Render(parameters, _ => null);
        var error = new PostgresException("could not determine data type of parameter $1", "ERROR", "ERROR", "42P18");
        var message = PostgreSqlDialect.Instance.Describe(error, parameters);
        Assert.Contains(":PARAM.title", message);
        Assert.Contains("CAST(:PARAM.title AS text)", message);
        var plain = PostgreSqlDialect.Instance.Describe(new PostgresException("syntax error", "ERROR", "ERROR", "42601"), parameters);
        Assert.Contains("syntax error", plain);
        Assert.DoesNotContain("CAST", plain);
    }

    [Fact]
    public void A_caller_that_binds_through_its_own_provider_receives_plain_values()
    {
        Assert.Equal("2", SqlParameters.ProviderValue(new UntypedText("2")));
        Assert.Null(SqlParameters.ProviderValue(new UntypedText(null)));
        Assert.Equal(7, SqlParameters.ProviderValue(new TypedValue(7, System.Data.DbType.Int32)));
        Assert.Equal("x", SqlParameters.ProviderValue("x"));
    }
}
