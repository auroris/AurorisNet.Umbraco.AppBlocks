using AurorisNet.AppBlocks.Setup;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;

namespace AurorisNet.AppBlocks.Tests;

[Collection("Standalone Umbraco")]
public sealed class ContentPatcherTests
{
    [Fact]
    public async Task A_patch_changes_the_published_version_and_keeps_an_editors_draft_as_a_draft()
    {
        await using var site = await BlockSite.StartAsync();
        using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentService>();
        var patcher = services.GetRequiredService<ContentPatcher>();
        var types = services.GetRequiredService<IContentTypeService>();
        var shortStrings = services.GetRequiredService<IShortStringHelper>();
        var text = (await services.GetRequiredService<IDataTypeService>().GetAsync(Constants.DataTypes.Guids.TextareaGuid))!;
        // A note that gains a line, once: a value that already has it is left alone.
        static string? AddLine(string? value) => value is null || value.Contains("patched") ? null : value + "\npatched";
#pragma warning disable CS0618
        IContent Note(string name, string alias, string value, string? culture)
        {
            var note = contents.Create(name, -1, alias);
            if (culture is not null) note.SetCultureName(name, culture);
            note.SetValue("body", value, culture);
            Assert.True(contents.Save(note).Success);
            Assert.True(contents.Publish(note, [culture ?? "*"]).Success);
            return contents.GetById(note.Key)!;
        }
        foreach (var culture in new[] { null, "en" })
        {
            var alias = culture is null ? "patchNote" : "patchNoteByCulture";
            var type = new ContentType(shortStrings, -1) { Alias = alias, Name = alias, AllowedAsRoot = true, Variations = culture is null ? ContentVariation.Nothing : ContentVariation.Culture };
            type.AddPropertyType(new PropertyType(shortStrings, text) { Alias = "body", Name = "Body", Variations = type.Variations });
            Assert.True((await types.CreateAsync(type, Constants.Security.SuperUserKey)).Success);
            string? Live(IContent note) => contents.GetById(note.Key)!.GetValue<string>("body", culture, published: true);
            string? Draft(IContent note) => contents.GetById(note.Key)!.GetValue<string>("body", culture);
            string? LiveName(IContent note) { var read = contents.GetById(note.Key)!; return culture is null ? read.PublishName : read.GetPublishName(culture); }
            string? DraftName(IContent note) { var read = contents.GetById(note.Key)!; return culture is null ? read.Name : read.GetCultureName(culture); }

            // A published node with no pending edits is changed and published again, and has no draft afterwards.
            var plain = Note("Plain", alias, "as installed", culture);
            Assert.True(patcher.Patch(plain, "body", AddLine, culture));
            Assert.Equal("as installed\npatched", Live(plain));
            Assert.False(contents.GetById(plain.Key)!.Edited);
            // A second patch finds the change made and writes no new version.
            var version = contents.GetById(plain.Key)!.VersionId;
            Assert.False(patcher.Patch(contents.GetById(plain.Key)!, "body", AddLine, culture));
            Assert.Equal(version, contents.GetById(plain.Key)!.VersionId);

            // An editor's saved draft stays a draft: the published version takes only the change, the draft keeps the edit and takes the change too.
            var edited = Note("Edited", alias, "as installed", culture);
            edited.SetValue("body", "an editor's unpublished work", culture);
            if (culture is null) edited.Name = "Edited, draft name"; else edited.SetCultureName("Edited, draft name", culture);
            Assert.True(contents.Save(edited).Success);
            Assert.True(patcher.Patch(contents.GetById(edited.Key)!, "body", AddLine, culture));
            Assert.Equal("as installed\npatched", Live(edited));
            Assert.Equal("an editor's unpublished work\npatched", Draft(edited));
            Assert.Equal("Edited", LiveName(edited));
            Assert.Equal("Edited, draft name", DraftName(edited));
            Assert.True(contents.GetById(edited.Key)!.Edited);

            // A new name goes to both versions. A node that was never published has its draft changed and stays unpublished.
            Assert.True(patcher.Patch(contents.GetById(edited.Key)!, "body", _ => null, culture, name: "Renamed"));
            Assert.Equal("Renamed", LiveName(edited));
            Assert.Equal("Renamed", DraftName(edited));
            Assert.Equal("an editor's unpublished work\npatched", Draft(edited));
            Assert.Equal("as installed\npatched", Live(edited));
            var unpublished = contents.Create("Unpublished", -1, alias);
            if (culture is not null) unpublished.SetCultureName("Unpublished", culture);
            unpublished.SetValue("body", "never published", culture);
            Assert.True(contents.Save(unpublished).Success);
            Assert.True(patcher.Patch(contents.GetById(unpublished.Key)!, "body", AddLine, culture));
            Assert.Equal("never published\npatched", Draft(unpublished));
            Assert.False(contents.GetById(unpublished.Key)!.Published);
        }
#pragma warning restore CS0618
    }
}
