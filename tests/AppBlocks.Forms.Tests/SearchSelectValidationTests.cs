using System.Net;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

public sealed class SearchSelectValidationTests
{
    [Fact]
    public void Only_a_single_selection_can_bind_to_a_numeric_field()
    {
        Assert.True(AppBlocksValidator.Compatible(BlockDefinitionKeys.SearchSelectAlias, new("id", "Id", "number"), true));
        Assert.False(AppBlocksValidator.Compatible(BlockDefinitionKeys.SearchSelectAlias, new("ids", "Ids", "number"), true, true));
        Assert.False(AppBlocksValidator.Compatible(BlockDefinitionKeys.SearchSelectAlias, new("ids", "Ids", "number"), true, true, true));
        Assert.True(AppBlocksValidator.Compatible(BlockDefinitionKeys.SearchSelectAlias, new("unit", "Unit", "text"), false, false, true));
    }

}
