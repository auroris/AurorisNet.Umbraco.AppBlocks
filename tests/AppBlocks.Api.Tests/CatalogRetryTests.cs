using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.Extensions.Logging.Abstractions;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Web;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The scoped catalogues read Umbraco's published cache once per scope. A read that throws is thrown to its caller, leaves nothing
/// that looks like an empty catalogue, and the next LoadAsync in the same scope reads again.
/// </summary>
public sealed class CatalogRetryTests
{
    [Fact]
    public async Task A_data_source_catalogue_rethrows_a_failed_read_and_reads_again_on_the_next_load()
    {
        var contexts = new FailingContexts(failures: 1);
        var catalog = Sources(contexts);

        var first = await Assert.ThrowsAsync<InvalidOperationException>(catalog.LoadAsync);
        Assert.Equal("The published cache is not available.", first.Message);
        Assert.Throws<NotLoadedException>(() => catalog.DataSources);

        await catalog.LoadAsync();
        Assert.Empty(catalog.DataSources);
        Assert.Equal(2, contexts.Calls);
        // A load that succeeded is kept for the rest of the scope.
        await catalog.LoadAsync();
        Assert.Equal(2, contexts.Calls);
    }

    [Fact]
    public async Task A_lists_catalogue_rethrows_a_failed_read_and_reads_again_on_the_next_load()
    {
        // The first read fails in the data source catalogue the lists catalogue loads first; the second in the lists' own read.
        var contexts = new FailingContexts(failures: 1);
        var sources = Sources(contexts);
        var catalog = new PublishedDataCatalog(contexts, null!, sources, null!, new PublishedDefinitionWarnings(NullLogger<PublishedDefinitionWarnings>.Instance),
            NullLogger<PublishedDataCatalog>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(catalog.LoadAsync);
        Assert.Throws<NotLoadedException>(() => catalog.Lists);

        contexts.FailOnCall(3);
        await Assert.ThrowsAsync<InvalidOperationException>(catalog.LoadAsync);
        Assert.Throws<NotLoadedException>(() => catalog.Lists);
        Assert.Throws<NotLoadedException>(() => catalog.FindList("anything"));
        Assert.Empty(sources.DataSources);

        await catalog.LoadAsync();
        Assert.Empty(catalog.Lists);
        Assert.Null(catalog.FindList("anything"));
        Assert.Equal(4, contexts.Calls);
    }

    [Fact]
    public async Task An_endpoint_catalogue_rethrows_a_failed_read_and_reads_again_on_the_next_load()
    {
        var contexts = new FailingContexts(failures: 0);
        var sources = Sources(contexts);
        var warnings = new PublishedDefinitionWarnings(NullLogger<PublishedDefinitionWarnings>.Instance);
        var data = new PublishedDataCatalog(contexts, null!, sources, null!, warnings, NullLogger<PublishedDataCatalog>.Instance);
        var catalog = new ApiEndpointCatalog(contexts, null!, null!, sources, data, null!, warnings, NullLogger<ApiEndpointCatalog>.Instance);
        // The data source catalogue reads first (call 1), then the endpoints' own read (call 2) fails.
        contexts.FailOnCall(2);
        await Assert.ThrowsAsync<InvalidOperationException>(catalog.LoadAsync);
        Assert.Throws<NotLoadedException>(() => catalog.Endpoints);
        Assert.Throws<NotLoadedException>(() => catalog.Find(["orders"]));

        await catalog.LoadAsync();
        Assert.Empty(catalog.Endpoints);
        Assert.Null(catalog.Find(["orders"]));
        Assert.Equal(3, contexts.Calls);
    }

    private static DataSourceCatalog Sources(IUmbracoContextFactory contexts)
        => new(contexts, null!, null!, null!, null!, [], NullLogger<DataSourceCatalog>.Instance);

    /// <summary>A published cache that throws on the calls a test names and is otherwise empty: a context without content.</summary>
    private sealed class FailingContexts : IUmbracoContextFactory
    {
        private readonly HashSet<int> failing = [];
        public FailingContexts(int failures) { for (var i = 1; i <= failures; i++) failing.Add(i); }

        public int Calls { get; private set; }
        public void FailOnCall(int call) => failing.Add(call);

        public UmbracoContextReference EnsureUmbracoContext()
        {
            Calls++;
            if (failing.Contains(Calls)) throw new InvalidOperationException("The published cache is not available.");
            return new UmbracoContextReference(TestStubs.Stub<IUmbracoContext>((_, _) => null), false, TestStubs.Stub<IUmbracoContextAccessor>((_, _) => null));
        }
    }
}
