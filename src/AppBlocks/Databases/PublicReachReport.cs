namespace AurorisNet.AppBlocks.Databases;

/// <summary>How far someone with no account reaches a published block or endpoint, as the engine would decide it.</summary>
internal enum PublicReach
{
    /// <summary>Anyone can write through it, and no Anti-spam block, row restriction or backing class limits that.</summary>
    OpenWrite,
    /// <summary>Anyone can write through it, limited by an Anti-spam block, a row restriction or a backing class.</summary>
    LimitedWrite,
    /// <summary>Anyone can read through it but not write.</summary>
    Read,
    /// <summary>A C# class decides, which this check cannot inspect: never reported as safe or as unsafe.</summary>
    VerifyInCode,
    /// <summary>A published API endpoint that answers anyone with its URL.</summary>
    Endpoint,
    /// <summary>An open form with no Anti-spam block, listed when the Anti-spam block is installed.</summary>
    WithoutAntiSpam,
    /// <summary>What could not be determined, with the reason.</summary>
    NotChecked,
}

/// <param name="Where">The page by name path and key, or the endpoint's URL.</param>
/// <param name="What">The block or endpoint and the resource behind it.</param>
/// <param name="Culture">The published culture the finding was made in; null for an invariant page.</param>
/// <param name="Block">The block's key, so that two blocks described alike stay two items while one block in several cultures is one.</param>
internal sealed record PublicReachItem(PublicReach Reach, string Where, string What, string? Culture = null, Guid? Block = null);

/// <param name="Pages">The published content nodes the walk visited.</param>
/// <param name="CapReached">Whether the walk stopped at <paramref name="MaxPages"/> with nodes left to visit.</param>
/// <param name="Policies">The registered <c>IDataSourcePolicy</c> rules, which can refuse what is listed and are not asked.</param>
internal sealed record PublicReachScan(int Pages, bool CapReached, int MaxPages, int Policies, bool AntiSpamInstalled);

/// <summary>
/// The text of the Anonymous access health line: counts first, then each kind of finding with its items, at most
/// <see cref="MaxListed"/> of each, one health line per kind. Writes nothing limits, items not checked and a reached cap are warnings;
/// the rest is information. Plain text; the health check adds the label and encodes it. Nothing found is one information line saying so.
/// </summary>
internal static class PublicReachReport
{
    public const int MaxListed = 10;

    public static IReadOnlyList<AppBlocksHealthLine> Lines(IEnumerable<PublicReachItem> found, PublicReachScan scan)
    {
        const AppBlocksHealthSeverity Information = AppBlocksHealthSeverity.Information, Warning = AppBlocksHealthSeverity.Warning;
        var items = Merge(found);
        var lines = new List<AppBlocksHealthLine>();
        if (items.Count == 0)
        {
            lines.Add(scan.CapReached
                ? new(Warning, $"Nothing in the first {scan.MaxPages} published pages is reachable without signing in; the check stopped there, so later pages were not checked.")
                : new(Information, $"No form, block or API endpoint is reachable without signing in (checked {scan.Pages} published {(scan.Pages == 1 ? "page" : "pages")} and the API endpoints)."));
            return lines;
        }
        int Count(PublicReach reach) => items.Count(item => item.Reach == reach);
        var counts = new List<string>();
        void Counted(PublicReach reach, string one, string many) { if (Count(reach) is > 0 and var n) counts.Add($"{n} {(n == 1 ? one : many)}"); }
        Counted(PublicReach.OpenWrite, "block anyone can write to with nothing limiting it", "blocks anyone can write to with nothing limiting them");
        Counted(PublicReach.LimitedWrite, "block anyone can write to with Anti-spam or a rule limiting it", "blocks anyone can write to with Anti-spam or a rule limiting them");
        Counted(PublicReach.Read, "block anyone can read", "blocks anyone can read");
        Counted(PublicReach.VerifyInCode, "block run by C# code to verify", "blocks run by C# code to verify");
        Counted(PublicReach.Endpoint, "public API endpoint", "public API endpoints");
        if (scan.AntiSpamInstalled) Counted(PublicReach.WithoutAntiSpam, "open form without Anti-spam", "open forms without Anti-spam");
        Counted(PublicReach.NotChecked, "item not checked", "items not checked");
        lines.Add(new(Information, $"Checked {scan.Pages} published {(scan.Pages == 1 ? "page" : "pages")} and the API endpoints: {string.Join(", ", counts)}."));

        void Section(PublicReach reach, AppBlocksHealthSeverity severity, string heading)
        {
            var listed = items.Where(item => item.Reach == reach).ToArray();
            if (listed.Length == 0) return;
            var shown = string.Join("; ", listed.Take(MaxListed).Select(Text));
            lines.Add(new(severity, $"{heading}: {shown}{(listed.Length > MaxListed ? $"; and {listed.Length - MaxListed} more" : "")}."));
        }
        Section(PublicReach.OpenWrite, Warning, "Anyone can write with no member group, row restriction, backing class or Anti-spam block limiting it");
        Section(PublicReach.LimitedWrite, Information, "Noted, anyone can write but an Anti-spam block or a rule on the data source limits it");
        Section(PublicReach.Read, Information, "Anyone can read");
        Section(PublicReach.VerifyInCode, Information, "Verify authorization in code: these C# classes decide for themselves and this check cannot inspect them, so they are neither confirmed safe nor unsafe");
        Section(PublicReach.Endpoint, Information, "These API endpoints answer anyone with the URL");
        if (scan.AntiSpamInstalled) Section(PublicReach.WithoutAntiSpam, Information, "Anti-spam is installed; open forms without an Anti-spam block");
        Section(PublicReach.NotChecked, Warning, "Not checked");
        if (scan.Policies > 0)
            lines.Add(new(Information, $"{scan.Policies} data source {(scan.Policies == 1 ? "policy is" : "policies are")} registered in code and may refuse some of these; this check does not ask them."));
        if (scan.CapReached) lines.Add(new(Warning, $"The check stopped after {scan.MaxPages} published pages; later pages were not checked."));
        return lines;
    }

    private static string Text(MergedItem item) => item.Cultures.Count == 0 ? $"{item.Where}: {item.What}"
        : $"{item.Where}: {item.What} ({(item.Cultures.Count == 1 ? "culture" : "cultures")} {string.Join(", ", item.Cultures)})";

    private sealed record MergedItem(PublicReach Reach, string Where, string What, IReadOnlyList<string> Cultures);

    /// <summary>One item for each finding, with the cultures it was made in, in the order first found.</summary>
    private static List<MergedItem> Merge(IEnumerable<PublicReachItem> found) => found
        .GroupBy(item => (item.Reach, item.Where, item.What, item.Block))
        .Select(group => new MergedItem(group.Key.Reach, group.Key.Where, group.Key.What,
            group.Select(item => item.Culture).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
        .ToList();
}
