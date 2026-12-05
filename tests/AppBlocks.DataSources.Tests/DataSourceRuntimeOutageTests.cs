using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Run alone: a cached problem is rebuilt in the foreground when the process-wide application schema revision changes, which other
/// suites' connections do as they ensure their schemas.
/// </summary>
[CollectionDefinition("Plan cache timing", DisableParallelization = true)]
public sealed class PlanCacheTimingCollection;

/// <summary>How the plan cache behaves while a source's database is unreachable, and how it bounds its caches.</summary>
[Collection("Plan cache timing")]
public sealed class DataSourceRuntimeOutageTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly string root = SiteDiagnostics.CreateTempSubdirectory("data-source-outage-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task An_unavailable_source_keeps_its_problem_serving_while_it_retries_less_often_and_logs_only_changes_of_state()
    {
        var clock = new MovableTime(Start);
        var factory = new SwitchableConnections(Database()) { Failing = true, Delay = TimeSpan.FromMilliseconds(500) };
        var log = new ListLogger();
        var runtime = new DataSourceRuntime(factory, log, clock);
        var definition = Definition();

        // The first callers have nothing to serve: they wait for one build and share its problem.
        var first = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => runtime.Plan(definition))));
        Assert.Equal(1, factory.Created);
        Assert.Null(first[0].Plan);
        Assert.All(first, entry => Assert.Same(first[0], entry));
        Assert.Equal(Start + TimeSpan.FromSeconds(5), first[0].Expires);
        var warning = Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.IsType<InvalidOperationException>(warning.Exception);

        // Past its five seconds the problem keeps serving at once while one retry runs in the background.
        clock.Now += TimeSpan.FromSeconds(6);
        for (var i = 0; i < 3; i++) Assert.Same(first[0], runtime.Plan(definition));
        var second = await Rebuilt(runtime, definition, first[0]);
        Assert.Equal(2, factory.Created);
        Assert.Null(second.Plan);
        Assert.Equal(clock.Now + TimeSpan.FromSeconds(10), second.Expires);

        // A further failure waits twice as long again, and logs nothing new within the reminder interval.
        clock.Now += TimeSpan.FromSeconds(11);
        var third = await Rebuilt(runtime, definition, second);
        Assert.Equal(clock.Now + TimeSpan.FromSeconds(20), third.Expires);
        Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);

        // Some minutes later a failure logs a reminder, without the exception.
        clock.Now += TimeSpan.FromMinutes(5);
        var fourth = await Rebuilt(runtime, definition, third);
        Assert.Equal(clock.Now + TimeSpan.FromSeconds(40), fourth.Expires);
        var warnings = log.Entries.Where(entry => entry.Level == LogLevel.Warning).ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Null(warnings[1].Exception);
        Assert.Contains("still not available", warnings[1].Message);

        // The source comes back: its plan is built in the background, it returns to the normal minute and its recovery is logged.
        factory.Failing = false;
        clock.Now += TimeSpan.FromMinutes(1);
        var recovered = await Rebuilt(runtime, definition, fourth);
        Assert.NotNull(recovered.Plan);
        Assert.Equal(clock.Now + TimeSpan.FromMinutes(1), recovered.Expires);
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("available again"));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 60)]
    [InlineData(500, 60)]
    public void The_retry_interval_doubles_from_five_seconds_to_a_minute(int failures, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), DataSourceRuntime.RetryAfter(failures));

    [Fact]
    public async Task Concurrent_first_reads_of_a_definition_share_one_read_and_a_failed_read_is_not_kept()
    {
        var runtime = new DataSourceRuntime(new SwitchableConnections(Database()), new ListLogger(), new MovableTime(Start));
        var key = Guid.NewGuid();
        var reads = 0;
        var shared = new object();
        object? Read() { Interlocked.Increment(ref reads); Thread.Sleep(300); return shared; }
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => runtime.Definition<object>(key, DateTime.UnixEpoch, Read))));
        Assert.Equal(1, reads);
        Assert.All(results, result => Assert.Same(shared, result));

        var other = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => runtime.Definition<object>(other, DateTime.UnixEpoch, () => throw new InvalidOperationException()));
        Assert.Same(shared, runtime.Definition<object>(other, DateTime.UnixEpoch, () => shared));
    }

    [Fact]
    public void A_full_definition_cache_evicts_its_oldest_entries_when_none_has_expired()
    {
        var clock = new MovableTime(Start);
        var runtime = new DataSourceRuntime(new SwitchableConnections(Database()), new ListLogger(), clock);
        var keys = Enumerable.Range(0, 1002).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var key in keys)
        {
            clock.Now += TimeSpan.FromMilliseconds(1);
            runtime.Definition<object>(key, DateTime.UnixEpoch, () => new object());
        }
        var reads = 0;
        object? Counted() { reads++; return new object(); }
        // The newest is still cached; the oldest was evicted to make room, so it is read again.
        runtime.Definition<object>(keys[^1], DateTime.UnixEpoch, Counted);
        Assert.Equal(0, reads);
        runtime.Definition<object>(keys[0], DateTime.UnixEpoch, Counted);
        Assert.Equal(1, reads);
    }

    /// <summary>Asks for the plan until a background rebuild has replaced <paramref name="previous"/>.</summary>
    private static async Task<DataSourceRuntime.PlanEntry> Rebuilt(DataSourceRuntime runtime, DataSourceDefinition definition, DataSourceRuntime.PlanEntry previous)
    {
        var waited = Stopwatch.StartNew();
        while (ReferenceEquals(runtime.Plan(definition), previous) && waited.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(20);
        var rebuilt = runtime.Plan(definition);
        Assert.NotSame(previous, rebuilt);
        return rebuilt;
    }

    private string Database()
    {
        var file = Path.Combine(root, "outage.db");
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS TASKS (id INTEGER PRIMARY KEY, title TEXT NOT NULL)";
        command.ExecuteNonQuery();
        return $"Data Source={file};Pooling=False";
    }

    private static DataSourceDefinition Definition()
    {
        var errors = new List<string>();
        var values = new Dictionary<string, object?> { ["alias"] = "outage", ["access"] = "Public", ["source"] = "TASKS", ["keyColumns"] = "id", ["connection"] = "Outage" };
        var definition = DataSourceDefinition.Read(Guid.NewGuid(), "Outage", key => values.GetValueOrDefault(key), _ => [], errors);
        Assert.True(definition is not null, string.Join(" ", errors));
        return definition;
    }

    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        private long ticks = now.UtcTicks;
        public DateTimeOffset Now { get => new(Interlocked.Read(ref ticks), TimeSpan.Zero); set => Interlocked.Exchange(ref ticks, value.UtcTicks); }
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>SQLite connections that can be made to fail, as a database server that does not answer, each after a delay.</summary>
    private sealed class SwitchableConnections(string connectionString) : AurorisNet.AppBlocks.Connections.IApplicationConnectionFactory
    {
        private int created;
        private volatile bool failing;
        public int Created => Volatile.Read(ref created);
        public bool Failing { get => failing; set => failing = value; }
        public TimeSpan Delay { get; init; }
        public System.Data.Common.DbConnection CreateConnection(string name)
        {
            Interlocked.Increment(ref created);
            Thread.Sleep(Delay);
            return failing ? throw new InvalidOperationException("The server did not answer.") : new SqliteConnection(connectionString);
        }
        public AurorisNet.AppBlocks.Connections.DatabaseDialect Dialect(string name) => AurorisNet.AppBlocks.Connections.DatabaseDialect.Sqlite;
        public void SetDetectedDialect(string name, AurorisNet.AppBlocks.Connections.DatabaseDialect dialect) { }
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class ListLogger : ILogger<DataSourceRuntime>
    {
        private readonly ConcurrentQueue<LogEntry> entries = new();
        public IReadOnlyList<LogEntry> Entries => entries.ToArray();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => entries.Enqueue(new(logLevel, formatter(state, exception), exception));
    }
}
