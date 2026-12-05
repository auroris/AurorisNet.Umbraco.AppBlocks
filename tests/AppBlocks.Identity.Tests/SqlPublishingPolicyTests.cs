using AurorisNet.AppBlocks.Authentication;

namespace AurorisNet.AppBlocks.Tests;

public sealed class SqlPublishingPolicyTests
{
    [Fact]
    public void A_missing_access_policy_refuses_the_publish_and_names_AddAppBlocks()
    {
        // The policy is checked before the node or the signed-in user is read.
        var refusal = ((ApplicationAccessPolicy?)null).Refusal(null, null!, "Only administrators.");
        Assert.NotNull(refusal);
        Assert.Contains("not registered", refusal);
        Assert.Contains("AddAppBlocks", refusal);
    }
}
