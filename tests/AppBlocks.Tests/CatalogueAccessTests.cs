using System.Net.Http.Json;
using System.Text.Json;
using AurorisNet.AppBlocks.Connections;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// The backoffice catalogue the pickers read lists every data source with its columns, but a data source's connection name and row
/// source SQL only for an AppBlocks administrator; any other backoffice user gets them as null.
/// </summary>
[Collection("Standalone Umbraco")]
public sealed class CatalogueAccessTests
{
    private const string Catalogue = "/umbraco/management/api/v1/application-blocks/catalogue";

    [Fact]
    public async Task Only_an_AppBlocks_administrator_reads_a_data_sources_connection_and_source()
    {
        await using var site = await BlockSite.StartAsync();
        await site.WaitForPublishedAsync(BlockSite.FormPageKey);
        using var administrator = await site.SignInAsAdministratorAsync();
        var editorAccount = await site.CreateUserAsync("catalogue.editor", "catalogue.editor@example.invalid", "Catalogue editor");
        const string password = "Local-test-only-Editor91!";
        await site.SetPasswordAsync(editorAccount, password);
        using var editor = await site.SignInManagementApiAsync(editorAccount.Username, password);

        var forAdministrator = Lines(await administrator.GetFromJsonAsync<JsonElement>(Catalogue));
        Assert.Equal(ConnectionCatalog.ApplicationConnection, forAdministrator.GetProperty("connection").GetString());
        Assert.Equal("ORDER_LINES", forAdministrator.GetProperty("source").GetString());

        var forEditor = Lines(await editor.GetFromJsonAsync<JsonElement>(Catalogue));
        Assert.Equal(JsonValueKind.Null, forEditor.GetProperty("connection").ValueKind);
        Assert.Equal(JsonValueKind.Null, forEditor.GetProperty("source").ValueKind);
        // What the pickers need is still there.
        Assert.Equal(forAdministrator.GetProperty("columns").GetArrayLength(), forEditor.GetProperty("columns").GetArrayLength());
        Assert.NotEqual(0, forEditor.GetProperty("columns").GetArrayLength());
        Assert.Equal(forAdministrator.GetProperty("allowInsert").GetBoolean(), forEditor.GetProperty("allowInsert").GetBoolean());
        Assert.DoesNotContain("ORDER_LINES", forEditor.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>The published "orders.lines" data source's description in the catalogue's resources.</summary>
    private static JsonElement Lines(JsonElement catalogue)
        => catalogue.GetProperty("resources").EnumerateArray().Single(resource => resource.GetProperty("alias").GetString() == "orders.lines").GetProperty("dataSource");
}
