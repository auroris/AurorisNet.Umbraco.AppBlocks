using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AurorisNet.AppBlocks.AccountPickers;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using AurorisNet.AppBlocks.Setup;
using AurorisNet.AppBlocks.Testing;
using AurorisNet.AppBlocks.Tests;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

[Collection("Standalone Umbraco")]
[Trait("Category", "Site")]
public sealed class MissingFormPluginTests
{
    [Fact]
    public async Task Published_forms_require_their_plugins_before_and_after_resetting_the_grid()
    {
        // Umbraco assembly exclusions affect later hosts in the same process.
        const string rootVariable = "APPBLOCKS_MISSING_FORM_PLUGIN_ROOT";
        if (Environment.GetEnvironmentVariable(rootVariable) is { Length: > 0 } childRoot)
        {
            await CheckPublishedSiteAsync(childRoot);
            return;
        }

        var root = SiteDiagnostics.CreateTempSubdirectory("appblocks-missing-plugin-").FullName;
        try
        {
            var runner = Path.ChangeExtension(typeof(MissingFormPluginTests).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);
            var start = new ProcessStartInfo(runner)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            start.ArgumentList.Add("--filter-method");
            start.ArgumentList.Add(typeof(MissingFormPluginTests).FullName + "." + nameof(Published_forms_require_their_plugins_before_and_after_resetting_the_grid));
            start.ArgumentList.Add("--minimum-expected-tests");
            start.ArgumentList.Add("1");
            start.ArgumentList.Add("--fail-skips");
            start.ArgumentList.Add("on");
            start.Environment[rootVariable] = root;
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            Assert.True(process.ExitCode == 0, await output + await errors);
        }
        finally { SiteDiagnostics.Delete(root); }
    }

    private static async Task CheckPublishedSiteAsync(string root)
    {
        Guid pickerForm, spamForm, plainForm;
        var revisions = new Dictionary<Guid, string?>();
        await using (var installed = await BlockSite.BootAsync(root))
        {
            using var installedScope = installed.CreateScope();
            await installedScope.ServiceProvider.GetRequiredService<BlockGridAllowances>().ApplyAsync(default);
            await installed.PublishAsync();
            var page = BlockPages.Empty();
            Guid AddForm(params JsonNode[] controls)
            {
                var form = BlockPages.FormBlock(page, SampleOrdersResource.ResourceAlias, [BlockPages.Add(page, "appText", ("field", "notes")), .. controls], []);
                BlockPages.Layout(page).Add(form);
                return Guid.Parse(form["contentKey"]!.ToString());
            }
            pickerForm = AddForm(BlockPages.Add(page, UmbracoAccountPickerBlock.AliasName, ("identityField", "notes"), ("accountType", "Members")));
            spamForm = AddForm(BlockPages.Add(page, BlockDefinitionKeys.AntiSpamAlias, ("service", "Honeypot")));
            plainForm = AddForm(BlockPages.Add(page, BlockDefinitionKeys.HtmlAlias, ("html", "<p>Site markup</p>")));
            var contents = installedScope.ServiceProvider.GetRequiredService<IContentService>();
            var editedPage = contents.GetById(BlockSite.FormPageKey)!;
            editedPage.SetValue(BlockSite.BodyAlias, page.ToJsonString());
#pragma warning disable CS0618
            Assert.True(contents.Save(editedPage).Success);
            var result = contents.Publish(editedPage, ["*"]);
            Assert.True(result.Success, string.Join(" ", result.EventMessages?.GetAll().Select(m => m.Message) ?? []));
#pragma warning restore CS0618
            await installed.WaitForPublishedAsync(BlockSite.FormPageKey);
            using var context = installedScope.ServiceProvider.GetRequiredService<IUmbracoContextFactory>().EnsureUmbracoContext();
            var published = (await context.UmbracoContext.Content!.GetByIdAsync(BlockSite.FormPageKey, false))!;
            var resources = installedScope.ServiceProvider.GetRequiredService<FormResourceRegistry>();
            using var client = await installed.SignInMemberAsync(installed.CreateMember("before.removal", "before@example.test", "Before"));
            foreach (var key in new[] { pickerForm, spamForm, plainForm })
            {
                string? problem = null;
                var form = await FormDefinition.ResolveAsync(published, key, resources, reportProblem: reason => problem = reason);
                Assert.True(form is not null, problem);
                var loaded = await new FormsClient(client, "", BlockSite.FormPageKey, key).LoadAsync("4");
                loaded.EnsureSuccess();
                revisions[key] = loaded.DefinitionVersion;
            }
        }

        await using var upgraded = await BlockSite.BootAsync(root, excludedAssemblies: ["AppBlocks.AccountPickers", "AppBlocks.PeoplePickerFormComponent", "AppBlocks.AntiSpam", "AppBlocks.AntiSpamFormComponent"]);
        using var scope = upgraded.CreateScope();
        var services = scope.ServiceProvider;
        Assert.DoesNotContain(services.GetServices<IAppBlockPlugin>(), p => p.Alias is UmbracoAccountPickerBlock.AliasName or BlockDefinitionKeys.AntiSpamAlias);
        using var visitor = await upgraded.SignInMemberAsync(upgraded.CreateMember("after.removal", "after@example.test", "After"));
        async Task CheckForms()
        {
            foreach (var key in new[] { pickerForm, spamForm })
            {
                var load = await new FormsClient(visitor, "", BlockSite.FormPageKey, key).LoadAsync("4");
                Assert.Equal(HttpStatusCode.UnprocessableEntity, load.Response.StatusCode);
                Assert.Equal("The form definition is not valid.", load.Problem);
                using var submit = await visitor.PostAsJsonAsync($"/api/forms/{BlockSite.FormPageKey}/{key}",
                    new { values = new { }, definitionVersion = revisions[key], submissionKey = Guid.NewGuid().ToString() });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);
                Assert.Contains("The form definition is not valid.", await submit.Content.ReadAsStringAsync());
            }
            (await new FormsClient(visitor, "", BlockSite.FormPageKey, plainForm).LoadAsync("4")).EnsureSuccess();
        }
        await CheckForms();
        // The new package's grid has no allowances for the removed plugins. Umbraco now filters
        // those saved blocks out of its published model; the same forms must remain unavailable.
        await services.GetRequiredService<SchemaInstaller>().ReinstallAsync(default);
        using var reference = services.GetRequiredService<IUmbracoContextFactory>().EnsureUmbracoContext();
        var resetPage = (await reference.UmbracoContext.Content!.GetByIdAsync(BlockSite.FormPageKey, false))!;
        Assert.DoesNotContain(AppBlockContent.Flatten(AppBlockContent.Blocks(resetPage)),
            item => item.Content.ContentType.Alias is UmbracoAccountPickerBlock.AliasName or BlockDefinitionKeys.AntiSpamAlias);
        await CheckForms();
    }
}
