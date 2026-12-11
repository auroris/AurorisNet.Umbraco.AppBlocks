using System.Text.Json;

namespace AurorisNet.AppBlocks.Tabular;

/// <summary>A batch of changes to one record's rows, under one submission key so a retry is harmless.</summary>
public sealed record TabularSubmission(string? SubmissionKey, IReadOnlyList<TabularChange>? Changes)
{
    /// <summary>
    /// The enclosing form's other named controls by name, as a form submission carries them, such as an Anti-spam block's token or
    /// honeypot. A block inside a form that an Anti-spam block guards is checked as that form's own create and update are.
    /// </summary>
    public JsonElement? FormData { get; init; }
}
