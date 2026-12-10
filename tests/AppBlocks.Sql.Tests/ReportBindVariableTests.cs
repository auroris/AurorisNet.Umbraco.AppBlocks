using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

/// <summary><c>:REPORT.name</c>: a value Interactive Reports binds for a report with parameters, written only in a row source.</summary>
public sealed class ReportBindVariableTests
{
    private const string Source = "SELECT ID, :REPORT.periodStart AS PERIOD_START_UTC FROM CASES WHERE OPENED_AT >= :report.periodStart AND OPENED_AT < :REPORT.periodEnd AND OWNER = :USER_KEY";

    [Fact]
    public void A_row_source_names_report_values_in_any_letter_case()
    {
        var errors = new List<string>();
        var template = Assert.IsType<SqlTemplate>(SqlTemplate.Parse(Source, SqlUse.RowSource, "The row source", errors));
        Assert.Empty(errors);
        Assert.Contains(new BindVariable(BindVariableKind.Report, "periodStart"), template.Variables);
        Assert.Contains(new BindVariable(BindVariableKind.Report, "periodEnd"), template.Variables);
        Assert.Equal(":REPORT.periodStart", new BindVariable(BindVariableKind.Report, "periodStart").ToString());
        Assert.Null(BindVariable.Parse("REPORT.period-start"));
    }

    [Theory]
    [InlineData(SqlUse.RowRestriction, "The row restriction", "OWNER = :USER_KEY AND OPENED_AT >= :REPORT.periodStart")]
    [InlineData(SqlUse.Statement, "The custom update statement", "UPDATE CASES SET SEEN = :REPORT.asOf WHERE ID = :FIELD.id")]
    [InlineData(SqlUse.Handler, "The statement", "SELECT :REPORT.asOf")]
    public void Report_values_are_refused_outside_a_row_source(SqlUse use, string label, string sql)
    {
        var errors = new List<string>();
        Assert.Null(SqlTemplate.Parse(sql, use, label, errors));
        Assert.Equal($"{label} cannot use :REPORT.{(sql.Contains("asOf") ? "asOf" : "periodStart")}: report parameters bind only in a row source.", Assert.Single(errors));
    }

    [Fact]
    public void A_row_source_hints_at_report_values_when_a_name_is_not_a_variable()
    {
        var errors = new List<string>();
        Assert.Null(SqlTemplate.Parse("SELECT :REPORTS.x", SqlUse.RowSource, "The row source", errors));
        Assert.Contains(":REPORT.name", Assert.Single(errors));
    }

    [Theory]
    [InlineData(DatabaseDialect.SqlServer, "@periodStart", "@periodEnd")]
    [InlineData(DatabaseDialect.Sqlite, "@periodStart", "@periodEnd")]
    [InlineData(DatabaseDialect.Postgres, "@periodStart", "@periodEnd")]
    [InlineData(DatabaseDialect.Oracle, ":periodStart", ":periodEnd")]
    public void SQL_for_Interactive_Reports_carries_the_dialects_own_marker_and_binds_nothing_for_it(DatabaseDialect kind, string start, string end)
    {
        var dialect = SqlDialect.For(kind)!;
        var template = SqlTemplate.ParseFor(Source, SqlUse.RowSource, "The row source", [], dialect)!;
        var parameters = new SqlParameters(dialect);
        var sql = template.Render(parameters, variable => variable.Kind == BindVariableKind.UserKey ? "42" : null, dialect.Marker);
        Assert.Contains($"SELECT ID, {start} AS PERIOD_START_UTC", sql);
        Assert.Contains($"OPENED_AT >= {start} AND OPENED_AT < {end}", sql);
        // Only the account is AppBlocks' own parameter; Interactive Reports binds the report's names.
        var binding = Assert.Single(parameters.Bindings);
        Assert.Equal("42", SqlParameters.ProviderValue(binding.Value));
    }

    [Fact]
    public void Everywhere_else_a_report_value_binds_null()
    {
        var dialect = SqlServerDialect.Instance;
        var template = SqlTemplate.ParseFor(Source, SqlUse.RowSource, "The row source", [], dialect)!;
        var parameters = new SqlParameters(dialect);
        var sql = template.Render(parameters, variable => variable.Kind == BindVariableKind.UserKey ? "42" : null);
        Assert.DoesNotContain("periodStart", sql);
        Assert.Equal(4, parameters.Bindings.Count);
        Assert.Equal(3, parameters.Bindings.Count(binding => binding.Value is null));
        Assert.Null(new BindVariableValues(DataSourceUser.Anonymous, null, DateTimeOffset.UtcNow, null).Bind(new(BindVariableKind.Report, "asOf"), dialect));
    }

    [Fact]
    public void A_data_source_lists_the_report_names_of_its_row_source_once_each()
    {
        var definition = new DataSourceDefinition { Key = Guid.NewGuid(), Alias = "cases", Name = "Cases", Connection = "Business", Source = Source, Access = DataSourceAccess.Public };
        Assert.Equal(["periodStart", "periodEnd"], definition.ReportNames());
        Assert.Empty((definition with { Source = "CASES" }).ReportNames());
    }

    [Fact]
    public void Publishing_a_data_source_refuses_a_report_value_as_an_insert_default()
    {
        var values = new Dictionary<string, object?> { ["alias"] = "cases", ["source"] = "CASES", ["access"] = "Public", ["insertDefaults"] = "SEEN_AT = :REPORT.asOf" };
        var errors = new List<string>();
        Assert.Null(DataSourceDefinition.Read(Guid.NewGuid(), "Cases", alias => values.GetValueOrDefault(alias), _ => [], errors));
        Assert.Equal("The insert default for SEEN_AT cannot use :REPORT.asOf: report parameters bind only in a row source.", Assert.Single(errors));
    }
}
