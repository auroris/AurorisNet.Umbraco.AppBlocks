using System.Security.Claims;
using AurorisNet.AppBlocks.Authentication;
using InteractiveReport.Core.SavedReports;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.InteractiveReports.Reports;

/// <summary>Records who took rows out of a report and who gave a saved report to another account.</summary>
internal static class ReportActivity
{
    internal const string Category = "AurorisNet.AppBlocks.ReportActivity";
    private const string AuditEntity = "AppBlocks saved report";

    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(Category);

    /// <summary>The caller's user name, or the account key where the sign-in carries no name.</summary>
    internal static string Name(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return "an anonymous visitor";
        var name = (ApplicationAccessPolicy.MemberIdentity(user) ?? ApplicationAccessPolicy.BackOfficeIdentity(user) ?? user.Identities.First(identity => identity.IsAuthenticated)).Name;
        return string.IsNullOrWhiteSpace(name) ? ApplicationAccessPolicy.UserKey(user) : name;
    }

    /// <summary>Logs a download that the engine answered with a file. The engine's own request lines do not say who asked.</summary>
    internal static async ValueTask<object?> LogDownload(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) return result;
        var http = context.HttpContext;
        Log(http).LogInformation("The report {Report} was exported as {Format} by {User}.",
            http.GetRouteValue("name"), http.GetRouteValue("format"), Name(http.User));
        return result;
    }

    internal static void LogPrint(HttpContext http, string report, string destination)
        => Log(http).LogInformation("The report {Report} was sent to {Destination} by {User}.", report, destination, Name(http.User));

    /// <summary>Writes a change of a saved report's owner to Umbraco's audit log, whichever screen or endpoint made it.</summary>
    internal static async Task AuditOwnerAsync(HttpContext? http, SavedReport before, SavedReport after)
    {
        if (http is null || before.Owner == after.Owner) return;
        var comment = $"Changed the owner of the saved report \"{after.Title}\" ({after.ReportName}) from {before.Owner ?? "nobody"} to {after.Owner ?? "nobody"}";
        var user = http.RequestServices.GetService<IBackOfficeSecurityAccessor>()?.BackOfficeSecurity?.CurrentUser;
        // A site's own IReportAccessPolicy may let someone administer reports who is no backoffice User. Umbraco's audit log takes
        // no entry from them, so the log names the caller too.
        Log(http).LogInformation("{User} changed the owner of the saved report {Id} ({Report}) from {Before} to {After}.",
            user?.Username ?? Name(http.User), after.Id, after.ReportName, before.Owner, after.Owner);
        if (user is null || http.RequestServices.GetService<IAuditService>() is not { } audit) return;
        // The owner has changed by now, so a failure to record it goes to the log and fails nothing.
        try { await audit.AddAsync(AuditType.Save, user.Key, -1, AuditEntity, comment[..Math.Min(comment.Length, 255)]); }
        catch (Exception error) when (error is not OperationCanceledException) { Log(http).LogError(error, "The audit log could not record: {Comment}", comment); }
    }
}
