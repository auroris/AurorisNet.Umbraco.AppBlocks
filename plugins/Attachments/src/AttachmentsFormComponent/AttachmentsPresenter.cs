using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Attachments;

internal sealed record AttachmentsViewModel(AttachmentBlock Block, string Id, TagBuilder Heading, string Api, bool OwnedByForm,
    string KeyParameter, bool SignIn, bool MissingOwner, bool Anonymous, bool NewUploads);

internal sealed class AttachmentsPresenter(IOptions<AttachmentSettings> settings, IVariationContextAccessor variation,
    IConfiguration configuration, FormResourceRegistry resources)
{
    public async Task<AttachmentsViewModel> PrepareAsync(AppBlockView view, HttpContext http)
    {
        var item = view.Block;
        var block = AttachmentBlock.Read(item.Content, settings.Value);
        var api = http.Request.PathBase + AttachmentEndpoints.Route(configuration) + "/" + view.Page.Key + "/" + item.ContentKey + view.CultureQuery(variation);
        var owner = block.OwnedByForm ? view.Form?.Resource : await resources.FindAsync(block.OwnerResource!);
        var signIn = !view.Admitted || view.Anonymous && owner is not null && FormResourceAccess.Refusal(owner, http.User) is not null;
        var id = "attachments-" + item.ContentKey.ToString("N");
        var newUploads = false;
        if (!signIn && block.OwnedByForm && view.Form is { } form && !form.IsReadOnly(item) && string.IsNullOrWhiteSpace(http.Request.Query[form.KeyParameter].ToString()))
        {
            try
            {
                newUploads = await AttachmentAccess.AllowsNewUploadsAsync(block, form, http.User, view.Page.Key, item.ContentKey,
                    FormRequestValues.Parameters(http.Request.Query), http.RequestAborted, settings.Value);
            }
            // A failed initial load is reported by the form. The block can still follow a saved record.
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        return new(block, id, view.Heading("ah-attachments__title", id, block.Heading), api, block.OwnedByForm && view.Form is not null,
            view.Form?.KeyParameter ?? "id", signIn, block.OwnedByForm && view.Form is null, view.Anonymous, newUploads);
    }
}
