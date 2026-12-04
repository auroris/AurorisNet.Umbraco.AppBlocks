using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace AurorisNet.AppBlocks.AntiSpam;

internal sealed class AntiSpamBlockPlugin(AntiSpamGate? antiSpam = null) : IAppBlockPlugin
{
    public string Alias => BlockDefinitionKeys.AntiSpamAlias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/AntiSpam.cshtml";
    public bool RequiresUser => false;
    public void Validate(JsonElement block, List<string> errors) { }
    public bool OccupiesCell(IPublishedElement block) => !AntiSpamBlock.ShowsNothing(block);

    public void Validate(AppBlockValidation block)
    {
        var errors = block.Errors;
        if (block.Form is null) { errors.Add("Place the Anti-spam block inside the form it protects."); return; }
        var alias = block.Text("service").Trim();
        var siteKey = block.Text("siteKey").Trim();
        if (alias.Length == 0) { errors.Add("Choose a service for the Anti-spam block."); return; }
        if (block.Text("scoreThreshold").Trim() is { Length: > 0 } threshold && AntiSpamBlock.Threshold(threshold) is null) errors.Add("The Anti-spam block's score threshold must be a number from 0 to 1, such as 0.5.");
        if (siteKey.Length > 0 && !AntiSpamBlock.IsSiteKey(siteKey)) errors.Add("A site key holds letters, digits, hyphens, underscores, dots and colons.");
        if (siteKey.Length > 0 && antiSpam?.IsSecretKey(siteKey) == true) errors.Add("The Anti-spam block's site key is one of this site's secret keys, which must never be in a block. Enter the public site key.");
        if (alias.Equals(AntiSpamBlock.Honeypot, StringComparison.OrdinalIgnoreCase) || antiSpam is null) return;
        if (antiSpam.Find(alias) is not { } service) { errors.Add($"'{alias}' is not an anti-spam service this site offers."); return; }
        if (siteKey.Length == 0 && antiSpam.SiteKey(new(Guid.Empty, service.Alias, null, AntiSpamBlock.DefaultScoreThreshold, null, null)) is null)
            errors.Add($"Enter the site key for {service.Name}, or set one in Settings, AppBlocks, Anti-spam.");
        if (antiSpam.SecretState(service.Alias) is not (AntiSpamSecretState.Configuration or AntiSpamSecretState.Saved))
            block.Warn($"{service.Name} has no secret key yet, so this form refuses every submission until an administrator adds it in Settings, AppBlocks, Anti-spam.");
    }

    public void ValidateForm(AppFormValidation form)
    {
        if (form.Blocks.Count > 1) form.Error("Use one Anti-spam block per form.");
    }
}
