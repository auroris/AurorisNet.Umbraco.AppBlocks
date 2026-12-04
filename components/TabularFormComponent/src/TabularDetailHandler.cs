using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.Blocks;

namespace AurorisNet.AppBlocks.Tabular;

internal sealed class TabularDetailHandler(FormResourceRegistry resources, IOptions<TabularOptions> limits, ILoggerFactory logs) : IFormDetailHandler
{
    private readonly ILogger logger = logs.CreateLogger("AurorisNet.AppBlocks.ApplicationTabular");
    public string Alias => BlockDefinitionKeys.TabularAlias;

    public async Task<(FormDetail? Detail, DataSourceRowsResult? Refusal)> PrepareAsync(FormDefinition form, BlockGridItem item,
        FormDetailSubmission submission, FormExecutionContext context, CancellationToken ct)
    {
        var block = TabularBlock.Read(item.Content, limits.Value.MaxRows);
        if (!block.OwnedByForm) return (null, Refused(422, VisitorText.Text["rowsOwnOwner", "This Tabular form block names its own owner, so its rows save on their own."]));
        if (await resources.FindAsync(block.DataSource) is not SqlDataSource source || block.LinkField.Length == 0)
            return (null, Refused(422, VisitorText.Format("rowsSourceUnpublished", "The data source {0} is not a published data source.", block.DataSource)));
        if (source.Problem is { } problem) return (null, Refused(503, VisitorText.Format("rowsSourceUnavailable", "The data source {0} is not available: {1}", block.DataSource, problem)));
        if (block.ReadOnly || form.IsReadOnly(item) || !await source.MayWriteAsync(context.Member, ct)) return (null, Refused(403, VisitorText.Text["rowsReadOnly", "This tabular form is read only."]));
        if (submission.Revision != TabularOperations.Revision(source)) return (null, Refused(409, VisitorText.Text["rowsChanged", "These rows have changed. Reload the page before saving."]));
        if (submission.Changes is null) return (null, new(400));
        if (TabularOperations.Changes(block, source, submission.Changes, out var changes) is { } refused)
            return (null, Refused(refused.Status, refused.Message, refused.Index, refused.Field));
        var batch = new DataSourceDetailBatch(item.ContentKey, source, block.LinkField, changes!, block.MaxRows,
            new FormExecutionContext(context.Member, context.PageKey, item.ContentKey, TabularOperations.Revision(source),
                submission.SubmissionKey ?? context.SubmissionKey, context.Parameters));
        return (new PreparedRows(batch, block, form.Resource.Alias, logger), null);
    }

    private static DataSourceRowsResult Refused(int status, string message, int? index = null, string field = "") =>
        new(status, Index: index, Errors: new Dictionary<string, string[]> { [field] = [message] });

    private sealed class PreparedRows(DataSourceDetailBatch batch, TabularBlock block, string ownerAlias, ILogger logger) : FormDetail(batch)
    {
        public override void Audit(string? owner, int status) =>
            TabularOperations.Audit(logger, "save", Batch.Source.Alias, ownerAlias, owner, Batch.Context.Member, status);

        public override async Task<object> AnswerAsync(FormDefinition form, string? owner, DataSourceRowsResult rows, Func<string?> antiforgeryToken, CancellationToken ct) =>
            new { block = Batch.Block, list = await TabularOperations.Answer(block with { ReadOnly = form.IsReadOnly(Batch.Block) || block.ReadOnly },
                Batch.Source, Batch.Context.Member, ownerAlias, owner, rows, antiforgeryToken, ct) };
    }
}
