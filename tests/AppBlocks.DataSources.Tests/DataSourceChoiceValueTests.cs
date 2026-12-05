using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class DataSourceChoiceValueTests : IDisposable
{
    private readonly string file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("choice-values-").FullName, "rows.db");
    private readonly ServiceProvider services;
    private readonly DataSourceRuntime runtime;
    private int created;

    public DataSourceChoiceValueTests()
    {
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE CHOICES (ID INTEGER PRIMARY KEY, LABEL TEXT NOT NULL); INSERT INTO CHOICES VALUES (1, 'One');";
            command.ExecuteNonQuery();
        }
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddTestConnections(connections => connections.AddConnection("ChoiceDb", _ => {
            Interlocked.Increment(ref created);
            return new SqliteConnection($"Data Source={file};Pooling=False");
        }));
        collection.AddSingleton<DataSourceRuntime>();
        services = collection.BuildServiceProvider();
        runtime = services.GetRequiredService<DataSourceRuntime>();
    }

    [Theory]
    [InlineData(FieldKinds.Date, "2024-01-15")]
    [InlineData(FieldKinds.Text, "2024-01-15 00:00:00")]
    public void A_choice_read_as_a_date_time_is_spelled_as_its_field_spells_it(string kind, string expected)
    {
        // Convert.ToString would give 01/15/2024 00:00:00, which no date field sends.
        Assert.Equal(expected, DataSourceQueries.ChoiceValue(new DateTime(2024, 1, 15), kind));
        Assert.Equal("01/15/2024 00:00:00", DataSourceQueries.ChoiceValue(new DateTime(2024, 1, 15)));
    }

    [Fact]
    public void Choice_values_follow_the_canonical_text_of_their_column_kind()
    {
        Assert.Equal("2024-01-15", DataSourceQueries.ChoiceValue("2024-01-15", FieldKinds.Date));
        Assert.Equal("09:30:00", DataSourceQueries.ChoiceValue(new TimeSpan(9, 30, 0), FieldKinds.Time));
        Assert.Equal("2024-01-15T09:00:00+00:00", DataSourceQueries.ChoiceValue(new DateTime(2024, 1, 15, 9, 0, 0), FieldKinds.DateTime, DataSourceDateTimes.Utc));
        Assert.Equal("3", DataSourceQueries.ChoiceValue(3L, FieldKinds.Number));
        // A number keeps its column's scale, as a field reading the same column does.
        Assert.Equal("3.00", DataSourceQueries.ChoiceValue(3.00m, FieldKinds.Number));
        Assert.Equal("north", DataSourceQueries.ChoiceValue("north", FieldKinds.Text));
        var id = Guid.NewGuid();
        Assert.Equal(id.ToString("D"), DataSourceQueries.ChoiceValue(id, FieldKinds.Text));
        // A checkbox column and a value its kind cannot read keep the plain text.
        Assert.Equal("1", DataSourceQueries.ChoiceValue(1L, FieldKinds.Checkbox));
        Assert.Equal("many", DataSourceQueries.ChoiceValue("many", FieldKinds.Number));
    }

    [Theory]
    [InlineData(DataSourceAccess.NotPublic, true)]
    [InlineData(DataSourceAccess.SpecificGroups, false)]
    public async Task A_caller_the_access_setting_refuses_is_refused_before_a_connection_opens(DataSourceAccess access, bool anonymous)
    {
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Alias = "choices", Name = "Choices", Connection = "ChoiceDb", Source = "CHOICES",
            Access = access, ReadGroups = ["Pilots"],
        };
        Assert.NotNull(runtime.Plan(definition).Plan);
        var user = anonymous ? DataSourceUser.Anonymous : new DataSourceUser("7", "sid", "visitor", "visitor@example.invalid", ["Visitors"], false);
        var principal = anonymous ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "7")], IdentityConstants.ApplicationScheme));
        var context = new FormExecutionContext(principal, Guid.NewGuid(), Guid.NewGuid(), "1");
        var before = created;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new DataSourceQueries(runtime, new Users(user), []).QueryAsync(definition, context));
        Assert.Equal(before, created);
    }

    [Fact]
    public async Task A_permitted_caller_still_reads_through_one_connection_shared_with_the_policies()
    {
        var definition = new DataSourceDefinition {
            Key = Guid.NewGuid(), Alias = "choices", Name = "Choices", Connection = "ChoiceDb", Source = "CHOICES", Access = DataSourceAccess.Public,
        };
        Assert.NotNull(runtime.Plan(definition).Plan);
        var policy = new SeeConnection();
        var context = new FormExecutionContext(new ClaimsPrincipal(new ClaimsIdentity()), Guid.NewGuid(), Guid.NewGuid(), "1");
        var result = await new DataSourceQueries(runtime, new Users(DataSourceUser.Anonymous), [policy]).QueryAsync(definition, context);
        Assert.Single(result.Rows);
        Assert.Equal(System.Data.ConnectionState.Open, policy.State);
    }

    private sealed class Users(DataSourceUser? user) : IDataSourceUserResolver
    {
        public Task<DataSourceUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct) => Task.FromResult(user);
    }

    private sealed class SeeConnection : IDataSourcePolicy
    {
        public System.Data.ConnectionState? State { get; private set; }
        public ValueTask<bool> IsAllowedAsync(DataSourceRequest request, CancellationToken ct)
        {
            State = request.Connection?.State;
            return ValueTask.FromResult(true);
        }
    }

    public void Dispose() => services.Dispose();
}
