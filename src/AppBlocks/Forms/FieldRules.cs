using System.Text.Json;
using System.Text.RegularExpressions;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Extensions;

namespace AurorisNet.AppBlocks.Forms;

public sealed record FieldCondition(string Field, string Kind, string Comparison, string Literal, string OtherField)
{
    internal static string Text(JsonElement values, string field)
        => values.TryGetProperty(field, out var value) ? value.ValueKind switch {
            JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "", _ => value.ToString(),
        } : "";

    internal bool Matches(JsonElement values)
    {
        var left = Text(values, Field);
        var right = OtherField.Length == 0 ? Literal : Text(values, OtherField);
        return Compare(Kind, Comparison, left, right);
    }

    /// <summary>A field rule's own comparison, which block conditions do not offer: the value matches a pattern written in the syntax JavaScript and .NET share.</summary>
    internal const string MatchesPattern = "Matches pattern";

    internal static bool IsComparison(string? comparison) => comparison == MatchesPattern || BlockConditions.IsComparison(comparison);

    internal static bool Compare(string kind, string comparison, string left, string right)
        => comparison == MatchesPattern ? PatternMatches(left, right) : BlockConditions.Compare(kind, comparison, left, right);

    // The whole value must match. \z, not $, which in .NET also matches before a final newline, as a text area's value can end.
    // ECMAScript mode keeps \d, \w and \s to what a browser's RegExp means by them without the u flag. A pattern that runs out of
    // time counts as no match, so a field it validates fails rather than letting a slow pattern through. Regex.IsMatch's own
    // cache keeps each pattern compiled between requests.
    internal static bool PatternMatches(string value, string pattern)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(pattern)) return false;
        try { return Regex.IsMatch(value, @"\A(?:" + pattern + @")\z", RegexOptions.ECMAScript, PatternTimeout); }
        catch (RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Why publishing refuses a pattern, or null. It must compile alone and wrapped, so that one such as <c>a)|(b</c> cannot escape
    /// the wrapper, and must avoid constructs a browser reads differently or rejects. The scan skips the character after a
    /// backslash and reads a character class to its closing bracket, so <c>\(?</c> and <c>[(?]</c> are literal text.
    /// </summary>
    internal static string? PatternProblem(string field, string pattern)
    {
        if (UnsharedConstruct(pattern) is { } construct)
            return $"The pattern for {field} uses {construct}, which browsers do not read the same way.";
        try
        {
            _ = new Regex(pattern, RegexOptions.ECMAScript);
            _ = new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.ECMAScript);
            return null;
        }
        catch (ArgumentException) { return $"The pattern for {field} is not valid."; }
    }

    private const string UnsharedClassEscapes = "pPkea123456789";
    private const string UnsharedEscapes = "AzZG" + UnsharedClassEscapes;

    private static string? UnsharedConstruct(string pattern)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '\\')
            {
                // \e and \a are escape and bell in .NET and the letters in a browser; a numbered backreference resolves differently.
                if (i + 1 < pattern.Length && UnsharedEscapes.Contains(pattern[i + 1])) return "\\" + pattern[i + 1];
                i++;
            }
            else if (c == '[')
            {
                // An empty class matches nothing in a browser and opens a class holding ']' in .NET; class subtraction is .NET's alone.
                var start = i + 1 < pattern.Length && pattern[i + 1] == '^' ? i + 2 : i + 1;
                if (start < pattern.Length && pattern[start] == ']') return "[]";
                for (i = start; i < pattern.Length && pattern[i] != ']'; i++)
                {
                    if (pattern[i] == '\\')
                    {
                        if (i + 1 < pattern.Length && UnsharedClassEscapes.Contains(pattern[i + 1])) return "\\" + pattern[i + 1];
                        i++;
                    }
                    else if (pattern[i] == '-' && i + 1 < pattern.Length && pattern[i + 1] == '[') return "-[";
                }
            }
            else if (c == '(' && i + 1 < pattern.Length && pattern[i + 1] == '?')
            {
                var rest = pattern.AsSpan(i + 2);
                if (!(rest.StartsWith(":") || rest.StartsWith("=") || rest.StartsWith("!") || rest.StartsWith("<=") || rest.StartsWith("<!")))
                    return "(?" + (rest.Length > 0 ? rest[..1].ToString() : "");
            }
        }
        return null;
    }
}

public sealed record FieldRule(string Field, string Action, string Match, string Message, IReadOnlyList<FieldCondition> Conditions)
{
    internal bool Matches(JsonElement values) => Match == "Any" ? Conditions.Any(c => c.Matches(values)) : Conditions.All(c => c.Matches(values));

    private static FieldRule Read(Func<string, string> read, IEnumerable<Func<string, string>> conditions, IReadOnlyList<FormField> contract) =>
        new(read("field"), read("action"), read("match"), read("message"), conditions.Select(c => new FieldCondition(c("field"),
            contract.FirstOrDefault(f => f.Key == c("field"))?.Kind ?? "", c("comparison"), c("literal"), c("otherField"))).ToArray());

    internal static IReadOnlyList<FieldRule> Published(IPublishedElement form, IReadOnlyList<FormField> contract)
    {
        static Func<string, string> Properties(IPublishedElement element) => name => element.Value<string>(name) ?? "";
        return (form.Value<BlockListModel>("fieldRules") ?? BlockListModel.Empty).Select(rule => Read(Properties(rule.Content),
            (rule.Content.Value<BlockListModel>("conditions") ?? BlockListModel.Empty).Select(c => Properties(c.Content)), contract)).ToArray();
    }

    internal static IReadOnlyList<FieldRule> Authored(string raw, IReadOnlyList<FormField> contract)
    {
        static IEnumerable<BlockItemData> Items(string json) {
            if (string.IsNullOrWhiteSpace(json)) return [];
            var list = BlockValueSets.Parse(json);
            var items = list.ContentData.ToDictionary(b => b.Key);
            return BlockValueSets.Layout(list).Select(i => items[i.ContentKey]);
        }
        static Func<string, string> Properties(BlockItemData block) => alias => BlockValueSets.Text(block, alias);
        return Items(raw).Select(rule => Read(Properties(rule), Items(BlockValueSets.Text(rule, "conditions")).Select(Properties), contract)).ToArray();
    }

    internal static IEnumerable<string> Problems(IReadOnlyList<FieldRule> rules, IEnumerable<string> bindings)
    {
        var fields = bindings.ToHashSet(StringComparer.Ordinal);
        var dependencies = rules.Where(r => r.Action is "Show" or "Hide" or "Make read only").GroupBy(r => r.Field)
            .ToDictionary(g => g.Key, g => g.SelectMany(r => r.Conditions).SelectMany(c => new[] { c.Field, c.OtherField })
                .Where(field => field.Length > 0).Distinct().ToArray());
        var checking = new HashSet<string>();
        var checkedFields = new HashSet<string>();
        bool HasCycle(string field) {
            if (checkedFields.Contains(field) || !dependencies.TryGetValue(field, out var next)) return false;
            if (!checking.Add(field)) return true;
            if (next.Any(HasCycle)) return true;
            checking.Remove(field);
            checkedFields.Add(field);
            return false;
        }
        if (dependencies.Keys.Any(HasCycle)) yield return "A visibility or read-only rule cannot depend on itself, directly or through another field.";
        foreach (var rule in rules)
        {
            if (!fields.Contains(rule.Field)) yield return $"Add the rule's target field '{rule.Field}' to the form.";
            if (rule.Action is not ("Show" or "Hide" or "Require" or "Make read only" or "Validate")) yield return "Choose a field rule action.";
            if (rule.Match is not ("" or "All" or "Any") || rule.Conditions.Count == 0) yield return "Add at least one condition and choose All or Any.";
            if (rule.Action == "Validate" && string.IsNullOrWhiteSpace(rule.Message)) yield return "Enter a validation message for " + rule.Field + ".";
            foreach (var c in rule.Conditions)
            {
                if (!fields.Contains(c.Field) || c.OtherField.Length > 0 && !fields.Contains(c.OtherField)) yield return "Choose comparison fields that appear on this form.";
                if (!FieldCondition.IsComparison(c.Comparison))
                    yield return "Choose a field comparison.";
                if (c.Comparison == FieldCondition.MatchesPattern)
                {
                    if (c.OtherField.Length > 0) yield return "A pattern compares with a fixed value, not another field.";
                    else if (string.IsNullOrWhiteSpace(c.Literal)) yield return $"Enter a pattern for {c.Field}.";
                    else if (FieldCondition.PatternProblem(c.Field, c.Literal) is { } problem) yield return problem;
                }
                else if (c.Literal.Length > 0 && c.OtherField.Length > 0) yield return "Choose either a comparison field or a fixed value.";
            }
        }
    }

    internal bool IsAccessRule => Action is "Show" or "Hide" or "Make read only";

    internal static Dictionary<string, string[]> Validate(IReadOnlyList<FieldRule> rules, JsonElement values, JsonElement submitted, FormRecord? stored, IReadOnlySet<string> requiredOnForm)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var group in rules.GroupBy(r => r.Field))
        {
            var field = group.Key;
            bool Active(string action) => group.Any(r => r.Action == action && r.Matches(values));
            var hidden = group.Any(r => r.Action == "Show" && !r.Matches(values)) || Active("Hide");
            if (hidden || Active("Make read only"))
            {
                if (submitted.TryGetProperty(field, out var sent) && (stored is null || !stored.Values.TryGetValue(field, out var old)
                    || !DataSources.FieldValues.Unchanged(sent, old))) errors[field] = [VisitorText.Text["fieldLocked", "This field cannot be changed through this form."]];
                continue;
            }
            if (string.IsNullOrWhiteSpace(FieldCondition.Text(values, field))) {
                if (requiredOnForm.Contains(field) || Active("Require")) errors[field] = [VisitorText.Text["fieldRequired", "A value is required."]];
                continue;
            }
            var messages = group.Where(r => r.Action == "Validate" && !r.Matches(values)).Select(r => r.Message).Distinct().ToArray();
            if (messages.Length > 0) errors[field] = messages;
        }
        return errors;
    }
}
