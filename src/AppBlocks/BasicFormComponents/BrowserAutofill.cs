namespace AurorisNet.AppBlocks.BasicFormComponents;

/// <summary>
/// A Text box's Browser autofill setting: what the field asks the person about themself, so that a browser can offer to fill it and
/// assistive technology can tell what it is for. The choices an editor sees stand for the values of HTML's <c>autocomplete</c> attribute.
/// </summary>
internal static class BrowserAutofill
{
    public const string Alias = "autofill";

    /// <summary>The choices in the order the editor shows them, as the data type <c>AppBlocks: Browser autofill</c> lists them.</summary>
    public static IReadOnlyList<(string Choice, string Token)> Choices { get; } = [
        ("Full name", "name"), ("Given name", "given-name"), ("Family name", "family-name"),
        ("Email address", "email"), ("Telephone", "tel"),
        ("Organization", "organization"), ("Job title", "organization-title"),
        ("Street address", "address-line1"), ("City", "address-level2"), ("Province or state", "address-level1"),
        ("Postal code", "postal-code"), ("Country", "country-name"),
        ("Do not offer", "off"),
    ];

    /// <summary>The <c>autocomplete</c> value of a saved choice; null, which leaves the attribute out, for none or one that is no longer offered.</summary>
    public static string? Token(string? choice)
        => Choices.FirstOrDefault(known => known.Choice.Equals(choice?.Trim(), StringComparison.OrdinalIgnoreCase)).Token;
}
