using System.Globalization;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.AntiSpam;

/// <summary>What an editor set on one Anti-spam block. It comes from the published page, so no request can change or remove it.</summary>
public sealed record AntiSpamBlock(Guid Key, string Service, string? SiteKey, decimal ScoreThreshold, string? Theme, string? Size)
{
    /// <summary>The built-in check, which has no service behind it, no keys and no third-party script.</summary>
    public const string Honeypot = AntiSpamServices.Honeypot;
    public const decimal DefaultScoreThreshold = 0.5m;

    public bool IsHoneypot => Service.Equals(Honeypot, StringComparison.OrdinalIgnoreCase);

    /// <summary>The honeypot control: a dull name no browser fills in by itself, different for each block.</summary>
    public string HoneypotField => "reference-" + Key.ToString("N")[..12];

    public static AntiSpamBlock Read(BlockGridItem item) => new(item.ContentKey, item.Content.Value<string>("service")?.Trim() ?? "",
        item.Content.Value<string>("siteKey")?.Trim() is { Length: > 0 } siteKey ? siteKey : null,
        Threshold(item.Content.Value<string>("scoreThreshold")) ?? DefaultScoreThreshold,
        item.Content.Value<string>("theme")?.Trim(), item.Content.Value<string>("size")?.Trim());

    /// <summary>A threshold from 0 to 1, or null for anything else. Publishing refuses anything else, and a value that got past it means the default.</summary>
    public static decimal? Threshold(string? value) => decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) && threshold is >= 0 and <= 1 ? threshold : null;

    public static bool IsSiteKey(string value) => AntiSpamServices.IsSiteKey(value);

    /// <summary>The honeypot and reCAPTCHA v3 show nothing, so a grid cell for them would only leave a gap.</summary>
    public static bool ShowsNothing(IPublishedElement block) => block.ContentType.Alias == BlockDefinitionKeys.AntiSpamAlias
        && (block.Value<string>("service")?.Trim() is { } service && (service.Equals(Honeypot, StringComparison.OrdinalIgnoreCase) || service.Equals("recaptchaV3", StringComparison.OrdinalIgnoreCase)));
}

/// <param name="Refusal">What to answer the visitor, or null to go on to the class.</param>
/// <param name="FormData">The form's other controls without the check's own, which is what the class receives.</param>
public sealed record AntiSpamResult(FormResult? Refusal, IReadOnlyDictionary<string, string> FormData);

/// <summary>
/// Checks a submission against a form's Anti-spam blocks on the server, whatever the browser did or left out. It fails closed:
/// a missing token, an unknown service, a missing key or a service that cannot answer all refuse, and the class never runs.
/// </summary>
public sealed class AntiSpamGate(IEnumerable<IAntiSpamService> services, AntiSpamSettings settings, AntiSpamHealth health, IPreviewService previews,
    IHttpContextAccessor? requests = null) : IFormSubmissionGate
{
    /// <summary>What a visitor sees when a check fails: the same for a token that fails, no token and a filled-in honeypot, so a bot learns nothing about which.</summary>
    public const string RefusedMessage = "We could not confirm this came from a person, so it was not sent. Please try again.";

    /// <summary>What a visitor sees when the check itself cannot be made, which is not their doing.</summary>
    public const string UnavailableMessage = "We cannot check submissions just now, so this was not sent. Please try again in a few minutes.";

    /// <summary>How long a visitor waits for a service.</summary>
    public static readonly TimeSpan Timeout = AntiSpamServices.Timeout;

    private AntiSpamServices? provider;
    private AntiSpamServices Checks => provider ??= new(services, settings, health, requests);

    /// <summary>The registered services. A later registration with the same alias replaces an earlier one.</summary>
    public IReadOnlyList<IAntiSpamService> Services => Checks.All;

    public IAntiSpamService? Find(string alias) => Checks.Find(alias);

    /// <summary>The block's own site key, or else the site's for that service.</summary>
    public string? SiteKey(AntiSpamBlock block) => block.SiteKey ?? settings.SiteKey(block.Service);

    public AntiSpamSecretState SecretState(string service) => settings.SecretState(service);

    /// <summary>Whether this is one of the site's own secret keys, so it can be kept out of a block where someone pasted it by mistake.</summary>
    public bool IsSecretKey(string value) => Checks.IsSecretKey(value);

    /// <summary>
    /// An editor looking at a preview. Anyone can send the preview cookie, so this asks Umbraco whether it holds a token Umbraco
    /// itself issued to a backoffice User, which still works when the backoffice is on another host and its sign-in cookie does
    /// not come along. Preview shows a note in place of a widget, so its submissions have no token to check.
    /// </summary>
    public bool IsPreview => previews.IsInPreview();

    /// <summary>What an editor reads in a preview, including anything that would turn visitors away.</summary>
    public string PreviewNote(AntiSpamBlock block)
    {
        if (block.IsHoneypot) return "Anti-spam: a honeypot protects this form. Visitors see nothing here.";
        if (Find(block.Service) is not { } service) return $"Anti-spam: '{block.Service}' is not a service this site offers, so visitors' submissions are refused.";
        if (SiteKey(block) is null) return $"Anti-spam: {service.Name} has no site key, so visitors' submissions are refused. Set one on this block or in Settings, AppBlocks, Anti-spam.";
        if (settings.SecretState(service.Alias) is not (AntiSpamSecretState.Configuration or AntiSpamSecretState.Saved)) return $"Anti-spam: {service.Name} has no secret key yet, so visitors' submissions are refused. An administrator adds it in Settings, AppBlocks, Anti-spam.";
        return $"Anti-spam: visitors complete {service.Name} here. It is not loaded in preview, and a submission from preview skips it.";
    }

    /// <summary>The form's other controls without the ones its Anti-spam blocks use, so a token or honeypot never reaches the class.</summary>
    public IReadOnlyDictionary<string, string> WithoutChecks(FormDefinition form, IReadOnlyDictionary<string, string> formData)
    {
        var data = new Dictionary<string, string>(formData, StringComparer.OrdinalIgnoreCase);
        foreach (var block in form.BlocksOf(BlockDefinitionKeys.AntiSpamAlias).Select(AntiSpamBlock.Read))
            data.Remove(block.IsHoneypot ? block.HoneypotField : Find(block.Service)?.TokenField ?? "");
        return data;
    }

    public async Task<AntiSpamResult> CheckAsync(FormDefinition form, IReadOnlyDictionary<string, string> formData, CancellationToken ct)
    {
        var remaining = WithoutChecks(form, formData);
        if (form.BlocksOf(BlockDefinitionKeys.AntiSpamAlias).Count == 0 || IsPreview) return new(null, remaining);
        foreach (var block in form.BlocksOf(BlockDefinitionKeys.AntiSpamAlias).Select(AntiSpamBlock.Read))
        {
            var refusal = block.IsHoneypot ? Honeypot(block, formData) : await ServiceAsync(block, formData, ct);
            if (refusal is not null) return new(refusal, remaining);
        }
        return new(null, remaining);
    }

    bool IFormSubmissionGate.Guards(FormDefinition form) => form.BlocksOf(BlockDefinitionKeys.AntiSpamAlias).Count > 0;

    async Task<FormGateResult> IFormSubmissionGate.CheckAsync(FormDefinition form, IReadOnlyDictionary<string, string> formData, CancellationToken ct)
    {
        var result = await CheckAsync(form, formData, ct);
        return new(result.Refusal, result.FormData);
    }

    private static FormResult Refused() => FormResult.Invalid("", VisitorText.Text["spamRefused", "We could not confirm this came from a person, so it was not sent. Please try again."]);

    /// <summary>A person's browser sends the control empty, so one that is filled in or missing is not a person's browser.</summary>
    private static FormResult? Honeypot(AntiSpamBlock block, IReadOnlyDictionary<string, string> formData)
        => formData.TryGetValue(block.HoneypotField, out var value) && value.Length == 0 ? null : Refused();

    private async Task<FormResult?> ServiceAsync(AntiSpamBlock block, IReadOnlyDictionary<string, string> formData, CancellationToken ct)
        => await Checks.VerifyAsync(block.Service, block.SiteKey, block.ScoreThreshold, formData, ct) switch
        {
            AntiSpamOutcome.Passed => null,
            AntiSpamOutcome.Unavailable => FormResult.Invalid("", VisitorText.Text["spamUnavailable", "We cannot check submissions just now, so this was not sent. Please try again in a few minutes."]),
            _ => Refused(),
        };
}
