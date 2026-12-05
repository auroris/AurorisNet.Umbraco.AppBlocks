using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// A record deleted through its form takes its files with it: the forms layer tells the installed Attachments plugin, which purges
/// the links and the files stored under the record's key, so nothing is left for a later record that is handed the same key.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class AttachmentRecordDeletionTests
{
    private const string Resource = "deletable.orders";
    // One key for every scope's instance, so the form's definition version stays the same from the load to the write.
    private static readonly Guid SourceKey = BlockDefinitionKeys.Key("block-site:deletable-orders-source");

    [Fact]
    public async Task Deleting_a_record_through_its_form_purges_the_files_stored_under_it()
    {
        await using var site = await BlockSite.BootAsync(configure: builder => builder.Services.AddScoped<IFormResource>(services => new SqlDataSource(new DataSourceDefinition {
            Key = SourceKey, Name = "Deletable orders", Alias = Resource, Connection = ConnectionCatalog.ApplicationConnection, Source = "ORDERS",
            Access = DataSourceAccess.NotPublic, KeyColumns = ["ORDER_ID"], AllowInsert = true, AllowUpdate = true, AllowDelete = true,
        }, services.GetRequiredService<DataSourceRuntime>(), services.GetRequiredService<IDataSourceUserResolver>(), services.GetServices<IDataSourcePolicy>())));
        await site.PublishAsync();
        var (page, form, filesBlock) = await PublishDeletablePageAsync(site);
        await site.WaitForPublishedAsync(page);

        var member = site.CreateMember("deleter", "deleter@example.invalid", "Deleting member");
        using var client = await site.SignInMemberAsync(member);
        var forms = new FormsClient(client, site.PathBase, page, form);
        var started = await forms.LoadAsync();
        Assert.True(started.IsSuccess, $"{started.Response.StatusCode}: {started.Body}");
        var created = await forms.CreateAsync(new { customer = "Short-lived" });
        Assert.True(created.IsSuccess, $"{created.Response.StatusCode}: {created.Body}");
        var key = created.RecordKey!;
        var query = "id=" + key;

        var files = site.Attachments(client, page, filesBlock);
        var list = await files.ListAsync(query);
        Assert.True(list.IsSuccess, list.Problem);
        foreach (var name in new[] { "invoice.txt", "receipt.txt" })
        {
            var uploaded = await files.UploadAsync(new(name, "text/plain", Encoding.UTF8.GetBytes(name)), query: query);
            Assert.Equal(HttpStatusCode.Created, uploaded.Response.StatusCode);
        }
        Assert.Equal(2, Count(site, $"SELECT COUNT(*) FROM APP_ATTACHMENT_LINK WHERE OWNER_KEY = '{key}'"));
        // Another record's file stays where it is.
        var other = await forms.CreateAsync(new { customer = "Long-lived" });
        Assert.True(other.IsSuccess, other.Problem);
        Assert.True((await files.ListAsync("id=" + other.RecordKey)).IsSuccess);
        Assert.Equal(HttpStatusCode.Created, (await files.UploadAsync(new("kept.txt", "text/plain", Encoding.UTF8.GetBytes("kept")), query: "id=" + other.RecordKey)).Response.StatusCode);
        var filesBefore = Count(site, "SELECT COUNT(*) FROM APP_ATTACHMENT");

        Assert.True((await forms.LoadAsync(key)).IsSuccess);
        using (var deleted = await forms.DeleteAsync(key, null, query))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Equal(0, Count(site, $"SELECT COUNT(*) FROM ORDERS WHERE ORDER_ID = {key}"));
        Assert.Equal(0, Count(site, $"SELECT COUNT(*) FROM APP_ATTACHMENT_LINK WHERE OWNER_KEY = '{key}'"));
        Assert.Equal(filesBefore - 2, Count(site, "SELECT COUNT(*) FROM APP_ATTACHMENT"));
        Assert.Equal(1, Count(site, $"SELECT COUNT(*) FROM APP_ATTACHMENT_LINK WHERE OWNER_KEY = '{other.RecordKey}'"));
    }

    /// <summary>A page holding a form over <see cref="Resource"/> with a customer field and an Attachments block the form owns.</summary>
    private static async Task<(Guid Page, Guid Form, Guid Files)> PublishDeletablePageAsync(BlockSite site)
    {
        var content = BlockPages.Empty();
        var customer = BlockPages.Add(content, "appText", ("field", "customer"));
        var files = BlockPages.Add(content, BlockDefinitionKeys.AttachmentsAlias, ("heading", "Files"));
        var actions = BlockPages.Add(content, "appActions", ("saveLabel", "Save"));
        BlockPages.Layout(content).Add(BlockPages.FormBlock(content, Resource, [customer, files], [actions]));
        var form = Guid.Parse(BlockPages.Blocks(content, "appForm").Single()["key"]!.GetValue<string>());
        var pageKey = BlockDefinitionKeys.Key("block-site:deletable-orders");
        using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentService>();
#pragma warning disable CS0618
        var home = contents.GetById(BlockDefinitionKeys.Key("block-site:home"))!;
        var page = contents.Create("Deletable orders", home.Id, BlockSite.PageAlias);
        page.Key = pageKey;
        page.SetValue(BlockSite.BodyAlias, content.ToJsonString());
        Assert.True(contents.Save(page).Success);
        var published = contents.Publish(page, ["*"]);
        Assert.True(published.Success, string.Join("; ", published.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
        await Task.CompletedTask;
        return (pageKey, form, Guid.Parse(files["contentKey"]!.GetValue<string>()));
    }

    private static int Count(BlockSite site, string sql)
    {
        using var connection = site.OpenDatabase();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
