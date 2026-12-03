using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Attachments;

internal sealed class AttachmentsBlockPlugin(IOptions<AttachmentSettings>? attachments = null) : IAppBlockPlugin
{
    public string Alias => BlockDefinitionKeys.AttachmentsAlias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/Attachments.cshtml";
    public bool RequiresUser => false;
    public void Validate(JsonElement block, List<string> errors) { }
    public bool VariesByData => true;
    public bool RendersQueryValues => true;

    public void Validate(AppBlockValidation block)
    {
        var errors = block.Errors;
        block.CheckOwner("Attachments", "An", "files", "attachments", AttachmentBlock.OwnerResourceAlias, AttachmentBlock.OwnerKeyAlias);
        var settings = attachments?.Value ?? new AttachmentSettings();
        if (block.Text(AttachmentBlock.MaxSizeAlias) is { Length: > 0 } size)
        {
            if (!long.TryParse(size, out var megabytes) || megabytes < 1) errors.Add("The largest file must be a whole number of megabytes, at least 1.");
            else if (megabytes * 1024 * 1024 > settings.MaxFileSize) errors.Add($"The largest file cannot exceed the site's limit of {settings.MaxFileSize / (1024 * 1024)} MB.");
        }
        var extensions = AttachmentLimits.Parse(block.Text(AttachmentBlock.AllowedTypesAlias));
        foreach (var extension in extensions)
        {
            var normalized = (extension.StartsWith('.') ? extension : "." + extension).ToLowerInvariant();
            if (normalized.Length < 2 || normalized.Skip(1).Any(c => !char.IsAsciiLetterOrDigit(c))) errors.Add($"'{extension}' is not a file extension; write them as .pdf .png.");
            else if (settings.AllowedExtensions.Count > 0 && !settings.AllowedExtensions.Any(allowed => (allowed.StartsWith('.') ? allowed : "." + allowed).Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                errors.Add($"The site does not accept {normalized} files (Attachments:AllowedExtensions).");
        }
    }
}
