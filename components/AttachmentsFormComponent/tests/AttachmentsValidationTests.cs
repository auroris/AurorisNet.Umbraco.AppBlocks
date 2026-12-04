using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class AttachmentsValidationTests
{
    [Fact]
    public void An_attachments_block_outside_a_form_requires_an_owner()
    {
        var validator = new AppBlocksValidator(new FormResourceRegistry([], []), plugins: [new AttachmentsBlockPlugin()]);
        var attachments = BlockPages.Empty();
        BlockPages.Layout(attachments).Add(BlockPages.Add(attachments, BlockDefinitionKeys.AttachmentsAlias, ("heading", "Files")));
        Assert.Contains("Place the Attachments block inside a form, or select the resource that owns the files.",
            validator.Validate(attachments.ToJsonString()));
    }
}
