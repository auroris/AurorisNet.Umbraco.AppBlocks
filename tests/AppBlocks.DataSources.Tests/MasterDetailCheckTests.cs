using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

// Hooks are async lambdas whether or not they await, so each test reads as the class it stands for.
#pragma warning disable CS1998

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The checks around a master/detail save and a row batch on SQLite: a check on the saved master before any row is written, the
/// parent a new row is held to, and a custom update or delete that changes no row.
/// </summary>
public sealed class MasterDetailCheckTests : IDisposable
{
    private static readonly DataSourceUser Owner = new("1001", "S-1-5-21-1", "jsmith", "jsmith@example.invalid", ["Buyers"], false);
    private readonly string file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("master-detail-check-").FullName, "orders.db");
    private readonly ServiceProvider services;
    private readonly DataSourceRuntime runtime;

    public MasterDetailCheckTests()
    {
        Execute("""
            CREATE TABLE ORDERS (ORDER_ID INTEGER PRIMARY KEY, CUSTOMER VARCHAR(100) NOT NULL);
            CREATE TABLE ORDER_LINES (
                LINE_ID INTEGER PRIMARY KEY,
                ORDER_ID INTEGER NOT NULL REFERENCES ORDERS (ORDER_ID),
                PRODUCT TEXT NOT NULL);
            INSERT INTO ORDERS (CUSTOMER) VALUES ('Hangar Co'), ('Runway Ltd');
            INSERT INTO ORDER_LINES (ORDER_ID, PRODUCT) VALUES (1, 'Paint');
            """);
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("OrdersDb", _ => new SqliteConnection($"Data Source={file};Pooling=False")));
        collection.AddSingleton<DataSourceRuntime>();
        services = collection.BuildServiceProvider();
        runtime = services.GetRequiredService<DataSourceRuntime>();
    }

    public void Dispose()
    {
        services.Dispose();
        try { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_check_on_the_saved_master_refuses_a_detail_batch_before_anything_commits()
    {
        var orders = Source(("alias", "orders"), ("source", "ORDERS"), ("keyColumns", "ORDER_ID"));
        var lines = Lines();
        FormRecord? seen = null;
        var refused = await orders.SaveWithDetailsAsync(null, Json(new { customer = "Locked" }), null,
            [Batch(lines, Create(new { product = "Bolt" })), Batch(lines, Create(new { product = "Nut" }))], Context(), async (written, _) => {
                seen = written;
                return 1;
            }, default);
        Assert.Equal((403, 1), (refused.Status, refused.Detail));
        Assert.Equal(403, refused.Refusal!.Status);
        // The check saw the master as written, with its new key, and the save rolled back with it.
        Assert.Equal("Locked", seen!.Values["customer"]);
        Assert.NotNull(seen.Key);
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM ORDERS WHERE CUSTOMER = 'Locked'"));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM ORDER_LINES WHERE PRODUCT IN ('Bolt', 'Nut')"));

        // An update is refused the same way and leaves the master as it was.
        var update = await orders.SaveWithDetailsAsync("1", Json(new { customer = "Changed" }), null, [Batch(lines, Create(new { product = "Bolt" }))], Context(),
            async (_, _) => 0, default);
        Assert.Equal((403, 0), (update.Status, update.Detail));
        Assert.Equal("Hangar Co", Scalar("SELECT CUSTOMER FROM ORDERS WHERE ORDER_ID = 1"));

        // A check that lets the save go on changes nothing about it.
        var saved = await orders.SaveWithDetailsAsync(null, Json(new { customer = "Open" }), null, [Batch(lines, Create(new { product = "Washer" }))], Context(),
            async (_, _) => null, default);
        Assert.Equal(200, saved.Status);
        Assert.Equal(1L, Scalar($"SELECT COUNT(*) FROM ORDER_LINES WHERE PRODUCT = 'Washer' AND ORDER_ID = {saved.Master.Record!.Key}"));

        // A position outside the save is the caller's mistake, and still commits nothing.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => orders.SaveWithDetailsAsync(null, Json(new { customer = "Wrong" }), null,
            [Batch(lines, Create(new { product = "Pin" }))], Context(), async (_, _) => 5, default));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM ORDERS WHERE CUSTOMER = 'Wrong'"));
    }

    [Fact]
    public async Task A_new_row_is_held_to_its_parent_and_its_backing_class_sees_the_parent()
    {
        DataSourceScope? parent = null;
        var handler = new DataSourceHandlerTests.Handler {
            Create = async operation => {
                parent = operation.Context.ParentScope;
                // A class that moves the new row to another order.
                if (Equals(operation.Values!["product"], "Moved")) operation.Values["orderId"] = "2";
                return DataSourceOutcome.Continue;
            },
        };
        var lines = Lines(handler);
        var scope = new DataSourceScope("orderId", "1");

        var kept = await lines.SaveRowsAsync(scope, [Create(new { product = "Bolt" })], Context(), 100, default);
        Assert.Equal(200, kept.Status);
        Assert.Equal(scope, parent);
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM ORDER_LINES WHERE PRODUCT = 'Bolt' AND ORDER_ID = 1"));

        var moved = await lines.SaveRowsAsync(scope, [Create(new { product = "Moved" })], Context(), 100, default);
        Assert.Equal((422, 0), (moved.Status, moved.Index));
        Assert.Contains("orderId", moved.Errors!.Keys);
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM ORDER_LINES WHERE PRODUCT = 'Moved'"));

        // In a master/detail save the parent is the master as written.
        var orders = Source(("alias", "orders"), ("source", "ORDERS"), ("keyColumns", "ORDER_ID"));
        var saved = await orders.SaveWithDetailsAsync(null, Json(new { customer = "Tower" }), null, [Batch(lines, Create(new { product = "Nut" }))], Context(), default);
        Assert.Equal(200, saved.Status);
        Assert.Equal(new DataSourceScope("orderId", saved.Master.Record!.Key!), parent);
    }

    [Fact]
    public async Task A_custom_update_or_delete_that_changes_no_row_is_a_conflict_and_writes_nothing()
    {
        var missing = Lines(("customStatements", """
            -- update
            UPDATE ORDER_LINES SET PRODUCT = :FIELD.product WHERE LINE_ID = :FIELD.lineId AND PRODUCT = 'Never'
            -- delete
            DELETE FROM ORDER_LINES WHERE LINE_ID = :FIELD.lineId AND PRODUCT = 'Never'
            """));
        Assert.Equal(409, (await missing.UpdateAsync("1", Json(new { product = "Changed" }), null, Context(), default)).Status);
        Assert.Equal(409, (await missing.DeleteAsync("1", null, Context(), default)).Status);
        Assert.Equal("Paint", Scalar("SELECT PRODUCT FROM ORDER_LINES WHERE LINE_ID = 1"));

        // The same statements that do reach the row work as before, and a block is not judged by its count.
        var working = Lines(("customStatements", """
            -- update
            UPDATE ORDER_LINES SET PRODUCT = :FIELD.product WHERE LINE_ID = :FIELD.lineId
            -- delete
            INSERT INTO ORDERS (CUSTOMER) VALUES ('deleted ' || :FIELD.lineId);
            DELETE FROM ORDER_LINES WHERE LINE_ID = :FIELD.lineId AND PRODUCT = 'Never'
            """));
        Assert.Equal(200, (await working.UpdateAsync("1", Json(new { product = "Changed" }), null, Context(), default)).Status);
        Assert.Equal("Changed", Scalar("SELECT PRODUCT FROM ORDER_LINES WHERE LINE_ID = 1"));
        Assert.Equal(204, (await working.DeleteAsync("1", null, Context(), default)).Status);
    }

    [Theory]
    [InlineData(false, "UPDATE T SET A = 1", 0, true)]
    [InlineData(false, "  delete from T", 0, true)]
    [InlineData(false, "/* note */ UPDATE T SET A = 1", 0, true)]
    [InlineData(false, "UPDATE T SET A = 1", 1, false)]
    [InlineData(false, "UPDATE T SET A = 1", -1, false)]
    [InlineData(true, "UPDATE V SET A = 1", 0, false)]
    [InlineData(false, "BEGIN UPDATE T SET A = 1; END;", 0, false)]
    [InlineData(false, "CALL orders_api.approve(1)", 0, false)]
    [InlineData(false, "INSERT INTO LOG (A) VALUES (1); DELETE FROM T", 0, false)]
    public void Only_a_plain_update_or_delete_on_a_table_is_judged_by_its_count(bool view, string statement, int count, bool nothing)
        => Assert.Equal(nothing, SqlDataSource.ChangedNothing(view, statement, count));

    [Fact]
    public void The_catalogue_description_leaves_the_sql_and_connection_to_administrators()
    {
        var lines = Lines();
        var full = Json(lines.Describe());
        Assert.Equal("OrdersDb", full.GetProperty("connection").GetString());
        Assert.Equal("ORDER_LINES", full.GetProperty("source").GetString());
        Assert.Equal(full.GetRawText(), Json(lines.Describe(administrator: true)).GetRawText());
        var editor = Json(lines.Describe(administrator: false));
        Assert.Equal(JsonValueKind.Null, editor.GetProperty("connection").ValueKind);
        Assert.Equal(JsonValueKind.Null, editor.GetProperty("source").ValueKind);
        // The pickers still get the columns and what the data source allows.
        Assert.Equal(3, editor.GetProperty("columns").GetArrayLength());
        Assert.True(editor.GetProperty("allowInsert").GetBoolean());
    }

    private SqlDataSource Lines(params (string Alias, object? Value)[] settings) => Lines(null, settings);

    private SqlDataSource Lines(IDataSourceHandler? handler, params (string Alias, object? Value)[] settings)
        => Source(handler, [("alias", "orders.lines"), ("source", "ORDER_LINES"), ("keyColumns", "LINE_ID"), ("handler", handler?.Alias), .. settings]);

    private SqlDataSource Source(params (string Alias, object? Value)[] settings) => Source(null, settings);

    private SqlDataSource Source(IDataSourceHandler? handler, params (string Alias, object? Value)[] settings)
    {
        var values = new Dictionary<string, object?> {
            ["access"] = "Not public", ["connection"] = "OrdersDb", ["allowInsert"] = "1", ["allowUpdate"] = "1", ["allowDelete"] = "1",
        };
        foreach (var (alias, value) in settings) values[alias] = value;
        var errors = new List<string>();
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Test", alias => values.GetValueOrDefault(alias), picked => picked.Split(','), errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        var source = new SqlDataSource(definition, runtime, new Users(), [], null, handler is null ? null : new DataSourceHandlers([handler]));
        Assert.True(source.Problem is null, source.Problem);
        return source;
    }

    private static DataSourceChange Create(object values) => new(RowOperation.Create, null, null, Json(values));

    private static DataSourceDetailBatch Batch(SqlDataSource source, params DataSourceChange[] changes)
        => new(Guid.NewGuid(), source, "orderId", changes, 100, Context());

    private static FormExecutionContext Context() => new(
        new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, Owner.Key)], IdentityConstants.ApplicationScheme)),
        Guid.NewGuid(), Guid.NewGuid(), "1", Guid.NewGuid().ToString());

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class Users : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct)
            => Task.FromResult(principal.FindFirstValue(ClaimTypes.NameIdentifier) == Owner.Key ? Owner : null);
    }
}
