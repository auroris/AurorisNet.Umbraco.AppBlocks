using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>Umbraco could not read or publish the content version being patched.</summary>
public sealed class ContentStepException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// Changes a property value that a site's editors may have changed too, such as the blocks of a page an application installed. The
/// published version takes the change and is published again. A draft an editor saved since stays a draft, with the same change
/// made to it, so the editor's unpublished work is neither published nor lost.
/// </summary>
public sealed class ContentPatcher(IContentService contents)
{
    /// <summary>Changes several properties in one save and publish cycle, preserving a newer draft.</summary>
    public bool PatchValues(IContent content, IReadOnlyDictionary<string, Func<string?, string?>> changes, int userId)
    {
        var values = content.Properties.Where(p => changes.ContainsKey(p.Alias))
            .SelectMany(p => p.Values.Select(v => (p.Alias, v.Culture, v.Segment,
                Draft: changes[p.Alias](v.EditedValue as string), Live: changes[p.Alias](v.PublishedValue as string),
                Original: v.EditedValue))).ToArray();
        if (values.All(v => v.Draft is null && v.Live is null)) return false;
        var cultures = values.Where(v => v.Live is not null && (v.Culture is null ? content.Published : content.IsCulturePublished(v.Culture)))
            .Select(v => v.Culture ?? "*").Distinct().ToArray();
#pragma warning disable CS0618
        if (cultures.Length > 0)
        {
            var savedDraft = content.Edited ? contents.GetVersion(content.VersionId) : null;
            if (savedDraft is not null)
            {
                var live = contents.GetVersion(content.PublishedVersionId)
                    ?? throw new ContentStepException($"The published version of {content.Name} could not be read.");
                content.CopyFrom(live, "*");
                content.TemplateId = live.TemplateId;
            }
            foreach (var v in values.Where(v => v.Live is not null))
                content.SetValue(v.Alias, v.Live, v.Culture, v.Segment);
            var saved = contents.Save(content, userId);
            if (!saved.Success) throw new ContentStepException($"{content.Name} could not be saved: {saved.Result}.");
            var published = contents.Publish(content, cultures, userId);
            if (!published.Success) throw new ContentStepException($"{content.Name} could not be published: {published.Result}.");
            if (savedDraft is null) return true;
            content.CopyFrom(savedDraft, "*");
            content.TemplateId = savedDraft.TemplateId;
        }
        foreach (var v in values) content.SetValue(v.Alias, v.Draft ?? v.Original, v.Culture, v.Segment);
        var result = contents.Save(content, userId);
        if (!result.Success) throw new ContentStepException($"{content.Name} could not be saved: {result.Result}.");
#pragma warning restore CS0618
        return true;
    }
    /// <summary>Applies <paramref name="change"/> to the published and the draft value of one property, and gives the node a new name when asked.</summary>
    /// <param name="content">The node returned by the content service.</param>
    /// <param name="property">The property's alias.</param>
    /// <param name="change">
    /// Takes a version's stored value, null when it has none, and returns the value to store, or null to leave that version as it is.
    /// It is called once with the draft's value and once with the published one, and returns null for a value that already has the change.
    /// </param>
    /// <param name="culture">The culture, for a node whose type varies by culture; null for one that does not.</param>
    /// <param name="name">The node's new name, or null to keep the name it has.</param>
    /// <returns>True when a version changed; false when both already were as the change leaves them.</returns>
    /// <exception cref="ContentStepException">Umbraco refused to publish the changed version.</exception>
    public bool Patch(IContent content, string property, Func<string?, string?> change, string? culture = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(change);
        var draft = content.GetValue<string>(property, culture);
        var draftChange = change(draft);
        var liveChange = change(content.GetValue<string>(property, culture, published: true));
        var published = culture is null ? content.Published : content.IsCulturePublished(culture);
        var renameLive = name is not null && (culture is null ? content.PublishName : content.GetPublishName(culture)) != name;
        var renameDraft = name is not null && (culture is null ? content.Name : content.GetCultureName(culture)) != name;
        if (draftChange is null && liveChange is null && !renameLive && !renameDraft) return false;

        void Rename() { if (name is null) return; if (culture is null) content.Name = name; else content.SetCultureName(name, culture); }
#pragma warning disable CS0618 // The content service's synchronous Save and Publish, as the package's own installers use them.
        if (published && (liveChange is not null || renameLive))
        {
            // The change is made to the published version and published. The draft an editor saved since is put back below.
            var savedDraft = content.Edited ? contents.GetVersion(content.VersionId) : null;
            if (savedDraft is not null)
            {
                var live = contents.GetVersion(content.PublishedVersionId)
                    ?? throw new ContentStepException($"The published version of {content.Name} ({content.Key}) could not be read.");
                content.CopyFrom(live, "*");
                content.TemplateId = live.TemplateId;
            }
            if (liveChange is not null) content.SetValue(property, liveChange, culture);
            Rename();
            contents.Save(content);
            var result = contents.Publish(content, [culture ?? "*"]);
            if (!result.Success)
                throw new ContentStepException($"{content.Name} ({content.Key}) could not be published with its change: {result.Result}. "
                    + string.Join(" ", result.EventMessages?.GetAll().Select(message => message.Message) ?? []));
            if (savedDraft is null) return true;
            content.CopyFrom(savedDraft, "*");
            content.TemplateId = savedDraft.TemplateId;
        }
        content.SetValue(property, draftChange ?? draft, culture);
        Rename();
        contents.Save(content);
#pragma warning restore CS0618
        return true;
    }
}
