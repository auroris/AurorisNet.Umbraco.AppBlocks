using Umbraco.Cms.Core.Composing;

namespace AurorisNet.AppBlocks.Attachments;

[ComposeAfter(typeof(AppBlocksComposer))]
public sealed class AttachmentsComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder) => builder.AddAttachments();
}
