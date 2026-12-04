using System.Security.Cryptography;
using System.Text;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Stable identities shared by the embedded schema catalogue and block rendering.</summary>
public static class BlockDefinitionKeys
{
    public const string FormsContainerAlias = AppBlocksAliases.AppFormsContainer;
    public static bool IsBlockEditor(string? alias) => alias is "Umbraco.BlockGrid" or "Umbraco.BlockList" or "Umbraco.SingleBlock";

    /// <summary>The shared block property is a capability of a page, including composed/custom document types.</summary>
    public static bool HasBlocks(IPublishedContentType type) => type.PropertyTypes.Any(p => IsBlockEditor(p.EditorAlias));
    public static bool HasBlocks(IContentBase page) => page.Properties.Any(p => IsBlockEditor(p.PropertyType.PropertyEditorAlias));
    public const string ShuttleAlias = AppBlocksAliases.AppShuttle;
    public const string SearchSelectAlias = AppBlocksAliases.AppSearchSelect;
    public const string ColorAlias = AppBlocksAliases.AppColor;
    /// <summary>
    /// The field blocks the basic and list field packs ship, by alias. The form engine asks the registered <see cref="IAppFieldBlock"/>
    /// instances what a field block does; this list names them for code that builds pages, such as <see cref="AppBlockValues.Field"/>.
    /// </summary>
    public static readonly string[] FieldAliases = [AppBlocksAliases.AppText, AppBlocksAliases.AppTextArea, ColorAlias, AppBlocksAliases.AppNumber, AppBlocksAliases.AppDate, AppBlocksAliases.AppTime, AppBlocksAliases.AppDateTime, AppBlocksAliases.AppCheckbox, AppBlocksAliases.AppSelect, SearchSelectAlias, ShuttleAlias, AppBlocksAliases.AppDisplay];

    /// <summary>Page and form column layouts share the same renderer and settings.</summary>
    public static readonly string[] ColumnLayoutAliases = [AppBlocksAliases.AppFullWidth, AppBlocksAliases.AppColumns, AppBlocksAliases.AppThreeColumns, AppBlocksAliases.AppFormFullWidth, AppBlocksAliases.AppFormColumns, AppBlocksAliases.AppFormThreeColumns];

    public const string RegionAlias = AppBlocksAliases.AppRegion;
    public const string FormRegionAlias = AppBlocksAliases.AppFormRegion;

    /// <summary>Blocks that only arrange other blocks, so a form or a validator can pass over them to their contents.</summary>
    public static readonly string[] LayoutAliases = [.. ColumnLayoutAliases, RegionAlias, FormRegionAlias];

    public const string RichTextAlias = AppBlocksAliases.AppRichText;
    public const string HtmlAlias = AppBlocksAliases.AppHtml;
    public const string CssAlias = AppBlocksAliases.AppCss;
    public const string ScriptAlias = AppBlocksAliases.AppScript;

    /// <summary>
    /// Blocks that carry content rather than data: rich text and raw HTML render where they sit, CSS and
    /// JavaScript once for the whole page, in its head and at the end of its body. None of them binds to the
    /// form's resource, so a form or a validator passes over them.
    /// </summary>
    public static readonly string[] ContentAliases = [RichTextAlias, HtmlAlias, CssAlias, ScriptAlias];

    /// <summary>
    /// The files of a record: inside a form, the form's record; on its own, the record of the resource and key the
    /// block names. It binds to no field, so a form passes over it, and it is interactive, so a page that carries one
    /// resolves the signed-in person as it does for a form.
    /// </summary>
    public const string AttachmentsAlias = AppBlocksAliases.AppAttachments;

    /// <summary>
    /// Resources against time: rows from one source, bars from another, in a window the page's address sets. It binds
    /// to no field and reads its sources for the signed-in person, so a page that carries one resolves them as for a form.
    /// </summary>
    public const string ScheduleAlias = AppBlocksAliases.AppSchedule;

    /// <summary>
    /// The rows of a record, edited several at a time: a child data source whose link field holds the record's key.
    /// Inside a form the record is the form's; on its own the block names the owner, as Attachments does. It binds to
    /// no field and reads and writes for the signed-in person, so a page that carries one resolves them as for a form.
    /// </summary>
    public const string TabularAlias = AppBlocksAliases.AppTabular;

    /// <summary>
    /// A form's spam check, which the form endpoints enforce on the server before its class runs. It binds to no field and
    /// runs no editor-written code, which is why the Forms container's grid can offer it on a plain site.
    /// </summary>
    public const string AntiSpamAlias = AppBlocksAliases.AppAntiSpam;

    /// <summary>
    /// A templated <c>mailto:</c> link inside a form: builds recipients, subject and body from the form's loaded record and live edits.
    /// </summary>
    public const string EmailLinkAlias = AppBlocksAliases.AppEmailLink;

    /// <summary>The shipped Forms container Block Grid data type.</summary>
    public static readonly Guid FormsContainerGridKey = new("97b36051-4abe-e750-6667-9cb7ee6a9a99");

    // The seed and Guid byte order are permanent. Existing exceptions are pinned by DefinitionKeyTests.
    public static Guid Key(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes("AppBlocks.Blocks.v1:" + value))[..16]);
}
