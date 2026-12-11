using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.AntiSpam;

/// <summary>
/// The site's anti-spam services and the verification of a token against one of them, with the site's keys. It fails closed:
/// an unknown service, a missing key or a service that cannot answer is <see cref="AntiSpamOutcome.Unavailable"/>, which is
/// reported to <see cref="AntiSpamHealth"/>.
/// </summary>
public sealed class AntiSpamServices(IEnumerable<IAntiSpamService> services, AntiSpamSettings settings, AntiSpamHealth health, IHttpContextAccessor? requests = null)
{
    /// <summary>The built-in check, which has no service behind it, no keys and no third-party script.</summary>
    public const string Honeypot = "honeypot";

    /// <summary>How long a visitor waits for a service.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>The registered services. A later registration with the same alias replaces an earlier one.</summary>
    public IReadOnlyList<IAntiSpamService> All => [.. services.Reverse().DistinctBy(service => service.Alias, StringComparer.OrdinalIgnoreCase).Reverse()];

    public IAntiSpamService? Find(string alias) => All.FirstOrDefault(service => service.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));

    public static bool IsSiteKey(string value) => value.Length <= 256 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    /// <summary>Whether this is one of the site's own secret keys, so it can be kept out of content where someone pasted it by mistake.</summary>
    public bool IsSecretKey(string value) => All.Any(service => settings.SecretKey(service.Alias) == value);

    /// <summary>
    /// Asks <paramref name="service"/> about the token in <paramref name="formData"/>. <paramref name="siteKey"/> is the caller's own
    /// site key, or null for the site's for that service.
    /// </summary>
    public async Task<AntiSpamOutcome> VerifyAsync(string service, string? siteKey, decimal scoreThreshold, IReadOnlyDictionary<string, string> formData, CancellationToken ct)
    {
        if (Find(service) is not { } found) return Unavailable(service, $"A form's Anti-spam block names '{service}', which this site does not offer.");
        if ((siteKey ?? settings.SiteKey(service)) is not { } key) return Unavailable(found.Alias, "No site key is set, on the form's block or for the site.");
        if (settings.SecretKey(found.Alias) is not { } secret)
            return Unavailable(found.Alias, settings.SecretState(found.Alias) == AntiSpamSecretState.Unreadable
                ? "The saved secret key cannot be read with this installation's Data Protection keys. Save it again." : "No secret key is set.");
        // No token, nothing to ask about: a bot that leaves it out costs the service no call.
        if (!formData.TryGetValue(found.TokenField, out var token) || string.IsNullOrWhiteSpace(token)) return AntiSpamOutcome.Failed;
        string? hostname = null;
        if (settings.VerifyHostname)
        {
            var request = requests?.HttpContext;
            var host = request?.Request.Host.Host.TrimEnd('.');
            if (string.IsNullOrEmpty(host)) return Unavailable(found.Alias, "No public site hostname is available for token verification.");
            if (!settings.AllowsHost(host))
            {
                var domains = request!.RequestServices.GetService<Umbraco.Cms.Core.Services.IDomainService>();
                if (domains is null || !(await domains.GetAllAsync(false)).Any(domain => AntiSpamSettings.HostOf(domain.DomainName) == host.ToLowerInvariant()))
                    return Unavailable(found.Alias, "Configure the site's domain in Umbraco or name its public host in AllowedHosts for token verification.");
            }
            hostname = host;
        }
        var answer = await AskAsync(found, new(token, secret, key, scoreThreshold, hostname), ct);
        if (answer.Outcome == AntiSpamOutcome.Unavailable)
            return Unavailable(found.Alias, (answer.Problem ?? $"{found.Name} gave no answer.").Replace(secret, "[secret key]").Replace(token, "[token]"));
        health.Clear(found.Alias);
        return answer.Outcome == AntiSpamOutcome.Passed ? AntiSpamOutcome.Passed : AntiSpamOutcome.Failed;
    }

    private AntiSpamOutcome Unavailable(string service, string problem)
    {
        health.Report(service, problem);
        return AntiSpamOutcome.Unavailable;
    }

    private static async Task<AntiSpamAnswer> AskAsync(IAntiSpamService service, AntiSpamVerification request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try { return await service.VerifyAsync(request, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return AntiSpamAnswer.Unavailable($"{service.Name} did not answer within {Timeout.TotalSeconds:0} seconds."); }
        // Only the kind of exception: its message could quote whatever a site's own adapter was doing.
        catch (Exception error) when (error is not OperationCanceledException) { return AntiSpamAnswer.Unavailable($"{service.Name} could not be asked ({error.GetType().Name})."); }
    }
}

/// <summary>The services the block's picker offers. Whether a secret key is set is all it says about one.</summary>
public sealed class AntiSpamCatalogue(AntiSpamServices services, AntiSpamSettings settings) : IAppBlocksCatalogueContributor
{
    public Task PopulateAsync(IDictionary<string, object> catalogue, System.Security.Claims.ClaimsPrincipal user)
    {
        catalogue["antiSpamServices"] = new object[] { new { alias = AntiSpamServices.Honeypot, name = "Honeypot (no account needed)", external = false, ready = true } }
            .Concat(services.All.Select(service => (object)new { alias = service.Alias, name = service.Name, external = true, ready = settings.SecretState(service.Alias) is AntiSpamSecretState.Configuration or AntiSpamSecretState.Saved }))
            .ToArray();
        return Task.CompletedTask;
    }
}
