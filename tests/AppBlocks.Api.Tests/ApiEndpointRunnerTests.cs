using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace AurorisNet.AppBlocks.Tests;

public sealed class ApiEndpointRunnerTests
{
    private static readonly DataSourceUser Owner = new("1001", "S-1-5-21-1", "jsmith", "jsmith@example.invalid", ["Buyers"], false);
    private static readonly DataSourceUser Other = new("1002", "S-1-5-21-2", "kjones", "kjones@example.invalid", ["Crew"], false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_declared_query_parameters_reach_the_handler_and_route_values_win(bool declareQuery)
    {
        var handler = new CaptureParameters();
        var runtime = new DataSourceRuntime(new Connections(), NullLogger<DataSourceRuntime>.Instance);
        var queries = new DataSourceQueries(runtime, new AnonymousUsers(), [], handlers: new DataSourceHandlers([handler]));
        var source = new DataSourceDefinition {
            Key = Guid.NewGuid(), Name = "Example", Alias = "example", Connection = "db", Source = "SELECT 1 AS Id",
            Access = DataSourceAccess.Public, Handler = handler.Alias,
        };
        var errors = new List<string>();
        var route = ApiRouteTemplate.Parse("example/:id", errors)!;
        var endpoint = new ApiEndpointDefinition(Guid.NewGuid(), "example", "Example", route, source, true,
            ApiEndpointShape.Collection, 10, [], declareQuery ? ["filter", "id"] : []);
        var runner = new ApiEndpointRunner(queries, NullLogger<ApiEndpointRunner>.Instance);
        var result = await runner.RunAsync(endpoint, new ClaimsPrincipal(new ClaimsIdentity()),
            new Dictionary<string, string> { ["id"] = "route-value" },
            new Dictionary<string, string> { ["FILTER"] = "allowed", ["ID"] = "query-value", ["undeclared"] = "refused" }, default);

        Assert.Equal(200, result.Status);
        Assert.NotNull(handler.Parameters);
        Assert.Equal("route-value", handler.Parameters["id"]);
        Assert.False(handler.Parameters.ContainsKey("undeclared"));
        Assert.Equal(declareQuery ? 2 : 1, handler.Parameters.Count);
        if (declareQuery) Assert.Equal("allowed", handler.Parameters["filter"]);
    }

    [Fact]
    public async Task A_class_can_answer_endpoint_reads_with_rows_of_its_own()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("api-endpoint-").FullName, "orders.db");
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE ORDERS (
                    ORDER_ID INTEGER PRIMARY KEY,
                    CUSTOMER VARCHAR(100) NOT NULL,
                    STATUS TEXT NOT NULL DEFAULT 'NEW',
                    OWNER TEXT NULL,
                    TOTAL NUMERIC NULL,
                    VERSION INTEGER NOT NULL DEFAULT 1,
                    CREATED_BY TEXT NULL);
                INSERT INTO ORDERS (CUSTOMER, STATUS, OWNER, TOTAL) VALUES ('Hangar Co', 'NEW', '1001', 10), ('Runway Ltd', 'CLOSED', '1001', 20);
                """;
            command.ExecuteNonQuery();
        }
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("OrdersDb", _ => new SqliteConnection($"Data Source={file};Pooling=False")));
        collection.AddSingleton<DataSourceRuntime>();
        using var services = collection.BuildServiceProvider();
        var runtime = services.GetRequiredService<DataSourceRuntime>();
        var handler = new CodeRows();
        var definition = Orders(handler, runtime).Definition;
        var queries = new DataSourceQueries(runtime, new Users(), [], null, new DataSourceHandlers([handler]));

        var errors = new List<string>();
        var endpoint = new AurorisNet.AppBlocks.Api.ApiEndpointDefinition(Guid.NewGuid(), "orders", "Orders", AurorisNet.AppBlocks.Api.ApiRouteTemplate.Parse("orders", errors)!, definition, true,
            AurorisNet.AppBlocks.Api.ApiEndpointShape.Collection, 10, [("ORDER_ID", true)], []);
        var runner = new AurorisNet.AppBlocks.Api.ApiEndpointRunner(queries, Microsoft.Extensions.Logging.Abstractions.NullLogger<AurorisNet.AppBlocks.Api.ApiEndpointRunner>.Instance);
        var answer = await runner.RunAsync(endpoint, Context(Owner).Member, new Dictionary<string, string>(), new Dictionary<string, string>(), default);
        Assert.Equal(200, answer.Status);
        var items = JsonSerializer.SerializeToElement(answer.Body).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("orderId").GetDecimal()).ToArray();
        Assert.Equal([99m, 2m, 1m], items);
        var over = await runner.RunAsync(endpoint with { MaximumRows = 1 }, Context(Owner).Member, new Dictionary<string, string>(), new Dictionary<string, string>(), default);
        Assert.Equal(422, over.Status);
        var single = await runner.RunAsync(endpoint with { Shape = AurorisNet.AppBlocks.Api.ApiEndpointShape.Single }, Context(Owner).Member, new Dictionary<string, string>(), new Dictionary<string, string>(), default);
        Assert.Equal("Code only", JsonSerializer.SerializeToElement(single.Body).GetProperty("customer").GetString());
    }

    [Fact]
    public async Task A_failed_read_tells_the_caller_only_that_it_failed_and_the_editors_Test_why()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("api-endpoint-").FullName, "orders.db");
        void Execute(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
        Execute("CREATE TABLE ORDERS (ORDER_ID INTEGER PRIMARY KEY, CUSTOMER TEXT NOT NULL); INSERT INTO ORDERS (CUSTOMER) VALUES ('Hangar Co'), ('Runway Ltd');");
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("OrdersDb", _ => new SqliteConnection($"Data Source={file};Pooling=False")));
        collection.AddSingleton<DataSourceRuntime>();
        using var services = collection.BuildServiceProvider();
        var source = new DataSourceDefinition { Key = Guid.NewGuid(), Name = "Orders", Alias = "orders", Connection = "OrdersDb", Source = "ORDERS", Access = DataSourceAccess.Public };
        var queries = new DataSourceQueries(services.GetRequiredService<DataSourceRuntime>(), new AnonymousUsers(), []);
        var endpoint = new ApiEndpointDefinition(Guid.NewGuid(), "orders", "Orders", ApiRouteTemplate.Parse("orders", new List<string>())!, source, true,
            ApiEndpointShape.Collection, 10, [], []);
        var runner = new ApiEndpointRunner(queries, NullLogger<ApiEndpointRunner>.Instance);
        var visitor = new ClaimsPrincipal(new ClaimsIdentity());
        var none = new Dictionary<string, string>();
        Assert.Equal(200, (await runner.RunAsync(endpoint, visitor, none, none, default)).Status);

        // More rows than the endpoint allows: the caller hears that much, and only the editor's Test hears the limit.
        var over = await runner.RunAsync(endpoint with { MaximumRows = 1 }, visitor, none, none, default);
        Assert.Equal(422, over.Status);
        Assert.Equal("""{"status":422,"title":"The result exceeds the row limit.","detail":null}""", JsonSerializer.Serialize(over.Body));
        var overTested = await runner.RunAsync(endpoint with { MaximumRows = 1 }, visitor, none, none, default, diagnostics: true);
        Assert.Contains("more than 1 rows", JsonSerializer.SerializeToElement(overTested.Body).GetProperty("detail").GetString());

        // The table goes after the source was planned, so the database refuses the statement: its words name the table, and stay in the log.
        Execute("DROP TABLE ORDERS");
        var failed = await runner.RunAsync(endpoint, visitor, none, none, default);
        Assert.Equal(500, failed.Status);
        Assert.Equal("""{"status":500,"title":"Internal Server Error"}""", JsonSerializer.Serialize(failed.Body));
        var tested = await runner.RunAsync(endpoint, visitor, none, none, default, diagnostics: true);
        Assert.Equal(500, tested.Status);
        Assert.Contains("ORDERS", JsonSerializer.SerializeToElement(tested.Body).GetProperty("detail").GetString());
    }

    /// <summary>Answers reads with rows of its own: what its C# rule decides, here the orders of the caller, read through its own SQL.</summary>
    private sealed class CodeRows : IDataSourceHandler
    {
        public string Alias => "orders.rules";
        public int Reads { get; private set; }
        public async ValueTask<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> ReadAsync(DataSourceOperation operation, CancellationToken ct)
        {
            Reads++;
            Assert.Equal(DataSourceAction.Query, operation.Action);
            Assert.NotNull(operation.Connection);
            if (operation.Context.Parameters?.GetValueOrDefault("engine") == "1") return null;
            var mine = await operation.Sql.QueryAsync("SELECT ORDER_ID, CUSTOMER, STATUS FROM ORDERS WHERE OWNER = :USER_KEY", ct: ct);
            // Column names in any case; a column the class leaves out is null; one the row source does not have is dropped.
            return [.. mine.Select(row => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> {
                    ["order_id"] = row["ORDER_ID"], ["CUSTOMER"] = "Code: " + row["CUSTOMER"], ["STATUS"] = row["STATUS"], ["EXTRA"] = 1 }),
                new Dictionary<string, object?> { ["ORDER_ID"] = 99L, ["CUSTOMER"] = "Code only" }];
        }
    }

    private static SqlDataSource Orders(IDataSourceHandler handler, DataSourceRuntime runtime, IDataSourcePolicy[]? policies = null, params (string Alias, object? Value)[] settings)
    {
        var source = new SqlDataSource(Definition(Values(settings)), runtime, new Users(), policies ?? [], null, new DataSourceHandlers([handler]));
        Assert.True(source.Problem is null, source.Problem);
        return source;
    }

    private static Dictionary<string, object?> Values(params (string Alias, object? Value)[] settings)
    {
        var values = new Dictionary<string, object?> {
            ["access"] = "Not public", ["alias"] = "orders", ["connection"] = "OrdersDb", ["source"] = "ORDERS", ["keyColumns"] = "ORDER_ID",
            ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1",
            ["mapping"] = """{ "status": { "readOnly": true } }""", ["handler"] = "orders.rules",
        };
        foreach (var (alias, value) in settings) values[alias] = value;
        return values;
    }

    private static DataSourceDefinition Definition(Dictionary<string, object?> values)
    {
        var errors = new List<string>();
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Orders", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        return definition;
    }

    private static FormExecutionContext Context(DataSourceUser user, Dictionary<string, string>? parameters = null) => new(
        new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, user.Key)], IdentityConstants.ApplicationScheme)),
        Guid.NewGuid(), Guid.NewGuid(), "1", Guid.NewGuid().ToString(), parameters);

    private sealed class Users : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct)
            => Task.FromResult(new[] { Owner, Other }.FirstOrDefault(u => u.Key == principal.FindFirstValue(ClaimTypes.NameIdentifier)));
    }

    private sealed class CaptureParameters : IDataSourceHandler
    {
        public string Alias => "capture";
        public IReadOnlyDictionary<string, string>? Parameters { get; private set; }
        public ValueTask<DataSourceOutcome> QueryAsync(DataSourceOperation operation, CancellationToken ct)
        {
            Parameters = operation.Context.Parameters;
            return ValueTask.FromResult(DataSourceOutcome.Continue);
        }
    }

    private sealed class AnonymousUsers : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => Task.FromResult<DataSourceUser?>(null);
    }

    private sealed class Connections : IApplicationConnectionFactory
    {
        public DbConnection CreateConnection(string name) => new SqliteConnection("Data Source=:memory:");
        public DatabaseDialect Dialect(string name) => DatabaseDialect.Sqlite;
        public void SetDetectedDialect(string name, DatabaseDialect dialect) { }
    }
}
