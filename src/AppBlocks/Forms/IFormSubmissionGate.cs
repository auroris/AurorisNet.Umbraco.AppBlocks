namespace AurorisNet.AppBlocks.Forms;

/// <summary>A check on a submission's other controls that runs before the record is read or written.</summary>
public interface IFormSubmissionGate
{
    /// <summary>Whether this gate checks submissions of the form.</summary>
    bool Guards(FormDefinition form);
    /// <summary>The form's other controls without the gate's own, for a delete, which the gate leaves unchecked.</summary>
    IReadOnlyDictionary<string, string> WithoutChecks(FormDefinition form, IReadOnlyDictionary<string, string> formData);
    /// <summary>Checks a create or an update. A refusal stops the submission. FormData is what the resource receives.</summary>
    Task<FormGateResult> CheckAsync(FormDefinition form, IReadOnlyDictionary<string, string> formData, CancellationToken ct);
}

public sealed record FormGateResult(FormResult? Refusal, IReadOnlyDictionary<string, string> FormData);
