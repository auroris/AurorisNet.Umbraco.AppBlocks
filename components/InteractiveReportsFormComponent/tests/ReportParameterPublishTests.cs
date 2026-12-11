using System.Text.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Tests;
using AurorisNet.AppBlocks.Tests;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.InteractiveReportsFormComponent.Tests;

/// <summary>
/// What publishing refuses about a report block's parameters, its Parameters from and its Download only: AppBlocks' own checks, and
/// Interactive Reports' own messages through the report's compilation. A refusal that names another block is located on the follower.
/// </summary>
public sealed class ReportParameterPublishTests : IDisposable
{
    private const string Source = "SELECT ORDER_ID, CUSTOMER FROM ORDERS WHERE (:REPORT.customer IS NULL OR CUSTOMER = :REPORT.customer) AND :REPORT.periodStart IS NOT NULL";
    private readonly ServiceProvider provider;
    private readonly IServiceScope scope;
    private readonly AppBlocksValidator validator;

    public ReportParameterPublishTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IWebHostEnvironment>(new TestEnvironment());
        var orders = ReportBlockSupport.OrdersDatabase();
        services.AddInteractiveReports(configuration)
            .AddAppBlocksConnections(services, connections => connections.AddConnection("sample", _ => new SqliteConnection(orders)));
        services.AddScoped<FormResourceRegistry>();
        services.AddScoped<AppBlocksValidator>().AddShippedBlocks();
        provider = services.AddReportBlockSupport().BuildServiceProvider();
        scope = provider.CreateScope();
        validator = scope.ServiceProvider.GetRequiredService<AppBlocksValidator>();
        validator.LoadAsync().GetAwaiter().GetResult();
    }

    public void Dispose() { scope.Dispose(); provider.Dispose(); }

    private static readonly (string, string, string, string)[] Period = [("period", "Period", "Office dates", "thisMonth"), ("customer", "Text", "Customer", "")];

    [Fact]
    public void A_report_whose_parameters_bind_its_SQL_publishes()
        => Assert.Empty(Publish(Page(Report(Source, Period))));

    [Theory]
    [InlineData("ds0", "Text", "Customer", "", "", "Choose another name for Customer: names such as ds0 are AppBlocks' own parameters.")]
    [InlineData("count", "Number", "Count", "twelve", "", "Enter a number for the default of Count.")]
    [InlineData("count", "Number", "Count", "", "customers", "Only a text parameter can take its choices from a list of values.")]
    [InlineData("customer", "Text", "Customer", "Smith", "customers", "A parameter whose choices come from a list of values has no default.")]
    public void A_parameter_is_refused_with_AppBlocks_own_message(string name, string type, string label, string value, string list, string message)
    {
        var errors = Publish(Page(Report(Source, [("period", "Period", "Office dates", "thisMonth"), ("customer", "Text", "Customer", ""), (name, type, label, value)], list: list.Length > 0 ? name : null, listOfValues: list)));
        Assert.Contains(message, errors);
    }

    [Theory]
    [InlineData("other", "Period", "Other dates", "yesterday", "parameters.other.default: invalid default for parameter type")]
    [InlineData("asOf", "Date", "Cutoff", "", "parameters.asOf: parameter name conflicts with another binding")]
    [InlineData("Customer", "Text", "Again", "", "parameters.Customer: parameter name conflicts with another binding")]
    [InlineData("periodStart", "Date", "Start", "", "parameter name conflicts with another binding")]
    [InlineData("2nd", "Text", "Second", "", "parameters.2nd: invalid parameter name")]
    public void Interactive_Reports_own_refusals_reach_the_editor(string name, string type, string label, string value, string message)
    {
        var errors = Publish(Page(Report(Source, [.. Period, (name, type, label, value)])));
        Assert.Contains(errors, error => error.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_the_SQL_uses_that_no_parameter_binds_is_refused()
    {
        var errors = Publish(Page(Report(Source, [("customer", "Text", "Customer", "")])));
        Assert.Contains("The report's SQL uses :REPORT.periodStart, which none of its parameters binds. A period named p binds pFrom, pTo, pStart, pEnd, pStartSeconds, pEndSeconds and pEndMs, and every report with parameters binds asOf and asOfSeconds.", errors);
        // Without any parameters, too, and matched without regard to case.
        Assert.Contains(Publish(Page(Report(Source, []))), error => error.Contains(":REPORT.customer"));
        Assert.Empty(Publish(Page(Report(Source.Replace(":REPORT.periodStart", ":report.PERIODSTART"), Period))));
    }

    [Fact]
    public void A_starting_view_with_parameter_values_or_a_cutoff_is_refused()
    {
        foreach (var view in new[] { """{"parameters":{"customer":"Smith"}}""", """{"asOf":"2026-12-01T00:00:00Z"}""" })
        {
            var errors = Publish(Page(Report(Source, Period, ("initialState", view))));
            Assert.Contains("Capture the starting view without parameter values. Set defaults on the parameters.", errors);
        }
    }

    [Fact]
    public void A_follower_takes_its_sources_declarations_and_every_refusal_is_located_on_it()
    {
        var page = BlockPages.Empty();
        // The follower comes first in the document, as a page may place it.
        var source = Report(Source, Period, ("heading", "Summary"));
        var follower = Report("SELECT ORDER_ID FROM ORDERS WHERE CUSTOMER = :REPORT.customer AND :REPORT.asOfSeconds > 0", [], ("heading", "Orders CSV"),
            ("parameterSource", Key(source)), ("downloadOnly", "1"));
        Place(page, follower, source);
        Assert.Empty(Publish(page));

        Assert.Equal(["A report that takes its parameters from another declares none of its own."], Refusals(page, Key(follower), block => BlockPages.SetValue(block, "parameters", Parameters([("x", "Text", "X", "")]))));
        Assert.Equal(["Choose a report on this page for Parameters from."], Refusals(page, Key(follower), block => BlockPages.SetValue(block, "parameterSource", Guid.NewGuid().ToString())));
        Assert.Equal(["Choose another report for Parameters from: a report cannot follow itself."], Refusals(page, Key(follower), block => BlockPages.SetValue(block, "parameterSource", Key(follower))));
        // The source now refuses its own SQL too; the follower says what it lacks.
        Assert.Equal(["Summary has no parameters to share."], Refusals(page, Key(source), block => BlockPages.SetValue(block, "parameters", ""), at: Key(follower)));
        Assert.Contains("Summary follows another report. Choose the report that shows the parameter bar.",
            Refusals(page, Key(source), block => BlockPages.SetValue(block, "parameterSource", Key(follower)), at: Key(follower)));
        Assert.Contains("A download-only report needs a Heading: it labels the button.", Refusals(page, Key(follower), block => BlockPages.SetValue(block, "heading", "")));
        Assert.Equal(["A download-only report needs the download control."], Refusals(page, Key(follower), block => BlockPages.SetValue(block, "controls", "search sort")));
        Assert.Empty(Refusals(page, Key(follower), block => BlockPages.SetValue(block, "controls", "search download")));
        // The follower's SQL is checked against the source's declarations.
        Assert.Contains(Refusals(page, Key(follower), block => BlockPages.SetValue(block, "dataSource", Selection("SELECT ORDER_ID FROM ORDERS WHERE CUSTOMER = :REPORT.region"))),
            error => error.StartsWith("The report's SQL uses :REPORT.region", StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_of_values_must_offer_at_most_200_choices()
    {
        var parameters = new[] { new ReportParameterDeclaration("service", "Text", "Service", false, "", "services") };
        ListOfValuesDefinition List(int maximum) => new(Guid.NewGuid(), "services", "Services", new DataSourceDefinition {
            Key = Guid.NewGuid(), Alias = "services", Name = "Services", Connection = "sample", Source = "SERVICES", Access = DataSourceAccess.Public }, "LABEL", "CODE", maximum);
        var errors = new List<string>();
        ReportParameterDeclarations.Check(parameters, _ => List(200), errors);
        Assert.Empty(errors);
        ReportParameterDeclarations.Check(parameters, _ => List(201), errors);
        ReportParameterDeclarations.Check(parameters, _ => List(1000), errors);
        Assert.Equal(2, errors.Count(error => error == "Set Maximum rows to 200 or fewer on the list of values for Service; a parameter offers at most 200 choices."));
    }

    [Fact]
    public void Declarations_keep_their_order_and_a_number_default_is_a_JSON_number()
    {
        var declared = ReportParameterDeclarations.Read(Parameters([("period", "Period", "Office dates", "lastMonth"), ("limit", "Number", "Limit", "12.5"), ("on", "Date", "On", "today")]));
        var specs = ReportParameterDeclarations.Specs(declared, new List<string>())!;
        Assert.Equal(["period", "limit", "on"], specs.Keys);
        Assert.Equal(ReportParameterType.Period, specs["period"].Type);
        Assert.Equal(JsonValueKind.Number, specs["limit"].Default!.Value.ValueKind);
        Assert.Equal(12.5m, specs["limit"].Default!.Value.GetDecimal());
        Assert.Equal("today", specs["on"].Default!.Value.GetString());
        Assert.True(ReportParameterDeclarations.BindNames(specs).SetEquals(["period", "periodFrom", "periodTo", "periodStart", "periodEnd", "periodStartSeconds", "periodEndSeconds", "periodEndMs", "limit", "on", "asOf", "asOfSeconds"]));
    }

    [Fact]
    public void Choices_are_trimmed_without_empty_or_repeated_values_and_a_value_too_long_is_a_problem()
    {
        var choices = ReportParameterDeclarations.Choices([new("  A01 ", "Alpha"), new("", "Nothing"), new("   ", "Blank"), new("A01", "Again"), new("B02", " ")], out var problem)!;
        Assert.Null(problem);
        Assert.Equal(["A01", "B02"], choices.Select(c => c.Value));
        Assert.Equal(["Alpha", "B02"], choices.Select(c => c.Label));
        Assert.Null(ReportParameterDeclarations.Choices([new(" ", "Blank")], out problem));
        Assert.Null(problem);
        Assert.Null(ReportParameterDeclarations.Choices([new(new string('x', 201), "Long")], out problem));
        Assert.NotNull(problem);
    }

    private List<string> Publish(JsonNode page) => validator.Validate(page.ToJsonString()).ToList();

    /// <summary>The page's refusals after a change to one block that are located on <paramref name="at"/>, the changed block unless given.</summary>
    private List<string> Refusals(JsonNode page, string changed, Action<JsonNode> change, string? at = null)
    {
        var copy = JsonNode.Parse(page.ToJsonString())!;
        change(copy["contentData"]!.AsArray().Single(block => block!["key"]!.GetValue<string>() == changed)!);
        var problems = validator.EditorProblems(copy.ToJsonString());
        Assert.All(problems, problem => Assert.Single(problem.Locations));
        return problems.Where(problem => problem.Locations[0].Key == Guid.Parse(at ?? changed)).Select(problem => problem.Message).ToList();
    }

    private static JsonNode Page(JsonNode report)
    {
        var page = BlockPages.Empty();
        Place(page, report);
        return page;
    }

    private static void Place(JsonNode page, params JsonNode[] reports)
    {
        foreach (var report in reports)
        {
            page["contentData"]!.AsArray().Add(report);
            page["expose"]!.AsArray().Add(new JsonObject { ["contentKey"] = Key(report), ["culture"] = null, ["segment"] = null });
            BlockPages.Layout(page).Add(new JsonObject { ["contentKey"] = Key(report), ["columnSpan"] = 12, ["rowSpan"] = 1, ["areas"] = new JsonArray(), ["settingsKey"] = null });
        }
    }

    private static string Key(JsonNode block) => block["key"]!.GetValue<string>();

    private static string Selection(string sql) => JsonSerializer.Serialize(new { kind = "sql", connection = "sample", source = sql });

    private static JsonNode Report(string sql, (string Name, string Type, string Label, string Default)[] parameters, params (string Alias, string Value)[] values)
        => Report(sql, parameters, null, "", values);

    private static JsonNode Report(string sql, (string Name, string Type, string Label, string Default)[] parameters, string? list, string listOfValues, params (string Alias, string Value)[] values)
    {
        var block = new JsonObject { ["key"] = Guid.NewGuid().ToString(), ["contentTypeKey"] = BlockDefinitionKeys.Key("appReport").ToString(), ["values"] = new JsonArray() };
        BlockPages.SetValue(block, "dataSource", Selection(sql));
        BlockPages.SetValue(block, "heading", "Orders");
        if (parameters.Length > 0) BlockPages.SetValue(block, "parameters", Parameters(parameters, list, listOfValues));
        foreach (var (alias, value) in values) BlockPages.SetValue(block, alias, value);
        return block;
    }

    /// <summary>A Parameters block list value, as the backoffice saves it.</summary>
    internal static string Parameters((string Name, string Type, string Label, string Default)[] parameters, string? list = null, string listOfValues = "")
    {
        var value = new JsonObject { ["layout"] = new JsonObject { ["Umbraco.BlockList"] = new JsonArray() }, ["contentData"] = new JsonArray(), ["settingsData"] = new JsonArray(), ["expose"] = new JsonArray() };
        foreach (var (name, type, label, initial) in parameters)
        {
            var key = Guid.NewGuid().ToString();
            var item = new JsonObject { ["key"] = key, ["contentTypeKey"] = BlockDefinitionKeys.Key("appReportParameter").ToString(), ["values"] = new JsonArray() };
            BlockPages.SetValue(item, "name", name); BlockPages.SetValue(item, "type", type); BlockPages.SetValue(item, "label", label);
            if (initial.Length > 0) BlockPages.SetValue(item, "defaultValue", initial);
            if (name == list) BlockPages.SetValue(item, "listOfValues", listOfValues);
            value["contentData"]!.AsArray().Add(item);
            value["expose"]!.AsArray().Add(new JsonObject { ["contentKey"] = key, ["culture"] = null, ["segment"] = null });
            value["layout"]!["Umbraco.BlockList"]!.AsArray().Add(new JsonObject { ["contentKey"] = key, ["settingsKey"] = null });
        }
        return value.ToJsonString();
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Report parameter tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = SiteDiagnostics.CreateTempSubdirectory("app-report-parameters-").FullName;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
