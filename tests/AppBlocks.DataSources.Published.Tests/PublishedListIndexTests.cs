using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The published lists of a scope are read only as lookups need them, with the results an eager read gives.</summary>
public sealed class PublishedListIndexTests
{
    private static readonly DataSourceDefinition Source = new() {
        Key = Guid.NewGuid(), Name = "Regions", Alias = "regions", Connection = "TasksDb", Source = "REGIONS", Access = DataSourceAccess.Public,
    };

    private readonly List<Guid> read = [];
    private readonly List<(Guid Key, string Alias)> hidden = [];

    private PublishedListIndex.Candidate Candidate(Guid key, string alias, bool valid = true)
        => new(key, alias, () => { read.Add(key); return valid ? new ListOfValuesDefinition(key, alias, alias, Source, "NAME", "CODE") : null; },
            hiddenAlias => hidden.Add((key, hiddenAlias)));

    [Fact]
    public void A_lookup_by_alias_reads_only_the_lists_with_that_alias_up_to_the_first_that_reads()
    {
        Guid broken = Guid.NewGuid(), regions = Guid.NewGuid(), later = Guid.NewGuid(), colours = Guid.NewGuid();
        var index = new PublishedListIndex([Candidate(broken, "regions", valid: false), Candidate(regions, "Regions"), Candidate(later, "regions"), Candidate(colours, "colours")]);

        Assert.True(index.TryGetValue("REGIONS", out var found));
        Assert.Equal(regions, found.Key);
        Assert.Equal([broken, regions], read);
        Assert.Same(found, index.FindByKey(regions));
        Assert.Equal([broken, regions], read);

        Assert.False(index.ContainsKey("missing"));
        Assert.Equal([broken, regions], read);
        Assert.Null(index.FindByKey(broken));
        Assert.Null(index.FindByKey(Guid.NewGuid()));
        Assert.Empty(hidden);
    }

    [Fact]
    public void A_lookup_by_key_reads_that_list_alone_even_when_an_earlier_list_hides_its_alias()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        var index = new PublishedListIndex([Candidate(first, "regions"), Candidate(second, "regions")]);
        Assert.Equal(second, index.FindByKey(second)!.Key);
        Assert.Equal([second], read);
        Assert.Equal(first, index["regions"].Key);
    }

    [Fact]
    public void Enumerating_reads_every_list_once_in_tree_order_and_reports_each_hidden_alias()
    {
        Guid first = Guid.NewGuid(), broken = Guid.NewGuid(), duplicate = Guid.NewGuid(), colours = Guid.NewGuid();
        var index = new PublishedListIndex([Candidate(first, "regions"), Candidate(broken, "sizes", valid: false), Candidate(duplicate, "REGIONS"), Candidate(colours, "colours")]);

        Assert.Equal(["regions", "colours"], index.Keys);
        Assert.Equal(2, index.Count);
        Assert.Equal([(duplicate, "REGIONS")], hidden);
        Assert.Equal([first, broken, duplicate, colours], read);
        // Every list is read once, whatever is asked afterwards.
        Assert.Equal(first, index["Regions"].Key);
        Assert.False(index.TryGetValue("sizes", out _));
        Assert.Equal(4, read.Count);
        Assert.Single(hidden);
    }
}
