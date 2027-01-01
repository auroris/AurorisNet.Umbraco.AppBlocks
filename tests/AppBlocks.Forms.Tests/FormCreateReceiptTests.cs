using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.Logging.Abstractions;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>A create sent again with its submission key, for a form class that asks AppBlocks to remember its creates and for one that does not.</summary>
public sealed class FormCreateReceiptTests
{
    private readonly DataSourceReceipts receipts = new();
    private readonly string submission = Guid.NewGuid().ToString();
    private readonly Guid page = Guid.NewGuid(), block = Guid.NewGuid();

    [Fact]
    public async Task A_repeated_create_returns_the_first_record_as_it_is_now()
    {
        var notes = new Notes { RemembersCreates = true };
        var first = Record(await Submit(notes, "Hangar 2"));
        notes.Rows["1"] = "Hangar 2, corrected since";
        var again = Record(await Submit(notes, "Hangar 2"));
        Assert.Equal(("1", "1"), (first.Key, again.Key));
        Assert.Equal("Hangar 2, corrected since", again.Values["notes"]);
        Assert.Equal(1, notes.Creates);

        var other = await Submit(notes, "Hangar 3");
        Assert.Equal(422, other.Status);
        Assert.Contains("already used with different values", Assert.Single(((FormResult)other.Body!).Errors![""]));
        // Another visitor, and the same one on a fresh form, each make a record of their own.
        Assert.Equal("2", Record(await Submit(notes, "Hangar 2", member: "11")).Key);
        Assert.Equal("3", Record(await Submit(notes, "Hangar 2", submission: Guid.NewGuid().ToString())).Key);
        Assert.Equal(422, (await Submit(notes, "Hangar 2", submission: "not a key")).Status);
        Assert.Equal(3, notes.Creates);
    }

    [Fact]
    public async Task Without_the_setting_the_class_is_called_each_time()
    {
        var notes = new Notes();
        Assert.Equal("1", Record(await Submit(notes, "Hangar 2")).Key);
        Assert.Equal("2", Record(await Submit(notes, "Hangar 2")).Key);
    }

    [Fact]
    public async Task Two_creates_at_once_make_one_record()
    {
        var notes = new Notes { RemembersCreates = true, Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var both = new[] { Submit(notes, "Hangar 2"), Submit(notes, "Hangar 2") };
        notes.Gate.SetResult();
        Assert.Equal(["1", "1"], (await Task.WhenAll(both)).Select(result => Record(result).Key));
        Assert.Equal(1, notes.Creates);
    }

    [Fact]
    public async Task A_refused_or_failed_create_leaves_the_key_free()
    {
        var notes = new Notes { RemembersCreates = true, Answer = _ => FormResult.Invalid("notes", "Say which hangar.") };
        Assert.Equal(422, (await Submit(notes, "?")).Status);
        notes.Answer = _ => throw new InvalidOperationException("The store is down.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(notes, "Hangar 1"));
        notes.Answer = null;
        Assert.Equal(200, (await Submit(notes, "Hangar 2")).Status);
    }

    [Theory]
    [InlineData("denied", 200)]
    [InlineData("keyless", 200)]
    [InlineData("nothing", 204)]
    public async Task A_class_that_shows_no_record_back_still_has_a_repeated_create_acknowledged(string kind, int status)
    {
        var notes = new Notes { RemembersCreates = true, DenyLoad = kind == "denied" };
        if (kind == "keyless") notes.Answer = text => FormResult.Ok(new(null, null, new Dictionary<string, object?> { ["notes"] = text }, new()));
        if (kind == "nothing") notes.Answer = _ => new FormResult(204);
        var first = await Submit(notes, "Lost keys");
        var again = await Submit(notes, "Lost keys");
        Assert.Equal((status, status), (first.Status, again.Status));
        Assert.Equal(1, notes.Creates);
        if (status == 204) { Assert.Null(again.Body); return; }
        Assert.Equal("Lost keys", Record(again).Values["notes"]!.ToString());
        Assert.Equal(kind == "denied" ? "1" : null, Record(again).Key);
    }

    private static FormRecord Record(FormSubmissionResult result)
    {
        Assert.Equal(200, result.Status);
        return ((FormResult)result.Body!).Record!;
    }

    private Task<FormSubmissionResult> Submit(Notes notes, string text, string member = "10", string? submission = null)
    {
        var form = FormRecordEventsTests.Form(notes);
        var service = new FormSubmissionService([], new(null!, NullLogger<ListOfValuesService>.Instance), [], NullLoggerFactory.Instance, FormRecordEventsTests.Conditions(), receipts: receipts);
        var sent = new FormSubmission("1", null, JsonSerializer.SerializeToElement(new { notes = text }), submission ?? this.submission);
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, member)], "Identity.Application"));
        return service.SubmitAsync(form, null, sent, FormOperation.Create, new(caller, page, block, "1", sent.SubmissionKey), () => null, default);
    }

    private sealed class Notes : IFormResource
    {
        public bool RemembersCreates { get; init; }
        public bool DenyLoad { get; init; }
        public Func<string, FormResult>? Answer { get; set; }
        public TaskCompletionSource? Gate { get; init; }
        public int Creates;
        public Dictionary<string, string> Rows { get; } = [];
        public string Alias => "notes";
        public string ContractVersion => "1";
        public IReadOnlyList<FormField> Fields { get; } = [new("notes", "Notes", "text")];
        private FormResult Row(string? key) => FormResult.Ok(new(key, null, new Dictionary<string, object?> { ["notes"] = key is null ? null : Rows[key] }, new(Create: true)));
        public Task<FormResult> InitializeAsync(FormExecutionContext context, CancellationToken ct) => Task.FromResult(Row(null));
        public Task<FormResult> LoadAsync(string key, FormExecutionContext context, CancellationToken ct) => Task.FromResult(DenyLoad ? FormResult.Denied() : Row(key));
        public async Task<FormResult> CreateAsync(JsonElement input, FormExecutionContext context, CancellationToken ct)
        {
            if (Gate is not null) await Gate.Task;
            var text = input.GetProperty("notes").GetString()!;
            var made = Interlocked.Increment(ref Creates).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (Answer is not null) return Answer(text);
            Rows[made] = text;
            return Row(made);
        }
        public Task<FormResult> UpdateAsync(string key, JsonElement input, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
        public Task<FormResult> DeleteAsync(string key, string? checksum, FormExecutionContext context, CancellationToken ct) => Task.FromResult(FormResult.Denied());
    }
}
