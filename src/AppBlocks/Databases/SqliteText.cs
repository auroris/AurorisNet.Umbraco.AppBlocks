using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// The text rules AppBlocks adds to every SQLite connection it opens. SQLite itself knows only the letters A to Z: its <c>lower</c>
/// leaves <c>É</c> alone, and its sort puts every accented letter after Z. SQL on a connection from AppBlocks can use the three
/// functions and the collation named here.
/// </summary>
/// <remarks>
/// SQLite's own <c>lower</c> and <c>upper</c> stay as they are. A file can have an index or a generated column on <c>lower(x)</c>;
/// SQLite refuses to read such a file while an application replaces the function, and entries written with one version of it would not
/// match the other. For the same reason the added functions are registered as not deterministic, which keeps them out of indexes and
/// generated columns. SQLite has no such guard for a collation: do not declare this one on a column or an index.
/// </remarks>
public static class SqliteText
{
    /// <summary>For matching: <see cref="Fold"/>. Apply it to both sides, as in <c>appblocks_fold(NAME) LIKE '%' || appblocks_fold(:q) || '%'</c>.</summary>
    public const string FoldFunction = "appblocks_fold";
    /// <summary>Lower case for every alphabet, with accents kept: <c>École</c> becomes <c>école</c>.</summary>
    public const string LowerFunction = "appblocks_lower";
    /// <summary>Upper case for every alphabet, with accents kept: <c>école</c> becomes <c>ÉCOLE</c>.</summary>
    public const string UpperFunction = "appblocks_upper";
    /// <summary>For sorting: <c>ORDER BY NAME COLLATE APPBLOCKS_TEXT</c> follows the language rules of <c>AppBlocks:SqliteSortCulture</c>.</summary>
    public const string Collation = "APPBLOCKS_TEXT";
    /// <summary>The setting that names the culture <see cref="Collation"/> sorts by.</summary>
    public const string SortCultureSetting = "AppBlocks:SqliteSortCulture";
    /// <summary>French (Canada), which also puts English words in the order English expects.</summary>
    public const string DefaultSortCulture = "fr-CA";

    // A site published with InvariantGlobalization has no language rules, and compares by code unit, which is the fault this cures.
    private static readonly bool Invariant = string.Compare("é", "z", CultureInfo.InvariantCulture, CompareOptions.None) > 0;

    // U+00C0 to U+017F, the accented Latin letters, in order. Written out so that folding also works without language data.
    private static readonly string[] Latin = (
        "a a a a a a ae c e e e e i i i i d n o o o o o × o u u u u y th ss "
        + "a a a a a a ae c e e e e i i i i d n o o o o o ÷ o u u u u y th y "
        + "a a a a a a c c c c c c c c d d d d e e e e e e e e e e g g g g "
        + "g g g g h h h h i i i i i i i i i i ij ij j j k k k l l l l l l l "
        + "l l l n n n n n n n n n o o o o o o oe oe r r r r r r s s s s s s "
        + "s s t t t t t t u u u u u u u u u u u u w w y y y z z z z z z s").Split(' ');

    // One order per process, like the schemas ApplicationDatabase remembers: connections are also made where no services are at hand.
    private static Comparison<string> comparison = Comparer(DefaultSortCulture)!;

    /// <summary>Applies the setting at startup; null or blank is <see cref="DefaultSortCulture"/>.</summary>
    /// <exception cref="InvalidOperationException">The value names no culture this server knows.</exception>
    internal static void UseSortCulture(string? name)
        => comparison = Comparer(string.IsNullOrWhiteSpace(name) ? DefaultSortCulture : name.Trim())
            ?? throw new InvalidOperationException($"{SortCultureSetting} is '{name}', which is not a culture this server knows. Use a name such as fr-CA or en-CA.");

    /// <summary>Registers the functions and the collation; a connection to another database is left alone.</summary>
    internal static void Register(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite) return;
        sqlite.CreateFunction<string?, string?>(FoldFunction, Fold);
        sqlite.CreateFunction<string?, string?>(LowerFunction, static text => text?.ToLowerInvariant());
        sqlite.CreateFunction<string?, string?>(UpperFunction, static text => text?.ToUpperInvariant());
        sqlite.CreateCollation(Collation, comparison);
    }

    /// <summary>
    /// A total order on text by a culture's rules, null for a culture that does not exist. Two texts the culture calls equal, such as
    /// one that differs by an invisible character, are ordered by their code units, so a sort never depends on the order rows were read in.
    /// </summary>
    internal static Comparison<string>? Comparer(string name)
    {
        CompareInfo rules;
        try { rules = CultureInfo.GetCultureInfo(name, predefinedOnly: !Invariant).CompareInfo; }
        catch (CultureNotFoundException) { return Invariant ? WithoutCultures : null; }
        if (Invariant) return WithoutCultures;
        return (a, b) => rules.Compare(a, b, CompareOptions.None) is var order && order != 0 ? order : string.CompareOrdinal(a, b);
    }

    /// <summary>The order without language data: letters first, then accents, then case, as near as the text itself tells.</summary>
    internal static int WithoutCultures(string a, string b)
    {
        var order = string.CompareOrdinal(Fold(a), Fold(b));
        if (order == 0) order = string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant());
        // Ordinal puts capitals first; a dictionary puts the small letter first, as the language rules do.
        return order != 0 ? order : string.CompareOrdinal(b, a);
    }

    /// <summary>
    /// Text as a search compares it: lower case, without accents, with a ligature as its letters (<c>œ</c> as <c>oe</c>), a typographic
    /// apostrophe as the one on the keyboard and a non-breaking space as a space. Null stays null. <c>%</c>, <c>_</c> and <c>\</c> are kept,
    /// so a LIKE pattern can be folded too.
    /// </summary>
    public static string? Fold(string? text)
    {
        if (text is null) return null;
        var start = 0;
        while (start < text.Length && char.IsAscii(text[start]) && !char.IsAsciiLetterUpper(text[start])) start++;
        if (start == text.Length) return text;
        var folded = new StringBuilder(text.Length + 4).Append(text, 0, start);
        foreach (var letter in text.AsSpan(start))
        {
            if (char.IsAscii(letter)) folded.Append(char.ToLowerInvariant(letter));
            else if (letter is >= '\u00C0' and <= '\u017F') folded.Append(Latin[letter - '\u00C0']);
            else if (letter is '\u2019' or '\u2018') folded.Append('\'');
            else if (letter is '\u00A0' or '\u202F') folded.Append(' ');
            else if (!IsAccent(letter)) folded.Append(Base(letter));
        }
        return folded.ToString();
    }

    /// <summary>An accent written as a character of its own after its letter, as macOS stores file names.</summary>
    private static bool IsAccent(char letter) => letter is >= '\u0300' and <= '\u036F';

    /// <summary>Any other character: its letter when it is one letter with accents, such as Vietnamese <c>ế</c>, and otherwise itself, in lower case.</summary>
    private static string Base(char letter)
    {
        if (char.IsSurrogate(letter)) return letter.ToString();
        var parts = letter.ToString().Normalize(NormalizationForm.FormD);
        if (parts.Length == 1 || parts.AsSpan(1).ContainsAnyExceptInRange('\u0300', '\u036F')) return char.ToLowerInvariant(letter).ToString();
        return char.IsAscii(parts[0]) || parts[0] is < '\u00C0' or > '\u017F' ? char.ToLowerInvariant(parts[0]).ToString() : Latin[parts[0] - '\u00C0'];
    }
}
