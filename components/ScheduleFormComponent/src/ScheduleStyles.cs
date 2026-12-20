using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AurorisNet.AppBlocks.Schedules;

/// <summary>
/// The geometry and colours of one schedule as a stylesheet, so its markup carries no style attribute for a nonce-based
/// Content Security Policy to block. Every bar and every row gets an id, and a rule under that id sets the custom
/// properties schedule.css reads: a bar's span, lane and colours, a row's lane count and colours. A column whose marker has
/// a colour of its own carries <c>data-column</c>, and one rule under the schedule's id shades its cells.
/// </summary>
/// <remarks>
/// The stylesheet holds only what this class writes: ids made of the schedule's id and a counter, whole numbers in the
/// invariant culture, and colours that are a hex value or a name of letters only. Anything else in a colour is dropped and
/// the default colour stays, so a value from a database row never writes CSS of its own, even if the layout let it through.
/// </remarks>
internal sealed partial class ScheduleStyles
{
    private readonly Dictionary<object, string> ids = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> columns = [];

    private ScheduleStyles(string css) => Css = css;

    /// <summary>The rules, without the style element around them; empty when nothing needs a rule.</summary>
    public string Css { get; private set; }

    /// <summary>The id of a bar or a row of the layout the styles were built from; null for anything else.</summary>
    public string? Id(ScheduleBar bar) => ids.GetValueOrDefault(bar);

    /// <inheritdoc cref="Id(ScheduleBar)"/>
    public string? Id(ScheduleRow row) => ids.GetValueOrDefault(row);

    /// <summary>The <c>data-column</c> value of a column whose cells a rule shades, or null for a column without one.</summary>
    public string? Column(ScheduleColumn column) => columns.Contains(column.Index) ? column.Index.ToString(CultureInfo.InvariantCulture) : null;

    public static ScheduleStyles Build(string scheduleId, ScheduleLayout? layout)
    {
        var styles = new ScheduleStyles("");
        if (layout is null || !SafeId().IsMatch(scheduleId)) return styles;
        var css = new StringBuilder();
        var rows = 0; var bars = 0;
        foreach (var column in layout.Columns)
        {
            if (Color(column.Marker?.Color) is not { } mark) continue;
            styles.columns.Add(column.Index);
            Rule(css, $"#{scheduleId} [data-column=\"{Number(column.Index)}\"]", [("--ah-mark", mark)]);
        }
        foreach (var row in layout.Markers.Concat(layout.Groups.SelectMany(group => group.Rows)))
        {
            var rowId = $"{scheduleId}-row-{Number(++rows)}";
            styles.ids[row] = rowId;
            Rule(css, "#" + rowId, [("--ah-lanes", row.Lanes == 1 ? null : Number(row.Lanes)), ("--ah-row", Color(row.Color)), ("--ah-row-text", Color(row.TextColor))]);
            foreach (var bar in row.Bars)
            {
                var barId = $"{scheduleId}-bar-{Number(++bars)}";
                styles.ids[bar] = barId;
                Rule(css, "#" + barId, [("--ah-span", bar.Span == 1 ? null : Number(bar.Span)), ("--ah-lane", bar.Lane == 0 ? null : Number(bar.Lane)),
                    ("--ah-bar", Color(bar.Color)), ("--ah-bar-text", Color(bar.TextColor))]);
            }
        }
        styles.Css = css.ToString();
        return styles;
    }

    /// <summary>A colour a stylesheet can hold: <c>#rgb</c> to <c>#rrggbbaa</c>, or a name of 3 to 30 letters; null otherwise.</summary>
    internal static string? Color(string? value) => value is not null && SafeColor().IsMatch(value) ? value.ToLowerInvariant() : null;

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Rule(StringBuilder css, string selector, (string Property, string? Value)[] declarations)
    {
        var set = declarations.Where(d => d.Value is not null).ToArray();
        if (set.Length == 0) return;
        css.Append(selector).Append(" { ");
        foreach (var (property, value) in set) css.Append(property).Append(": ").Append(value).Append("; ");
        css.Append("}\n");
    }

    [GeneratedRegex(@"^(#([0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})|[a-zA-Z]{3,30})\z")]
    private static partial Regex SafeColor();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_-]*\z")]
    private static partial Regex SafeId();
}
