using AurorisNet.AppBlocks.InteractiveReports.Reports;
using AurorisNet.AppBlocks.Testing;
using InteractiveReport.Core.SavedReports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>What looking for the saved-view table costs while it cannot be used: an outage, many requests at once, a store made per scope.</summary>
public sealed partial class SavedViewStoreTests
{
    [Fact]
    public async Task A_connection_that_cannot_be_opened_is_not_tried_again_for_a_few_seconds()
    {
        const string unreachable = "Host=127.0.0.1;Port=1;Database=nothing;Username=someone;Password=never-shown;Timeout=1";
        var clock = new Clock();
        var opened = 0;
        await using var site = Site(unreachable, text => { Interlocked.Increment(ref opened); return new NpgsqlConnection(text); }, time: clock);

        Assert.False(await site.Store.ReadyAsync());
        var first = Volatile.Read(ref opened);
        Assert.NotEqual(0, first);

        // Every report render asks; none of them opens a connection until the wait is over.
        for (var i = 0; i < 5; i++) Assert.Empty(await site.Store.ListFamily("tasks"));
        Assert.False(await site.Store.ReadyAsync());
        Assert.Equal(first, Volatile.Read(ref opened));

        clock.Advance(SavedViewStore.UnreachableRetry + TimeSpan.FromSeconds(1));
        Assert.False(await site.Store.ReadyAsync());
        Assert.True(Volatile.Read(ref opened) > first);
        // Still said once.
        Assert.Single(site.Warnings);
    }

    [Fact]
    public async Task Requests_that_ask_at_the_same_time_share_one_look()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("saved-views-").FullName, "views.db");
        await Run(file, "CREATE TABLE OTHER (ID INTEGER)");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        ThreadPool.GetMinThreads(out var workers, out var io);
        // Enough threads that every request arrives while the first look is held open, rather than as the pool grows.
        ThreadPool.SetMinThreads(Math.Max(workers, 32), io);
        try
        {
            var opened = 0;
            using var gate = new ManualResetEventSlim(true);
            await using var site = Site($"Data Source={file};Pooling=False", text => {
                Interlocked.Increment(ref opened);
                gate.Wait(TimeSpan.FromSeconds(30));
                return new SqliteConnection(text);
            });
            Assert.False(await site.Store.ReadyAsync());
            var one = Volatile.Read(ref opened);
            Assert.NotEqual(0, one);

            const int requests = 8;
            Interlocked.Exchange(ref opened, 0);
            gate.Reset();
            var asks = Enumerable.Range(0, requests).Select(_ => Task.Run(() => site.Store.ReadyAsync())).ToArray();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Volatile.Read(ref opened) == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
            await Task.Delay(300);
            gate.Set();

            Assert.All(await Task.WhenAll(asks), ready => Assert.False(ready));
            Assert.True(Volatile.Read(ref opened) < requests * one, $"{Volatile.Read(ref opened)} connections for {requests} requests; one look takes {one}.");
            Assert.Single(site.Warnings);
        }
        finally
        {
            ThreadPool.SetMinThreads(workers, io);
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Stores_made_for_each_scope_share_what_is_known_about_the_table()
    {
        var file = Path.Combine(SiteDiagnostics.CreateTempSubdirectory("saved-views-").FullName, "views.db");
        await Run(file, "CREATE TABLE OTHER (ID INTEGER)");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        await using var site = Site($"Data Source={file};Pooling=False", text => new SqliteConnection(text));
        var readiness = new SavedViewReadiness();
        SavedViewStore Scoped() => new(site.Provider.GetRequiredService<ISavedReportStore>(), site.Catalog, site.Connections,
            site.Provider.GetRequiredService<ILogger<SavedViewStore>>(), null, null, readiness);

        // A store made for each request still says why once.
        for (var i = 0; i < 3; i++) Assert.False(await Scoped().ReadyAsync());
        Assert.Single(site.Warnings);

        var script = (await site.Setup.ScriptAsync(default))!;
        File.SetAttributes(file, FileAttributes.Normal);
        await Run(file, script);
        Assert.True(await Scoped().ReadyAsync());

        // Once found, the table is known to the next request's store, which does not look again: it finds out from a read that fails.
        await Run(file, "DROP TABLE IR_SAVED_REPORTS");
        var next = Scoped();
        Assert.True(await next.ReadyAsync());
        Assert.Empty(await next.ListFamily("tasks"));
    }
}
