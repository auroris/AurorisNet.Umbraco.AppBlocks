using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Tabular;

internal sealed record TabularViewModel(TabularBlock Block, Guid Key, string Id, TagBuilder Heading, string Api,
    bool OwnedByForm, string KeyParameter, bool SignIn, bool MissingOwner, bool Anonymous, IReadOnlyList<FormField> Columns, string AddLabel, string SaveLabel);

internal sealed class TabularPresenter(FormResourceRegistry resources, IVariationContextAccessor variation, IConfiguration configuration,
    IOptions<TabularOptions> options, AppBlocksText text)
{
    public async Task<TabularViewModel> PrepareAsync(AppBlockView view, HttpContext http)
    {
        var item = view.Block;
        var block = TabularBlock.Read(item.Content, options.Value.MaxRows);
        var api = http.Request.PathBase + TabularEndpoints.Route(configuration) + "/" + view.Page.Key + "/" + item.ContentKey + view.CultureQuery(variation);
        var owner = block.OwnedByForm ? view.Form?.Resource : await resources.FindAsync(block.OwnerResource!);
        var source = await resources.FindAsync(block.DataSource) as SqlDataSource;
        var signIn = !view.Admitted || view.Anonymous && (owner is not null && FormResourceAccess.Refusal(owner, http.User) is not null || source?.AllowsAnonymousRead != true);
        var id = "tabular-" + item.ContentKey.ToString("N");
        var heading = view.Heading("ah-tabular__title", id, block.Heading);
        var columns = source is null ? block.Fields.Select(name => new FormField(name, name, "text")).ToArray() : block.Columns(source.Fields);
        return new(block, item.ContentKey, id, heading, api, block.OwnedByForm && view.Form is not null, view.Form?.KeyParameter ?? "id",
            signIn, block.OwnedByForm && view.Form is null, view.Anonymous, columns,
            block.AddLabel == TabularBlock.DefaultAddLabel ? text["tabularAddRow", TabularBlock.DefaultAddLabel] : block.AddLabel,
            block.SaveLabel == TabularBlock.DefaultSaveLabel ? text["tabularSaveRows", TabularBlock.DefaultSaveLabel] : block.SaveLabel);
    }
}
