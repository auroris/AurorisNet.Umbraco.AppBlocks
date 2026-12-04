using System.Text.Json;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.DocumentOutput;
using AurorisNet.AppBlocks.Publishing;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Forms;

internal sealed record FormBlockView(FormMarkup? Form = null, string? SignInAnchor = null, string? Problem = null);
internal sealed record FormMarkup(AppBlockView View, FormDefinition Definition, bool Panel, string? Heading, int ChildHeadingLevel,
    string Anchor, string LabelPosition, string? ClientRules, string Api, string? PrintUrl, string ReturnUrl, bool DefaultActions);

internal sealed class FormBlockPresenter(FormResourceRegistry resources, PublishedDataCatalog definitions, IEnumerable<IAppBlockPlugin> plugins,
    BlockConditions conditions, ApplicationAccessPolicy access, IVariationContextAccessor variation, IConfiguration configuration, IAppDocumentLinks? documents = null)
{
    public async Task<FormBlockView> PrepareAsync(AppBlockView view, HttpContext http)
    {
        var item = view.Block;
        var block = item.Content;
        var query = view.CultureQuery(variation);
        var culture = query.Length > 0 ? variation.VariationContext?.Culture : null;
        string? problem = null;
        var definition = await FormDefinition.ResolveAsync(view.Page, item.ContentKey, resources, definitions, culture, plugins, reason => problem = reason);
        if (definition is null)
        {
            if (problem is null || http.Response.HasStarted || await access.BackOfficeAdministratorAsync(http) is null) return new();
            http.KeepOutOfCaches();
            return new(Problem: problem);
        }
        Task<FormResult?>? initial = null;
        Task<FormResult?> Load() => initial ??= FormAccess.LoadForPageAsync(definition, http.User, http);
        var anchor = FormDefinition.Anchor(item.ContentKey);
        if (view.Anonymous && (await Load())?.Status is 401 or 403) return new(SignInAnchor: anchor);
        definition = await conditions.ForFormAsync(definition, http.User, async () => (await Load())?.Record, rendering: true, http.RequestAborted);
        var heading = block.Value<string>("heading") is { } title && !string.IsNullOrWhiteSpace(title) ? title : null;
        var print = !view.Anonymous && block.Value<IPublishedContent>("paperReport") is { } paper ? documents?.Url(paper.Key, http.Request.PathBase) : null;
        return new(new FormMarkup(view, definition, block.Value<bool>("sidePanel"), heading, heading is null ? view.HeadingLevel : view.HeadingLevel + 1,
            anchor, string.Equals(block.Value<string>("labelPosition")?.Trim(), "left", StringComparison.OrdinalIgnoreCase) ? "left" : "top",
            definition.ClientRules.Any() ? JsonSerializer.Serialize(definition.ClientRules, JsonSerializerOptions.Web) : null,
            http.Request.PathBase + AppBlocksRoutes.Under(configuration, $"forms/{view.Page.Key}/{item.ContentKey}") + query,
            print, definition.ReturnUrl(http.Request.PathBase), !AppBlockContent.Flatten(item.Areas.SelectMany(area => area)).Any(child => child.Content.ContentType.Alias == "appActions")));
    }
}
