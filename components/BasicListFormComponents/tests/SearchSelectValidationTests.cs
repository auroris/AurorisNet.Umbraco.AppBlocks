using AurorisNet.AppBlocks.BasicListFormComponents;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

public sealed class SearchSelectValidationTests
{
    [Fact]
    public void Only_a_single_selection_can_bind_to_a_numeric_field()
    {
        var search = ListFieldBlock.All.Single(block => block.Alias == BlockDefinitionKeys.SearchSelectAlias);
        Assert.True(search.Accepts(new("id", "Id", "number"), new TestSettings(("listOfValues", "ids"))));
        Assert.False(search.Accepts(new("ids", "Ids", "number"), new TestSettings(("listOfValues", "ids"), (AppBlockField.MultipleAlias, "1"))));
        Assert.False(search.Accepts(new("ids", "Ids", "number"), new TestSettings(("listOfValues", "ids"), (AppBlockField.MultipleAlias, "1"), (AppBlockField.FreeTextAlias, "1"))));
        Assert.True(search.Accepts(new("unit", "Unit", "text"), new TestSettings((AppBlockField.FreeTextAlias, "1"))));
    }

}
