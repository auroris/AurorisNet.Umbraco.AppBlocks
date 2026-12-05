using System.Net;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.AntiSpam;
using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// A Tabular form block inside a form an Anti-spam block guards: a batch that creates or changes rows is checked as the form's own
/// create and update are, with the form's controls sent beside the changes, and a batch that only deletes is not checked.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class TabularAntiSpamTests
{
    [Fact]
    public async Task A_tabular_save_in_a_guarded_form_needs_the_forms_controls_except_for_a_delete_only_batch()
    {
        var honeypot = Guid.Empty;
        await using var site = await BlockSite.StartAsync(form => honeypot = AddHoneypot(form));
        await site.WaitForPublishedAsync(BlockSite.FormPageKey);
        var field = new AntiSpamBlock(honeypot, AntiSpamBlock.Honeypot, null, 0, null, null).HoneypotField;
        var member = site.CreateMember("tabular-spam", "tabular-spam@example.invalid", "Tabular spam member");
        using var client = await site.SignInMemberAsync(member);
        var lines = site.Tabular(client, BlockSite.FormPageKey, BlockPages.LinesBlock);
        var listed = await lines.ListAsync("id=4");
        Assert.True(listed.IsSuccess, listed.Problem);
        var before = listed.Rows.Count;

        // Without the form's controls, and with the honeypot filled in: refused, and nothing is written.
        var bare = await lines.SaveAsync([new TabularChange("create", Values: new { item = "Washer" })], query: "id=4");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bare.Response.StatusCode);
        var filled = await lines.SaveAsync([new TabularChange("create", Values: new { item = "Washer" })], new Dictionary<string, string> { [field] = "https://spam.example" }, "id=4");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, filled.Response.StatusCode);
        Assert.Equal(before, (await lines.ListAsync("id=4")).Rows.Count);

        // With the controls as a person's browser sends them: the row is saved.
        var saved = await lines.SaveAsync([new TabularChange("create", Values: new { item = "Washer" })], new Dictionary<string, string> { [field] = "" }, "id=4");
        Assert.True(saved.IsSuccess, saved.Problem);
        Assert.Equal(before + 1, saved.Rows.Count);
        var washer = saved.Rows.Single(row => row.GetProperty("values").GetProperty("item").GetString() == "Washer");

        // An update is checked as a create is.
        var update = new TabularChange("update", washer.GetProperty("key").GetString(), washer.GetProperty("checksum").GetString(), new { item = "Lock washer" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lines.SaveAsync([update], query: "id=4")).Response.StatusCode);

        // A batch that only deletes is not checked, as a form's delete is not.
        var delete = new TabularChange("delete", washer.GetProperty("key").GetString(), washer.GetProperty("checksum").GetString());
        var deleted = await lines.SaveAsync([delete], query: "id=4");
        Assert.True(deleted.IsSuccess, deleted.Problem);
        Assert.Equal(before, deleted.Rows.Count);
    }

    /// <summary>Puts a honeypot Anti-spam block in the Orders form's first area and returns its key.</summary>
    private static Guid AddHoneypot(JsonNode form)
    {
        var layout = BlockPages.Add(form, BlockDefinitionKeys.AntiSpamAlias, ("service", AntiSpamBlock.Honeypot));
        BlockPages.Layout(form)[0]!["areas"]![0]!["items"]!.AsArray().Add(layout);
        return Guid.Parse(layout["contentKey"]!.GetValue<string>());
    }
}
