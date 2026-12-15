using Microsoft.Extensions.Hosting;
using Umbraco.Cms.Core.Sync;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>
/// What AppBlocks says about Umbraco's server role. Load-balanced sites are not supported: each server keeps its own settings
/// files and in-memory state, so the health check and the startup log say so rather than AppBlocks trying to work across servers.
/// </summary>
internal static class AppBlocksServers
{
    /// <summary>The warning for a server that is one of several, or null for a single server or one whose role is not known yet.</summary>
    internal static string? Warning(ServerRole role) => role is ServerRole.Subscriber or ServerRole.SchedulingPublisher
        ? $"This site runs on more than one server (Umbraco's server role here is {role}), and AppBlocks does not support load-balanced sites. "
            + "Each server keeps its own AppBlocks settings files under App_Data/AppBlocks, such as saved connections, procedures.json and anti-spam and document settings, "
            + "and its own in-memory state, such as compiled C# code and cached definitions and data sources, so a change made on one server is not seen "
            + "by the others and can be overwritten. Run the site on a single server."
        : null;

    /// <summary>Umbraco's role for this server; Unknown when it cannot say, as while it is still installing or electing.</summary>
    internal static ServerRole Role(IServiceProvider services)
    {
        try { return services.GetService<IServerRoleAccessor>()?.CurrentServerRole ?? ServerRole.Unknown; }
        catch (Exception error) when (error is not OperationCanceledException) { return ServerRole.Unknown; }
    }
}

/// <summary>
/// Logs the load-balancing warning once per start. Umbraco settles an elected role a little after the site starts, so this looks
/// every half minute for up to five minutes, logs once if the server is one of several, and stops. It runs on no request.
/// </summary>
internal sealed class ServerRoleStartupWarning(IServiceProvider services, ILogger<ServerRoleStartupWarning> logger) : BackgroundService
{
    internal TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(30);

    internal int Attempts { get; init; } = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var role = AppBlocksServers.Role(services);
            if (role != ServerRole.Unknown)
            {
                if (AppBlocksServers.Warning(role) is { } warning) logger.LogWarning("{Warning}", warning);
                return;
            }
            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
