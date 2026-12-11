using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;

namespace AurorisNet.AppBlocks;

/// <summary>The backoffice saved or cleared the site's time zone.</summary>
public sealed class SiteTimeZoneSavedNotification : INotification;

/// <summary><c>AppBlocks:TimeZone</c>: the site's time zone as an IANA id, such as <c>America/Edmonton</c>. Unset, nothing changes.</summary>
public sealed class SiteTimeZoneOptions
{
    public const string Section = "AppBlocks";

    /// <summary>An IANA time zone id. Set here, it wins over the backoffice screen, which then shows it read-only.</summary>
    public string? TimeZone { get; set; }
}

/// <summary>
/// The site's time zone, when one is set: the clock date-and-time fields, date-time text, the Today button and documents read
/// instead of the browser's or the web server's. Configuration (<c>AppBlocks:TimeZone</c>) wins; otherwise the value saved on
/// Settings → AppBlocks → Time zone, kept in <c>App_Data/AppBlocks/site.json</c> beside the other settings files, which belong to
/// one server. Only an IANA id is accepted, because browsers read only those.
/// </summary>
public sealed class SiteTimeZoneStore(IConfiguration configuration, IHostEnvironment environment, IServiceScopeFactory? scopes)
{
    public SiteTimeZoneStore(IConfiguration configuration, IHostEnvironment environment) : this(configuration, environment, null) { }
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private const string Setting = SiteTimeZoneOptions.Section + ":TimeZone";
    private sealed record Stored(string? TimeZone);

    private readonly SettingsFile<TimeZoneInfo?> savedFile = new(
        () => Path.Combine(configuration["AppBlocks:DataRoot"] ?? environment.ContentRootPath, "App_Data", "AppBlocks", "site.json"),
        text => text is null ? null : Find(Parse(text)));

    // A file that is not the screen's JSON sets no zone, as the screen then shows, rather than failing every page that reads it.
    private static string? Parse(string text)
    {
        try { return JsonSerializer.Deserialize<Stored>(text, Json)?.TimeZone; }
        catch (JsonException) { return null; }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The site's time zone, or null when none is set and the browser's and the web server's own apply.</summary>
    public TimeZoneInfo? SiteTimeZone => Configured is { } id ? Find(id) : savedFile.Read();

    /// <summary>Whether configuration sets the zone, so the screen cannot change it.</summary>
    public bool IsConfigured => Configured is not null;

    private string? Configured => configuration[Setting] is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>Saves the zone for the screen, or clears it with null or empty text.</summary>
    /// <exception cref="ArgumentException">The zone is set in configuration, or the id is not an IANA id this server knows.</exception>
    public async Task SaveAsync(string? id, CancellationToken ct = default)
    {
        if (IsConfigured) throw new ArgumentException("The time zone is set in the site's configuration, so it cannot be changed here.");
        var text = id?.Trim();
        if (!string.IsNullOrEmpty(text) && Find(text) is null) throw new ArgumentException(Problem);
        await saveGate.WaitAsync(ct);
        try
        {
            await savedFile.WriteAsync(JsonSerializer.Serialize(new Stored(string.IsNullOrEmpty(text) ? null : text), Json), ct);
            using var scope = scopes?.CreateScope();
            if (scope?.ServiceProvider.GetService<IEventAggregator>() is { } events)
                await events.PublishAsync(new SiteTimeZoneSavedNotification(), CancellationToken.None);
        }
        finally { saveGate.Release(); }
    }

    /// <summary>What is wrong with an id that <see cref="Find"/> refuses.</summary>
    public const string Problem = "Enter an IANA time zone id, such as America/Edmonton.";

    /// <summary>The zone an IANA id names on this server, or null for anything else, a Windows id included.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        // Only ids in the IANA list, which browsers read too. On Linux .NET also finds tzdata files such as localtime, posixrules
        // and Factory, and a tzdata directory such as America throws a SecurityException; neither reaches the file system here.
        var text = id.Trim();
        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(text, out _)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(text) is { HasIanaId: true } zone ? zone : null; }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }
}
