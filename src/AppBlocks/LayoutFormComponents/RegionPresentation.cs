using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.LayoutFormComponents;

internal sealed record RegionPresentation(string Id, string? Title, bool Collapsible, AppBlockItems? Children)
{
    public static RegionPresentation Prepare(AppBlockView view)
    {
        var item = view.Block;
        var title = item.Content.Value<string>("heading");
        if (string.IsNullOrWhiteSpace(title)) title = null;
        var collapsible = title is not null && item.Settings?.Value<bool>("collapsible") == true;
        var level = Math.Clamp(view.HeadingLevel, 2, 6);
        var childLevel = title is null ? level : Math.Min(level + 1, 6);
        var area = item.Areas.FirstOrDefault();
        var children = area is null ? null : new AppBlockItems(view.Page, area, area.ColumnSpan, view.Form, view.MemberId, childLevel, view.Variables);
        return new("region-" + item.ContentKey.ToString("N"), title, collapsible, children);
    }
}
