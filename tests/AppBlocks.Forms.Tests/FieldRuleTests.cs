using System.Runtime.CompilerServices;
using System.Text.Json;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tests;

public sealed class FieldRuleTests
{
    private static readonly FieldCondition Cancelled = new("status", "text", "Is", "Cancelled", "");
    private static readonly FieldCondition Locked = new("locked", "checkbox", "Is", "true", "");
    private static readonly HashSet<string> Optional = [];

    [Fact]
    public void Hidden_and_locked_fields_reject_edits_and_preserve_stored_values()
    {
        var rules = new FieldRule[] {
            new("reason", "Show", "All", "", [Cancelled]),
            new("reason", "Require", "All", "", [Cancelled]),
            new("reason", "Make read only", "Any", "", [Locked]),
        };
        var stored = new FormRecord("1", null, new Dictionary<string, object?> { ["reason"] = "Prior reason" }, new());
        var sent = JsonSerializer.SerializeToElement(new { reason = "Changed" });
        var omitted = JsonSerializer.SerializeToElement(new { });
        var hidden = JsonSerializer.SerializeToElement(new { status = "Open", reason = "Changed" });
        Assert.Contains("reason", FieldRule.Validate(rules, hidden, sent, stored, Optional));
        Assert.Empty(FieldRule.Validate(rules, hidden, omitted, stored, Optional));
        var locked = JsonSerializer.SerializeToElement(new { status = "Cancelled", locked = true, reason = "Changed" });
        Assert.Contains("reason", FieldRule.Validate(rules, locked, sent, stored, Optional));
        var missing = JsonSerializer.SerializeToElement(new { status = "Cancelled" });
        Assert.Contains("reason", FieldRule.Validate(rules, missing, omitted, null, Optional));
    }

    [Theory]
    [InlineData("number", "9007199254740993", "9007199254740992", true)]
    [InlineData("number", "2", "10", false)]
    [InlineData("date", "2026-05-01", "2026-04-30", true)]
    [InlineData("datetime", "2026-05-01T12:00:00+02:00", "2026-05-01T10:01:00Z", false)]
    [InlineData("time", "09:00", "09:00:01", false)]
    public void Cross_field_validations_compare_typed_values(string kind, string end, string start, bool succeeds)
    {
        var values = JsonSerializer.SerializeToElement(new { start, end });
        var after = new FieldCondition("end", kind, "Is at least", "", "start");
        var empty = new FieldCondition("start", kind, "Is empty", "", "");
        var rule = new FieldRule("end", "Validate", "Any", "Check the end.", [empty, after]);
        Assert.Equal(succeeds, !FieldRule.Validate([rule], values, values, null, Optional).ContainsKey("end"));
    }

    // tests/shared/field-patterns.json holds the rows the browser's field-rules.js is checked against too, so both engines agree.
    public static TheoryData<string, string, bool> SharedPatterns() => Patterns();

    private static TheoryData<string, string, bool> Patterns([CallerFilePath] string source = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../shared/field-patterns.json"));
        var data = new TheoryData<string, string, bool>();
        foreach (var row in JsonDocument.Parse(File.ReadAllText(path)).RootElement.EnumerateArray())
            data.Add(row.GetProperty("pattern").GetString()!, row.GetProperty("value").GetString()!, row.GetProperty("matches").GetBoolean());
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedPatterns))]
    public void Patterns_match_the_whole_value_as_the_browser_does(string pattern, string value, bool matches)
    {
        Assert.Null(FieldCondition.PatternProblem("code", pattern));
        Assert.Equal(matches, FieldCondition.Compare("text", FieldCondition.MatchesPattern, value, pattern));
    }

    [Fact]
    public void A_pattern_rule_validates_only_a_filled_in_field()
    {
        var rule = new FieldRule("code", "Validate", "All", "Enter four digits.", [new("code", "text", FieldCondition.MatchesPattern, "[0-9]{4}", "")]);
        Assert.Empty(FieldRule.Validate([rule], Values(new { code = "" }), Values(new { code = "" }), null, Optional));
        Assert.Empty(FieldRule.Validate([rule], Values(new { code = "1234" }), Values(new { code = "1234" }), null, Optional));
        Assert.Equal(["Enter four digits."], FieldRule.Validate([rule], Values(new { code = "12a4" }), Values(new { code = "12a4" }), null, Optional)["code"]);
    }

    [Theory]
    [InlineData("a)|(b", "The pattern for code is not valid.")]
    [InlineData("[0-9", "The pattern for code is not valid.")]
    [InlineData("(?i)abc", "The pattern for code uses (?i, which browsers do not read the same way.")]
    [InlineData("(?>a+)", "The pattern for code uses (?>, which browsers do not read the same way.")]
    [InlineData("(?<year>[0-9]{4})", "The pattern for code uses (?<, which browsers do not read the same way.")]
    [InlineData(@"\Aabc", @"The pattern for code uses \A, which browsers do not read the same way.")]
    [InlineData(@"\p{L}+", @"The pattern for code uses \p, which browsers do not read the same way.")]
    [InlineData(@"[\p{L}]+", @"The pattern for code uses \p, which browsers do not read the same way.")]
    [InlineData(@"\e", @"The pattern for code uses \e, which browsers do not read the same way.")]
    [InlineData(@"[\a]", @"The pattern for code uses \a, which browsers do not read the same way.")]
    [InlineData(@"(a)\1", @"The pattern for code uses \1, which browsers do not read the same way.")]
    [InlineData("[]a]", "The pattern for code uses [], which browsers do not read the same way.")]
    [InlineData("[a-z-[aeiou]]", "The pattern for code uses -[, which browsers do not read the same way.")]
    public void Publishing_refuses_patterns_the_two_engines_read_differently(string pattern, string problem)
    {
        var rule = new FieldRule("code", "Validate", "All", "Check the code.", [new("code", "text", FieldCondition.MatchesPattern, pattern, "")]);
        Assert.Equal([problem], FieldRule.Problems([rule], ["code"]).ToArray());
    }

    [Fact]
    public void Publishing_accepts_escaped_and_class_text_that_only_looks_like_a_construct()
    {
        foreach (var pattern in new[] { @"\(?[0-9]{3}\)?", "[(?]", @"\\A", "(?:a|b)(?=c)(?!d)(?<=e)(?<!f)" })
            Assert.Null(FieldCondition.PatternProblem("code", pattern));
    }

    [Fact]
    public void Publishing_refuses_a_pattern_without_a_value_or_against_another_field()
    {
        var empty = new FieldRule("code", "Validate", "All", "Check.", [new("code", "text", FieldCondition.MatchesPattern, "", "")]);
        var field = new FieldRule("code", "Validate", "All", "Check.", [new("code", "text", FieldCondition.MatchesPattern, "", "other")]);
        Assert.Equal(["Enter a pattern for code."], FieldRule.Problems([empty], ["code"]).ToArray());
        Assert.Equal(["A pattern compares with a fixed value, not another field."], FieldRule.Problems([field], ["code", "other"]).ToArray());
    }

    [Fact]
    public void A_pattern_that_runs_out_of_time_does_not_match()
        => Assert.False(FieldCondition.Compare("text", FieldCondition.MatchesPattern, new string('a', 40) + "!", "(a+)+"));

    private static JsonElement Values(object values) => JsonSerializer.SerializeToElement(values);
}
