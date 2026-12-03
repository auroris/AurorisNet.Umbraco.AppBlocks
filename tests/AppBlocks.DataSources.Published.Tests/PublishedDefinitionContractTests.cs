using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Tests;

public sealed class PublishedDefinitionContractTests
{
    [Fact]
    public void Owned_SQL_data_source_round_trips_through_the_published_definition_reader()
    {
        var group = Guid.NewGuid();
        var spec = new Setup.SqlDataSourceSpec("orders", "OrdersDb", "orders", DataSourceAccess.SpecificGroups) {
            KeyColumns = ["id"], ReadGroups = [group], WriteGroups = [group], AllowUpdate = true,
            Concurrency = DataSourceConcurrency.Checksum, DateTimes = DataSourceDateTimes.Utc,
        };
        var node = Setup.OwnedNodes.SqlDataSource(Guid.NewGuid(), "Orders", Guid.NewGuid(), spec);
        var problems = new List<string>();
        var definition = DataSourceDefinition.Read(node.Key, node.Name, alias => node.Values.GetValueOrDefault(alias),
            picked => picked == group.ToString() ? ["staff"] : null, problems);
        Assert.Empty(problems);
        Assert.NotNull(definition);
        Assert.Equal(spec.Access, definition.Access);
        Assert.Equal(spec.KeyColumns, definition.KeyColumns);
        Assert.Equal(["staff"], definition.WriteGroups);
        Assert.True(definition.AllowUpdate);
        Assert.Equal(spec.Concurrency, definition.Concurrency);
        Assert.Equal(spec.DateTimes, definition.DateTimes);
    }
}
