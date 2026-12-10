using System.Text.Json;
using AurorisNet.AppBlocks.Forms;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>An optional block supplied by a companion package.</summary>
public interface IAppBlockPlugin
{
    string Alias { get; }
    string ViewPath { get; }

    /// <summary>
    /// Whether the block acts for the signed-in person, as a report does. By default such a block can only sit outside a form. A
    /// page that has one is rendered for each request and kept out of caches.
    /// </summary>
    bool RequiresUser { get; }

    /// <summary>
    /// Whether the block's output can change without a publish, such as a public list read from a database. A page that has one
    /// is rendered for each request and kept out of caches, so visitors see current data. Return true from a public block for
    /// that, and leave <see cref="RequiresUser"/> false. A block that requires the user is kept out of caches whatever this
    /// answers. The default answers <see cref="RequiresUser"/>, so a plugin written before this member keeps its behaviour.
    /// </summary>
    bool VariesByData => RequiresUser;

    /// <summary>Whether this block can render inside an application form. Blocks with their own forms must render outside it.</summary>
    bool CanNestInForm => !RequiresUser;

    void Validate(JsonElement block, List<string> errors) { }

    /// <summary>Whether a form that holds the block is rendered again for another page query. Attachments and Schedule answer true.</summary>
    bool RendersQueryValues => false;

    /// <summary>
    /// Whether a published form refuses a saved block of this type that its grid no longer allows. A plugin may enforce submission rules
    /// through its rendered blocks, so its allowance matters. The content, layout and field blocks AppBlocks ships answer false: a form
    /// renders them where they were saved, and accepts them by their shipped keys as well as by their aliases.
    /// </summary>
    bool RequiresGridAllowance => true;

    /// <summary>Whether the grid wraps this block in a layout item. Answer false for a block that shows nothing, such as a honeypot.</summary>
    bool OccupiesCell(IPublishedElement block) => true;

    /// <summary>The form fields the block writes and the read-only fields it mirrors. Security and Read Only conditions on those fields then omit or lock the block with them.</summary>
    AppBlockFields FieldsOf(IPublishedElement block) => AppBlockFields.None;

    /// <summary>Loads what validation reads. AppBlocksValidator.LoadAsync awaits it before the synchronous checks.</summary>
    Task LoadAsync() => Task.CompletedTask;

    /// <summary>Validates one block where it sits, inside a form or outside one.</summary>
    void Validate(AppBlockValidation block) => Validate(block.Element, block.Errors);

    /// <summary>Validates the plugin's blocks of one form together, after every block of the form has been visited.</summary>
    void ValidateForm(AppFormValidation form) { }
}

public sealed record AppBlockFields(IReadOnlyCollection<string> Written, IReadOnlyCollection<string> Mirrored)
{
    public static AppBlockFields None { get; } = new([], []);
}

/// <summary>One block of a plugin while a block value is validated.</summary>
public abstract class AppBlockValidation
{
    /// <summary>The JSON element passed to block validation.</summary>
    public abstract JsonElement Element { get; }
    public abstract List<string> Errors { get; }
    /// <summary>The resource of the enclosing form. Null outside a form.</summary>
    public abstract IFormResource? Form { get; }
    /// <summary>The saved text of one property of the block. Empty when unset.</summary>
    public abstract string Text(string alias);
    /// <summary>Adds a warning. Publishing shows it and still publishes.</summary>
    public abstract void Warn(string message);
    /// <summary>A registered form class or published data source, as FormResourceRegistry.Find answers.</summary>
    public abstract IFormResource? Resource(string alias);
    /// <summary>The rule for a block that follows a record. It takes over the validator's private Owner method and OwnerWords record.</summary>
    public abstract void CheckOwner(string name, string article, string things, string owned, string resourceAlias, string keyAlias);
    /// <summary>The rule for a link template beside a linkPage property. It takes over the validator's private ValidateLinkPage method.</summary>
    public abstract void CheckLinkPage(string? template);
    /// <summary>Another block of the same block value, by its content key, for a check that names it; null when the value has no block with that key.</summary>
    public abstract AppOtherBlock? Other(Guid key);
}

/// <summary>Another block of the block value being validated: its element type alias and the saved text of its properties.</summary>
public sealed class AppOtherBlock(string alias, Func<string, string> text)
{
    /// <summary>The block's element type alias; empty for a block AppBlocks does not know.</summary>
    public string Alias { get; } = alias;
    /// <summary>The saved text of one property of the block. Empty when unset.</summary>
    public string Text(string property) => text(property);
}

/// <summary>The blocks of one plugin inside one form, after the form has been walked.</summary>
public abstract class AppFormValidation
{
    public abstract IFormResource Resource { get; }
    /// <summary>The plugin's blocks in the form, in document order.</summary>
    public abstract IReadOnlyList<AppBlockValidation> Blocks { get; }
    /// <summary>The field block bound to a resource field. Null when the form has none.</summary>
    public abstract AppFormFieldBlock? Field(string field);
    /// <summary>Claims a field for one block. False when a block of any plugin in this form already claimed it.</summary>
    public abstract bool Claim(string field);
    /// <summary>Adds an error at the given blocks, or at every block of the plugin in this form when none is given.</summary>
    public abstract void Error(string message, params AppBlockValidation[] at);
}

public sealed record AppFormFieldBlock(string Alias, bool ReadOnly);
