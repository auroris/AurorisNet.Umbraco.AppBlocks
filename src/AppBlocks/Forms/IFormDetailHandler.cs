using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core.Models.Blocks;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>Resolves a detail block's submitted rows before any part of the form is written.</summary>
public interface IFormDetailHandler
{
    string Alias { get; }

    /// <summary>Returns the batch to save with the parent, or a refusal with the failing row and field errors.</summary>
    Task<(FormDetail? Detail, DataSourceRowsResult? Refusal)> PrepareAsync(FormDefinition form, BlockGridItem item,
        FormDetailSubmission submission, FormExecutionContext context, CancellationToken ct);
}

/// <summary>The form coordinates the transaction. The block audits its save and supplies its own response for the saved rows.</summary>
public abstract class FormDetail(DataSourceDetailBatch batch)
{
    public DataSourceDetailBatch Batch { get; } = batch;
    public abstract void Audit(string? owner, int status);
    public abstract Task<object> AnswerAsync(FormDefinition form, string? owner, DataSourceRowsResult rows, Func<string?> antiforgeryToken, CancellationToken ct);
}
