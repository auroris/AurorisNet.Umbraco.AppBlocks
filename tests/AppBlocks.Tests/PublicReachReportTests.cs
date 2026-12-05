using AurorisNet.AppBlocks.Databases;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The lines of the Anonymous access health check, apart from the walk that finds their items.</summary>
public sealed class PublicReachReportTests
{
    private const AppBlocksHealthSeverity Information = AppBlocksHealthSeverity.Information, Warning = AppBlocksHealthSeverity.Warning;

    private static PublicReachScan Scan(int pages = 3, bool capReached = false, int policies = 0, bool antiSpam = false)
        => new(pages, capReached, 5000, policies, antiSpam);

    private static AppBlocksHealthLine Line(IEnumerable<AppBlocksHealthLine> lines, string start)
        => Assert.Single(lines, line => line.Message.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void Nothing_reachable_is_one_information_line_that_says_so()
    {
        var line = Assert.Single(PublicReachReport.Lines([], Scan()));
        Assert.Equal(Information, line.Severity);
        Assert.StartsWith("No form, block or API endpoint is reachable without signing in", line.Message);
        Assert.Contains("3 published pages", line.Message);
    }

    [Fact]
    public void Nothing_reachable_before_the_cap_warns_that_the_rest_was_not_checked()
    {
        var line = Assert.Single(PublicReachReport.Lines([], Scan(pages: 5000, capReached: true)));
        Assert.Equal(Warning, line.Severity);
        Assert.Contains("first 5000 published pages", line.Message);
        Assert.Contains("not checked", line.Message);
    }

    [Fact]
    public void Counts_lead_and_each_kind_is_a_line_of_its_own_severity()
    {
        var lines = PublicReachReport.Lines([
            new(PublicReach.OpenWrite, "page \"Home / Contact\" (key 1)", "form \"Contact\" writes to the data source rows"),
            new(PublicReach.LimitedWrite, "page \"Home / Guarded\" (key 5)", "form \"Guarded\" writes, with an Anti-spam block"),
            new(PublicReach.Read, "page \"Home / Rows\" (key 2)", "form \"Rows\" reads the data source rows"),
            new(PublicReach.VerifyInCode, "page \"Home / Class\" (key 3)", "form \"Class\" uses the form class site.contact"),
            new(PublicReach.Endpoint, "/api/data/rows", "endpoint \"Rows\" reads its own SQL"),
            new(PublicReach.NotChecked, "page \"Home / Broken\" (key 4)", "form \"Broken\": the data source cannot run"),
            new(PublicReach.WithoutAntiSpam, "page \"Home / Contact\" (key 1)", "form \"Contact\""),
        ], Scan(policies: 2));
        Assert.Equal(Information, lines[0].Severity);
        Assert.Equal("Checked 3 published pages and the API endpoints: 1 block anyone can write to with nothing limiting it, 1 block anyone can write to with Anti-spam or a rule limiting it, 1 block anyone can read, 1 block run by C# code to verify, 1 public API endpoint, 1 item not checked.", lines[0].Message);
        Assert.Equal(Warning, Line(lines, "Anyone can write with no member group").Severity);
        Assert.Contains("Home / Contact", Line(lines, "Anyone can write with no member group").Message);
        Assert.Equal(Information, Line(lines, "Noted, anyone can write").Severity);
        Assert.Equal(Information, Line(lines, "Anyone can read: ").Severity);
        var code = Line(lines, "Verify authorization in code");
        Assert.Equal(Information, code.Severity);
        Assert.Contains("neither confirmed safe nor unsafe", code.Message);
        Assert.Equal(Information, Line(lines, "These API endpoints answer anyone").Severity);
        Assert.Equal(Warning, Line(lines, "Not checked: ").Severity);
        Assert.Equal(Information, Line(lines, "2 data source policies are registered").Severity);
        Assert.DoesNotContain(lines, line => line.Message.StartsWith("Warning:") || line.Message.StartsWith("Information:") || line.Message.StartsWith("Noted:"));
        // Without the Anti-spam block installed there is nothing to say about it.
        Assert.DoesNotContain(lines, line => line.Message.Contains("Anti-spam is installed"));
    }

    [Fact]
    public void Open_forms_without_anti_spam_are_listed_when_it_is_installed()
    {
        var lines = PublicReachReport.Lines([
            new(PublicReach.LimitedWrite, "page \"Home / Contact\" (key 1)", "form \"Contact\" writes, with an Anti-spam block"),
            new(PublicReach.WithoutAntiSpam, "page \"Home / Other\" (key 2)", "form \"Other\""),
        ], Scan(antiSpam: true));
        Assert.Contains("1 open form without Anti-spam", lines[0].Message);
        Assert.Contains("Home / Contact", Line(lines, "Noted, ").Message);
        var missing = Line(lines, "Anti-spam is installed; open forms without an Anti-spam block: ");
        Assert.Equal(Information, missing.Severity);
        Assert.Contains("Home / Other", missing.Message);
        Assert.DoesNotContain(lines, line => line.Severity == Warning);
    }

    [Fact]
    public void Long_lists_are_capped_with_how_many_more()
    {
        var items = Enumerable.Range(1, PublicReachReport.MaxListed + 3)
            .Select(i => new PublicReachItem(PublicReach.Read, $"page \"P{i}\" (key {i})", "form reads rows")).ToArray();
        var lines = PublicReachReport.Lines(items, Scan());
        var section = Line(lines, "Anyone can read").Message;
        Assert.Contains($"P{PublicReachReport.MaxListed}\"", section);
        Assert.DoesNotContain($"P{PublicReachReport.MaxListed + 1}\"", section);
        Assert.EndsWith("; and 3 more.", section);
        Assert.Contains($"{PublicReachReport.MaxListed + 3} blocks anyone can read", lines[0].Message);
    }

    [Fact]
    public void The_same_finding_in_several_cultures_is_one_item_naming_them()
    {
        var lines = PublicReachReport.Lines([
            new(PublicReach.Read, "page \"Home\" (key 1)", "form reads rows", "en-US"),
            new(PublicReach.Read, "page \"Home\" (key 1)", "form reads rows", "fr-FR"),
        ], Scan());
        Assert.Contains("1 block anyone can read", lines[0].Message);
        Assert.Contains("form reads rows (cultures en-US, fr-FR)", Line(lines, "Anyone can read").Message);
    }

    [Fact]
    public void Two_blocks_described_alike_stay_two_items()
    {
        var lines = PublicReachReport.Lines([
            new(PublicReach.Read, "page \"Home\" (key 1)", "report \"Rows\" reads rows", Block: Guid.NewGuid()),
            new(PublicReach.Read, "page \"Home\" (key 1)", "report \"Rows\" reads rows", Block: Guid.NewGuid()),
        ], Scan());
        Assert.Contains("2 blocks anyone can read", lines[0].Message);
    }

    [Fact]
    public void Reaching_the_cap_is_a_warning()
    {
        var lines = PublicReachReport.Lines([new(PublicReach.Read, "page \"Home\" (key 1)", "form reads rows")], Scan(pages: 5000, capReached: true));
        Assert.Equal(Warning, lines[^1].Severity);
        Assert.Contains("stopped after 5000 published pages", lines[^1].Message);
    }
}
