using System.Text.Json;

namespace AurorisNet.AppBlocks.Forms;

/// <param name="Checksum">The record's checksum as the browser loaded it, null under last-save-wins; an update or delete compares it with the current row.</param>
/// <param name="FormData">The form's other named controls by name, apart from <paramref name="Values"/> so validation and strict binding never see them.</param>
/// <param name="Details">The pending rows of the form's detail blocks, saved with the record in the same request.</param>
public sealed record FormSubmission(string DefinitionVersion, string? Checksum, JsonElement Values, string? SubmissionKey, JsonElement? FormData = null,
    IReadOnlyList<FormDetailSubmission>? Details = null);

/// <summary>
/// A detail block's pending rows, sent with its form's record so the two save together: in one transaction when the form is on
/// a data source and the block's data source shares its connection, otherwise the record first and then the rows.
/// </summary>
/// <param name="Block">The detail block's key, inside this form.</param>
/// <param name="Revision">The revision its rows were listed under, so a changed data source is noticed before anything is written.</param>
/// <param name="SubmissionKey">The block's own key for this batch, so a retry does not write it twice; the form's when absent.</param>
/// <param name="Changes">The submitted rows. The block's handler validates each operation against its settings and data source.</param>
public sealed record FormDetailSubmission(Guid Block, string? Revision, string? SubmissionKey, IReadOnlyList<FormRowChange>? Changes);

/// <summary>A submitted row operation, its existing key and checksum when applicable, and the field values supplied by the caller.</summary>
public record FormRowChange(string Operation, string? Key, string? Checksum, JsonElement? Values);
