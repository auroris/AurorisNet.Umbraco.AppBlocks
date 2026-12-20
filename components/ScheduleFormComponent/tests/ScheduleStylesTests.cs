using System.Globalization;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Schedules;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The stylesheet a schedule renders in place of style attributes, so it works under a nonce-based Content Security
/// Policy: a rule per bar and row id, whole numbers in the invariant culture, and only colours a stylesheet can hold.
/// </summary>
public sealed class ScheduleStylesTests
{
    private const string Id = "schedule-0123456789abcdef0123456789abcdef";
    private static readonly DateTime Now = new(2026, 10, 29, 14, 5, 0);
    private static readonly ScheduleSettings Settings = new(null, null, "rows", "bars", 2, 4, ScheduleScale.Days, null);

    [Fact]
    public void Every_bar_and_row_gets_an_id_and_a_rule_only_for_what_differs_from_the_stylesheet_defaults()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
        try
        {
            var layout = Layout();
            var styles = ScheduleStyles.Build(Id, layout);
            var css = styles.Css;
            var holidays = layout.Markers[0];
            var room102 = layout.Markers[1];
            var room101 = Assert.Single(layout.Rows);

            // Rows are numbered markers first, then the groups' rows, as the view draws them.
            Assert.Equal(Id + "-row-1", styles.Id(holidays));
            Assert.Equal(Id + "-row-2", styles.Id(room102));
            Assert.Equal(Id + "-row-3", styles.Id(room101));
            Assert.Contains($"#{Id}-row-1 {{ --ah-lanes: 2; --ah-row: #b00020; --ah-row-text: #fff; }}\n", css);
            Assert.DoesNotContain($"#{Id}-row-2 ", css);
            Assert.Contains($"#{Id}-row-3 {{ --ah-row: navy; }}\n", css);

            string Bar(ScheduleRow row, string label) => styles.Id(row.Bars.Single(bar => bar.Label == label))!;
            Assert.Contains($"#{Bar(holidays, "Founders' Day")} {{ --ah-bar: #b00020; --ah-bar-text: #fff; }}\n", css);
            Assert.Contains($"#{Bar(holidays, "Long weekend")} {{ --ah-span: 2; --ah-bar: #123456; --ah-bar-text: #fff; }}\n", css);
            Assert.Contains($"#{Bar(holidays, "Second")} {{ --ah-lane: 1; --ah-bar: #b00020; --ah-bar-text: #fff; }}\n", css);
            // A text colour that is not a colour was dropped by the layout, so the bar keeps the default text colour.
            Assert.Contains($"#{Bar(room101, "Stay")} {{ --ah-bar: #00ff00; }}\n", css);
            Assert.Contains($"#{Bar(room101, "Repair")} {{ --ah-span: ", css);
            Assert.Contains("; --ah-bar: navy; }\n", css);
            var ids = layout.Markers.Concat(layout.Rows).SelectMany(row => row.Bars).Select(bar => styles.Id(bar)).ToArray();
            Assert.All(ids, id => Assert.Matches("^" + Id + "-bar-[0-9]+$", id));
            Assert.Equal(ids.Length, ids.Distinct().Count());

            // A column under a marker with its own colour is shaded through every row by one rule.
            Assert.Equal(new string?[] { null, "1", null, null, "4", "5", null }, layout.Columns.Select(styles.Column));
            Assert.Contains($"#{Id} [data-column=\"1\"] {{ --ah-mark: #b00020; }}\n", css);
            Assert.Contains($"#{Id} [data-column=\"4\"] {{ --ah-mark: #123456; }}\n", css);
            Assert.DoesNotContain("<", css);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Only_a_hex_value_or_a_name_of_letters_reaches_the_stylesheet()
    {
        Assert.Equal("#abc", ScheduleStyles.Color("#ABC"));
        Assert.Equal("#a1b2c3d4", ScheduleStyles.Color("#A1B2C3D4"));
        Assert.Equal("navy", ScheduleStyles.Color("Navy"));
        Assert.All(new[] { null, "", "#12", "#12345", "#1234567", "#ggg", "red; x", "red}", "url(x)", "</style>", "rgb(1,2,3)", "a", "#abc ", "na vy", "#abc\n", "navy\n" },
            value => Assert.Null(ScheduleStyles.Color(value)));
    }

    [Fact]
    public void Without_a_layout_or_with_an_id_a_selector_cannot_hold_there_are_no_rules()
    {
        Assert.Equal("", ScheduleStyles.Build(Id, null).Css);
        var layout = Layout();
        var unsafeStyles = ScheduleStyles.Build("x} body { color: red", layout);
        Assert.Equal("", unsafeStyles.Css);
        Assert.Null(unsafeStyles.Id(layout.Markers[0]));
        Assert.Equal("", ScheduleStyles.Build(Id + "\n", layout).Css);
    }

    // The window runs from Tuesday 27 October to Monday 2 November, seven columns, as in ScheduleLayoutTests.
    private static ScheduleLayout Layout()
    {
        var window = ScheduleWindow.Resolve(Settings, null, Now);
        var rows = Result([("KEY", "key"), ("LABEL", "label"), ("GROUP", "group"), ("ORIENTATION", "orientation"), ("COLOR", "color"), ("TEXTCOLOR", "textColor"), ("DESCRIPTION", "description")],
            Row(("KEY", "holidays"), ("LABEL", "Holidays"), ("GROUP", null), ("ORIENTATION", 1L), ("COLOR", "#B00020"), ("TEXTCOLOR", "#FFF"), ("DESCRIPTION", "Statutory holidays")),
            Row(("KEY", "101"), ("LABEL", "Room 101"), ("GROUP", "Main"), ("ORIENTATION", 0L), ("COLOR", "navy"), ("TEXTCOLOR", "url(evil)"), ("DESCRIPTION", "")),
            Row(("KEY", "102"), ("LABEL", "Room 102"), ("GROUP", "Main"), ("ORIENTATION", "vertical"), ("COLOR", "red; x"), ("TEXTCOLOR", null), ("DESCRIPTION", null)));
        var bars = Result([("KEY", "key"), ("ROW", "row"), ("START", "start"), ("END", "end"), ("LABEL", "label"), ("KIND", "kind"), ("LINK", "link"), ("COLOR", "color"), ("DESCRIPTION", "description")],
            Row(("KEY", 1L), ("ROW", "holidays"), ("START", "2026-10-28"), ("END", null), ("LABEL", "Founders' Day"), ("KIND", "Holiday"), ("LINK", null), ("COLOR", null), ("DESCRIPTION", "Offices closed.")),
            Row(("KEY", 2L), ("ROW", "holidays"), ("START", "2026-10-31"), ("END", "2026-11-01"), ("LABEL", "Long weekend"), ("KIND", "Holiday"), ("LINK", "/x"), ("COLOR", "#123456"), ("DESCRIPTION", null)),
            Row(("KEY", 3L), ("ROW", "holidays"), ("START", "2026-10-28"), ("END", "2026-10-28"), ("LABEL", "Second"), ("KIND", ""), ("LINK", null), ("COLOR", null), ("DESCRIPTION", null)),
            Row(("KEY", 4L), ("ROW", "101"), ("START", "2026-10-27"), ("END", "2026-10-27"), ("LABEL", "Stay"), ("KIND", "Stay"), ("LINK", null), ("COLOR", "#00FF00"), ("DESCRIPTION", "Two nights")),
            Row(("KEY", 5L), ("ROW", "101"), ("START", "2026-10-29"), ("END", null), ("LABEL", "Repair"), ("KIND", "Repair"), ("LINK", null), ("COLOR", null), ("DESCRIPTION", null)));
        return ScheduleLayout.Build(window, rows, bars);
    }

    private static DataSourceQueryResult Result((string Column, string Field)[] columns, params Dictionary<string, object?>[] rows)
        => new(columns.Select(c => new DataSourceQueryColumn(c.Column, c.Field, "text")).ToArray(), rows);

    private static Dictionary<string, object?> Row(params (string Column, object? Value)[] values)
        => values.ToDictionary(v => v.Column, v => v.Value, StringComparer.OrdinalIgnoreCase);
}
