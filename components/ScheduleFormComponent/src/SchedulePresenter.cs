using System.Globalization;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Schedules;

internal sealed record ScheduleViewModel(ScheduleSettings Settings, ScheduleOptions Limits, ScheduleWindow Window, string Id, TagBuilder Heading,
    bool SignIn, ScheduleLayout? Layout, string? Problem, CultureInfo Culture, string Path, IQueryCollection Query, AppBlocksText Text)
{
    public bool Days => Window.Scale == ScheduleScale.Days;
    // A site's text with {0}-style places; one whose places do not match falls back to the English, so a typo never breaks the page.
    public string Format(string textId, string english, params object[] values)
    {
        try { return string.Format(Culture, Text[textId, english], values); }
        catch (FormatException) { return string.Format(Culture, english, values); }
    }
    public string Date(DateOnly date) => date.ToString("d MMMM yyyy", Culture);
    public string Range(ScheduleWindow shown) => Format("scheduleWindow", "{0} to {1}", Date(shown.From), Date(shown.To));
    public string Moment(DateTime moment) => Days && moment.TimeOfDay == TimeSpan.Zero ? moment.ToString("d MMM yyyy", Culture) : moment.ToString("d MMM yyyy HH:mm", Culture);
    public string Weekday(DateTime date) { var name = date.ToString("ddd", Culture).TrimEnd('.'); return name.Length > 2 ? name[..2] : name; }
    // The same page with another window: every other parameter stays, so a form's record or a filter is kept.
    public string Address(ScheduleWindow? target)
    {
        var query = Query.Where(p => !p.Key.Equals(ScheduleWindow.FromParameter, StringComparison.OrdinalIgnoreCase) && !p.Key.Equals(ScheduleWindow.ToParameter, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p => p.Key, p => (string?)p.Value.ToString());
        if (target is not null)
        {
            query[ScheduleWindow.FromParameter] = target.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            query[ScheduleWindow.ToParameter] = target.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return QueryHelpers.AddQueryString(Path, query);
    }
    public string When(ScheduleBar bar) => bar.EndsAt is { } end ? Format("scheduleBarRange", "{0} to {1}", Moment(bar.StartsAt), Moment(end))
        : bar.OpenEnded ? Format("scheduleBarOnward", "{0} onward", Moment(bar.StartsAt)) : Moment(bar.StartsAt);
    public string Details(ScheduleRow row, ScheduleBar bar) => $": {row.Label}, {When(bar)}{(bar.Kind is null ? "" : ", " + bar.Kind)}";
    public string KindClass(int index) => index > 0 ? " app-schedule-kind-" + ((index - 1) % 8 + 1) : "";
    // A bar's own colours win over its kind's, so a bar with a colour carries no kind class; the legend keeps the kind's.
    public string BarClass(ScheduleBar bar) => "app-schedule-bar" + (bar.Color is null ? KindClass(bar.KindIndex) : "")
        + (bar.OpenEnded ? " app-schedule-bar--open" : "") + (bar.ClippedStart ? " app-schedule-bar--clipped-start" : "") + (bar.ClippedEnd ? " app-schedule-bar--clipped-end" : "");
    public string BarStyle(ScheduleBar bar) => FormattableString.Invariant($"--ah-span: {bar.Span}; --ah-lane: {bar.Lane}")
        + (bar.Color is null ? "" : $"; --ah-bar: {bar.Color}") + (bar.TextColor is null ? "" : $"; --ah-bar-text: {bar.TextColor}");
    public string? RowStyle(ScheduleRow row) => row.Color is null && row.TextColor is null ? null
        : (row.Color is null ? "" : $"--ah-row: {row.Color};") + (row.TextColor is null ? "" : $" --ah-row-text: {row.TextColor};");
    // A marked column takes its marker's colour, or its kind's through the kind class, and shades itself with it.
    public string ColumnClass(ScheduleColumn column) => (column.IsWeekend ? " app-schedule-col--weekend" : "") + (column.IsToday ? " app-schedule-col--today" : "")
        + (column.Marker is { } marker ? " app-schedule-col--marked" + (marker.Color is null ? KindClass(marker.KindIndex) : "") : "");
    public string? ColumnStyle(ScheduleColumn column) => column.Marker?.Color is { } color ? $"--ah-mark: {color}" : null;
}

internal sealed class SchedulePresenter(IVariationContextAccessor variation, IOptions<ScheduleOptions> options, ScheduleQueries queries, AppBlocksText text)
{
    public async Task<ScheduleViewModel> PrepareAsync(AppBlockView view, HttpContext http)
    {
        var item = view.Block;
        var settings = ScheduleSettings.Read(item.Content, variation.VariationContext?.Culture, http.Request.PathBase);
        var limits = options.Value;
        var parameters = FormRequestValues.Parameters(http.Request.Query);
        var window = ScheduleWindow.Resolve(settings, parameters, DateTime.Now, limits);
        var signIn = !view.Admitted || view.Anonymous && !await queries.AllowsAnonymousReadAsync(settings);
        ScheduleLayout? layout = null;
        string? problem = null;
        if (!signIn)
        {
            var data = await queries.LoadAsync(settings, window, http.User, view.Page.Key, item.ContentKey, parameters, http.RequestAborted);
            problem = data.Problem;
            if (problem is null)
                layout = ScheduleLayout.Build(window, data.Rows!, data.Bars!, settings.LinkTemplate, http.Request.PathBase, settings.HideEmptyRows, limits.Weekend);
        }
        var id = "schedule-" + item.ContentKey.ToString("N");
        return new(settings, limits, window, id, view.Heading("ah-schedule__title", id, settings.Heading), signIn, layout, problem,
            CultureInfo.CurrentUICulture, http.Request.PathBase + http.Request.Path, http.Request.Query, text);
    }
}
