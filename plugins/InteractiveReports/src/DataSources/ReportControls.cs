using InteractiveReport.Core.Model;

namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <summary>
/// The Controls text of a report: names separated by spaces, each shown, or with a minus sign hidden. They are Interactive Reports'
/// feature names and <c>help</c>, the viewer's own button, which no feature covers.
/// </summary>
internal sealed record ReportControls(List<string>? Features, string? Unknown)
{
    private const string Help = "help";

    /// <summary>The names an author may write, for a message about one that is not.</summary>
    internal static string Names => string.Join(", ", ReportFeatures.All.Append(Help));

    /// <summary>
    /// Reads the text as the viewer does. <see cref="Features"/> is what the server allows, so a hidden control is refused there too:
    /// null, for every feature, where the text names none. A text that only hides leaves the others shown.
    /// </summary>
    internal static ReportControls Read(string text)
    {
        List<string> shown = [], hidden = [];
        string? unknown = null;
        var choosesShown = false;
        foreach (var name in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var hides = name[0] == '-';
            var control = hides ? name[1..] : name;
            choosesShown |= !hides;
            if (control.Equals(Help, StringComparison.OrdinalIgnoreCase)) continue;
            if (ReportFeatures.Canonical(control) is not { } feature) { unknown ??= name; continue; }
            (hides ? hidden : shown).Add(feature);
        }
        if (unknown is not null) return new(shown, unknown);
        if (!choosesShown && hidden.Count == 0) return new(null, null);
        return new((choosesShown ? shown : ReportFeatures.All).Except(hidden).ToList(), null);
    }
}
