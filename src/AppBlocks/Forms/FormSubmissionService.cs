using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using AurorisNet.AppBlocks.Attachments;
using static AurorisNet.AppBlocks.Attachments.AttachmentRecordNotifications;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Forms;

internal enum FormOperation { Create, Update, Delete }
internal sealed record FormSubmissionResult(int Status, object? Body = null);

/// <summary>Validates and saves an admitted form submission, including its detail rows. HTTP admission and antiforgery belong to the caller.</summary>
internal sealed class FormSubmissionService(IEnumerable<IFormSubmissionGate> gates, FormChoices choices, IEnumerable<IFormDetailHandler> detailHandlers,
    ILoggerFactory logs, BlockConditions conditions, IEnumerable<IFormSubmissionProcessor>? processors = null,
    IEnumerable<IAttachmentRecordEvents>? recordEvents = null, IDataSourceReceiptStore? receipts = null)
{
    private readonly ILogger logger = logs.CreateLogger("AurorisNet.AppBlocks.ApplicationForms");
    private static FormSubmissionResult Result(FormResult result) => new(result.Status, result.Status == 204 ? null : result);

    public async Task<FormSubmissionResult> SubmitAsync(FormDefinition form, string? key, FormSubmission submission, FormOperation operation,
        FormExecutionContext context, Func<string?> antiforgeryToken, CancellationToken ct)
    {
        var member = context.Member;
        Task<FormResult>? baseline = null;
        async Task<FormRecord?> ReadBaseline() => (await (baseline ??= form.LoadAsync(key, context with { FormData = FormRequestValues.NoFormData }, ct))).Record;
        form = await conditions.ForFormAsync(form, member, ReadBaseline, false, ct);
        if (baseline is not null && await baseline is { Record: null } unavailable) return Result(unavailable);
        if (form.ViewOnly) return new(403);
        if (form.ReadOnlyFields.Count > 0 && context.FormData.Count > 0)
        {
            var controls = new Dictionary<string, string>(context.FormData, StringComparer.OrdinalIgnoreCase);
            foreach (var field in form.ReadOnlyFields) controls.Remove(field);
            context = context with { FormData = controls };
        }
        if (operation == FormOperation.Delete) {
            // Nothing to check on a delete, which only ever acts on a record the class allows; its token still stops here.
            foreach (var gate in gates.Where(gate => gate.Guards(form)))
                context = context with { FormData = gate.WithoutChecks(form, context.FormData) };
            var current = await (baseline ?? form.LoadAsync(key!, context, ct));
            if (current.Record is null) return Result(current);
            if (current.Record.Checksum is { } expected && expected != submission.Checksum) return Result(FormResult.Conflict());
            key = current.Record.Key ?? key;
            var deletion = await form.Resource.DeleteAsync(key!, submission.Checksum, context, ct);
            Audit(operation, form.Resource.Alias, key, member, deletion.Status);
            // The runtime reads only an empty answer as "the record is gone", so a class that reports success with no record means just that.
            if (deletion is not { Status: >= 200 and < 300, Record: null }) return Result(await ProjectAsync(form, deletion, member, ct));
            await NotifyDeletedAsync(form.Resource, [key!], recordEvents ?? [], logger);
            return new(204);
        }
        // Check the shape and field permissions before the gates. For an update, compare field values with the
        // stored record only after admission, unless the access rules already needed that record.
        var stored = key is null || baseline is null ? null : (await baseline).Record;
        var errors = form.Validate(submission.Values, key is null, stored?.Values, checkValues: key is null || stored is not null);
        if (errors.Count > 0) return Result(new(422, Errors: errors));
        // Each detail handler checks its rows before anything is written.
        IReadOnlyList<FormDetail>? details = null;
        if (submission.Details is { Count: > 0 } sent)
        {
            var (resolved, unresolved) = await DetailsAsync(form, sent, context, ct);
            if (unresolved is not null) return unresolved;
            details = resolved;
        }
        // Validate the fields before spending a one-use token. An item-based security condition may already have read the record.
        foreach (var gate in gates.Where(gate => gate.Guards(form)))
        {
            var check = await gate.CheckAsync(form, context.FormData, ct);
            if (check.Refusal is { } refusal) {
                Audit(operation, form.Resource.Alias, key, member, refusal.Status);
                return Result(refusal);
            }
            context = context with { FormData = check.FormData };
        }
        if (key is not null && stored is null)
        {
            var current = await form.LoadAsync(key, context, ct);
            stored = current.Record;
            if (stored is null) return Result(current);
            errors = form.Validate(submission.Values, false, stored.Values);
            if (errors.Count > 0) return Result(new(422, Errors: errors));
        }
        var values = submission.Values;
        if (key is not null && stored is not null) {
            key = stored.Key ?? key;
            if (stored.Checksum is { } expected && expected != submission.Checksum) return Result(FormResult.Conflict());
            // Omission preserves the current value. Explicit null remains a deliberate change.
            var merged = stored.Values.Where(p => form.Resource.Fields.Any(f => f.Key == p.Key && !f.ReadOnly)).ToDictionary(p => p.Key, p => p.Value);
            foreach (var value in values.EnumerateObject()) merged[value.Name] = value.Value.Clone();
            values = JsonSerializer.SerializeToElement(merged);
        }
        if (context.ParentScope is { } scope) {
            if (submission.Values.TryGetProperty(scope.Field, out var supplied) && supplied.ToString() != scope.Value)
                return Result(FormResult.Invalid(scope.Field, VisitorText.Text["parentLocked", "The parent record cannot be changed through this form."]));
            var linked = values.Deserialize<Dictionary<string, JsonElement>>()!;
            linked[scope.Field] = JsonSerializer.SerializeToElement(scope.Value);
            values = JsonSerializer.SerializeToElement(linked);
        }
        var beforeSave = new List<Func<CancellationToken, Task<FormResult?>>>();
        context = context with { BeforeSave = beforeSave.Add, HasDetailChanges = details?.Any(d => d.Batch.Changes.Count > 0) == true };
        var beforeProcessors = values;
        foreach (var processor in processors ?? []) {
            var processed = await processor.ProcessAsync(form, values, stored, context, ct);
            if (processed.Refusal is { } denied) return Result(denied);
            values = processed.Values;
        }
        if (context.ParentScope is { } verified && (!values.TryGetProperty(verified.Field, out var parent) || parent.ToString() != verified.Value))
            return Result(FormResult.Invalid(verified.Field, VisitorText.Text["parentLocked", "The parent record cannot be changed through this form."]));
        if (form.Rules.Count > 0) {
            var ruleRecord = stored;
            if (ruleRecord is null) {
                var initial = await (baseline ?? form.LoadAsync(null, context, ct));
                if (initial.Record is null) return Result(initial);
                ruleRecord = initial.Record;
            }
            var effective = new Dictionary<string, object?>(ruleRecord.Values);
            foreach (var property in values.EnumerateObject()) effective[property.Name] = property.Value;
            var required = form.Fields.Where(b => b.Content.Value<bool>("required")).Select(b => b.Content.Value<string>("field")!).ToHashSet(StringComparer.Ordinal);
            var ruleErrors = FieldRule.Validate(form.Rules.Where(r => !form.IsFieldReadOnly(r.Field)).ToArray(),
                JsonSerializer.SerializeToElement(effective), submission.Values, ruleRecord, required);
            if (ruleErrors.Count > 0) return Result(new(422, Errors: ruleErrors));
        }
        var choiceErrors = await choices.ValidateAsync(form, values, context, ct, stored?.Values);
        if (choiceErrors.Count > 0) return Result(new(422, Errors: choiceErrors));
        foreach (var action in beforeSave)
            if (await action(ct) is { } refusal) return Result(refusal);
        // Let resources that merge with the current row avoid writing masked or stale loaded values.
        if (key is not null && form.Resource.AcceptsPartialUpdates)
            values = PartialUpdateValues(form, submission.Values, beforeProcessors, values, context.ParentScope?.Field);
        if (details is not null) return await SaveWithDetailsAsync(form, key, values, submission, details, context, operation, member, antiforgeryToken, ct);
        var result = key is null ? await CreateAsync(form, values, submission.Values, context, ct)
            : await form.Resource.UpdateAsync(key, values, submission.Checksum, context, ct);
        Audit(operation, form.Resource.Alias, key ?? result.Record?.Key, member, result.Status);
        return Result(await ProjectAsync(form, result, member, ct));
    }

    // What a receipt's key says the create answered: a record under its key, a record the class gives no key, or success alone.
    private const char Keyed = 'k', Keyless = 'r', NoRecord = 'n';

    /// <summary>
    /// Creates the record, once for each submission when the class asks AppBlocks to remember its creates
    /// (<see cref="IFormResource.RemembersCreates"/>). Creates with one submission key wait for each other, and a repeated one answers
    /// with the record as it is now. A refused or failed create leaves no receipt, so the corrected values can use the same key.
    /// </summary>
    private async Task<FormResult> CreateAsync(FormDefinition form, JsonElement values, JsonElement submitted, FormExecutionContext context, CancellationToken ct)
    {
        if (receipts is null || !form.Resource.RemembersCreates) return await form.Resource.CreateAsync(values, context, ct);
        if (!Guid.TryParse(context.SubmissionKey, out var submission))
            return FormResult.Invalid("", VisitorText.Text["submissionIdRequired", "A submission identifier is required."]);
        // The caller is part of the receipt, so one person's key never answers with another's record.
        var caller = string.Join(",", context.Member.Identities.Where(identity => identity.IsAuthenticated)
            .Select(identity => identity.AuthenticationType + "=" + identity.FindFirst(ClaimTypes.NameIdentifier)?.Value));
        var receipt = $"form:{form.Resource.Alias}:{caller}:{context.PageKey:N}:{context.FormKey:N}:{submission:N}";
        // What the browser sent, not what the processors made of it, which can differ from one attempt to the next.
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            parent = context.ParentScope?.Value,
            values = submitted.EnumerateObject().OrderBy(value => value.Name, StringComparer.Ordinal).Select(value => new { value.Name, Value = value.Value.GetRawText() }).ToArray(),
        })));
        await using var gate = await receipts.EnterAsync([receipt], ct);
        if (await receipts.FindAsync(receipt, ct) is { } earlier)
        {
            if (earlier.Hash != hash)
                return FormResult.Invalid("", VisitorText.Text["submissionValueConflict", "This submission was already used with different values. Reload the form."]);
            if (earlier.Key[0] == NoRecord) return new FormResult(204);
            var key = earlier.Key[0] == Keyed ? earlier.Key[1..] : null;
            var saved = key is null ? null : await form.LoadAsync(key, context with { SubmissionKey = null, FormData = FormRequestValues.NoFormData }, ct);
            // A class that takes records and lets their author read none back still gets its create acknowledged, with what was sent.
            return saved is not null and not { Status: 403 } ? saved
                : FormResult.Ok(new(key, null, submitted.EnumerateObject().ToDictionary(value => value.Name, value => (object?)value.Value.Clone()), new()));
        }
        var result = await form.Resource.CreateAsync(values, context, ct);
        if (result.Status is >= 200 and < 300)
            await receipts.AddAsync(receipt, new(result.Record is null ? $"{NoRecord}" : result.Record.Key is { } made ? Keyed + made : $"{Keyless}", hash), ct);
        return result;
    }

    private async Task<FormResult> ProjectAsync(FormDefinition form, FormResult result, ClaimsPrincipal member, CancellationToken ct)
    {
        if (result.Record is null) return result;
        var after = await conditions.ForFormAsync(form, member, () => Task.FromResult<FormRecord?>(result.Record), false, ct);
        return result with { Record = after.Project(result.Record) };
    }

    /// <summary>
    /// A refusal of a detail batch, naming the block and, when one change caused it, that change's position. When the record and earlier
    /// blocks were saved before it, as without a shared transaction, it carries the saved record and those blocks' rows.
    /// </summary>
    private static FormSubmissionResult DetailRefusal(Guid block, int status, int? index, IReadOnlyDictionary<string, string[]>? errors, FormRecord? record = null,
        IReadOnlyList<object>? saved = null)
        => new(status, new { status, block, index, errors = errors ?? new Dictionary<string, string[]>(), record, details = saved });

    private static FormSubmissionResult DetailRefusal(Guid block, int status, string message) => DetailRefusal(block, status, null, new Dictionary<string, string[]> { [""] = [message] });

    /// <summary>
    /// Resolves each submitted block once inside the admitted form. Its handler checks the block settings, caller and revision
    /// before returning the batch the data source will save.
    /// </summary>
    private async Task<(IReadOnlyList<FormDetail>? Details, FormSubmissionResult? Refusal)> DetailsAsync(FormDefinition form, IReadOnlyList<FormDetailSubmission> sent,
        FormExecutionContext context, CancellationToken ct)
    {
        var blocks = AppBlockContent.Flatten(form.Block.Areas.SelectMany(a => a), form.Culture).Where(b => form.Includes(b)).ToArray();
        var details = new List<FormDetail>(sent.Count);
        foreach (var detail in sent)
        {
            if (detail is null) return (null, new FormSubmissionResult(400));
            if (details.Any(d => d.Batch.Block == detail.Block)) return (null, DetailRefusal(detail.Block, 422, VisitorText.Text["rowsOnce", "Submit changes for each tabular block only once per request."]));
            if (blocks.FirstOrDefault(b => b.ContentKey == detail.Block) is not { } item ||
                detailHandlers.FirstOrDefault(handler => handler.Alias == item.Content.ContentType.Alias) is not { } handler)
                return (null, DetailRefusal(detail.Block, 422, VisitorText.Text["rowsUnknownBlock", "This form has no detail block for these rows."]));
            var (prepared, refusal) = await handler.PrepareAsync(form, item, detail, context, ct);
            if (refusal is not null)
                return (null, refusal.Status == 400 && refusal.Errors is null ? new(400) : DetailRefusal(detail.Block, refusal.Status, refusal.Index, refusal.Errors));
            details.Add(prepared ?? throw new InvalidOperationException($"The detail handler for {handler.Alias} returned no batch."));
        }
        return (details, null);
    }

    /// <summary>
    /// A transactional resource saves the record and all compatible batches together. Otherwise the record is saved first,
    /// then each block's rows. A failed batch leaves the record and earlier batches saved and returns the record with the refusal.
    /// </summary>
    private async Task<FormSubmissionResult> SaveWithDetailsAsync(FormDefinition form, string? key, JsonElement values, FormSubmission submission, IReadOnlyList<FormDetail> details,
        FormExecutionContext context, FormOperation operation, ClaimsPrincipal member, Func<string?> antiforgeryToken, CancellationToken ct)
    {
        FormResult result;
        var answers = new List<object>(details.Count);
        if (form.Resource is ITransactionalFormResource master && details.All(d => master.SharesConnectionWith(d.Batch.Source)))
        {
            // As in steps below: a block the saved record makes read only, or omits, refuses its rows, here before anything commits.
            FormDefinition? afterSave = null;
            FormRecord? checkedRecord = null;
            async Task<int?> LockedDetail(FormRecord written, CancellationToken token)
            {
                afterSave = await conditions.ForFormAsync(form, member, () => Task.FromResult<FormRecord?>(written), false, token);
                checkedRecord = written;
                for (var i = 0; i < details.Count; i++)
                    if (afterSave.IsReadOnly(details[i].Batch.Block)) return i;
                return null;
            }
            var saved = await master.SaveWithDetailsAsync(key, values, submission.Checksum, details.Select(d => d.Batch).ToArray(), context, LockedDetail, ct);
            result = saved.Master;
            Audit(operation, form.Resource.Alias, key ?? result.Record?.Key, member, saved.Status);
            if (saved.Refusal is { } refusal)
            {
                var failed = details[saved.Detail!.Value];
                failed.Audit(key, refusal.Status);
                return DetailRefusal(failed.Batch.Block, refusal.Status, refusal.Index, refusal.Errors);
            }
            if (result.Record is null) return Result(result);
            if (saved.Details is { } committed)
                for (var i = 0; i < committed.Count; i++)
                    await NotifyDeletedAsync(details[i].Batch.Source, committed[i].DeletedKeys, recordEvents ?? [], logger);
            // A retry answered from its receipt never reached the check, nor did a record whose read back differs from what was checked.
            form = afterSave is not null && ReferenceEquals(checkedRecord, result.Record) ? afterSave
                : await conditions.ForFormAsync(form, member, () => Task.FromResult<FormRecord?>(result.Record), false, ct);
            if (result.Status != 200) return Result(result with { Record = form.Project(result.Record) });
            for (var i = 0; i < details.Count; i++)
            {
                details[i].Audit(result.Record.Key, 200);
                if (form.DeniedBlocks.Contains(details[i].Batch.Block)) continue;
                answers.Add(await details[i].AnswerAsync(form, result.Record.Key, saved.Details![i], antiforgeryToken, ct));
            }
            return new(200, new { record = form.Project(result.Record), details = answers });
        }

        result = key is null ? await CreateAsync(form, values, submission.Values, context, ct) : await form.Resource.UpdateAsync(key, values, submission.Checksum, context, ct);
        Audit(operation, form.Resource.Alias, key ?? result.Record?.Key, member, result.Status);
        if (result.Record is null) return Result(result);
        form = await conditions.ForFormAsync(form, member, () => Task.FromResult<FormRecord?>(result.Record), false, ct);
        if (result.Status != 200) return Result(result with { Record = form.Project(result.Record) });
        var record = form.Project(result.Record);
        if (result.Record.Key is not { } owner)
            return DetailRefusal(details[0].Batch.Block, 422, null, new Dictionary<string, string[]> { [""] = [VisitorText.Text["rowsNoKey", "This record has no key, so its rows cannot be saved with it."]] }, record);
        foreach (var detail in details)
        {
            var batch = detail.Batch;
            if (form.IsReadOnly(batch.Block)) return DetailRefusal(batch.Block, 403, null, null, record, answers);
            var rows = await batch.Source.SaveRowsAsync(new DataSourceScope(batch.LinkField, owner), batch.Changes, batch.Context, batch.MaximumRows, ct);
            detail.Audit(owner, rows.Status);
            if (rows.Status != 200) return DetailRefusal(batch.Block, rows.Status, rows.Index, rows.Errors, record, answers);
            await NotifyDeletedAsync(batch.Source, rows.DeletedKeys, recordEvents ?? [], logger);
            answers.Add(await detail.AnswerAsync(form, owner, rows, antiforgeryToken, ct));
        }
        return new(200, new { record, details = answers });
    }

    internal static JsonElement PartialUpdateValues(FormDefinition form, JsonElement submitted, JsonElement beforeProcessors, JsonElement processed, string? parentField)
    {
        return JsonSerializer.SerializeToElement(processed.EnumerateObject()
            .Where(p => !form.IsFieldReadOnly(p.Name) && (submitted.TryGetProperty(p.Name, out _) || p.Name == parentField
                || !beforeProcessors.TryGetProperty(p.Name, out var previous) || !JsonElement.DeepEquals(previous, p.Value)))
            .ToDictionary(p => p.Name, p => p.Value));
    }

    private void Audit(FormOperation operation, string resource, string? key, ClaimsPrincipal member, int status)
        => logger.LogInformation(
            "Form operation {Operation} on {Resource}/{Key} by {Member} returned {Status}", operation.ToString().ToLowerInvariant(), resource, key,
            member.FindFirstValue(ClaimTypes.NameIdentifier) ?? BlockOwnerAccess.AnonymousActor, status);
}
