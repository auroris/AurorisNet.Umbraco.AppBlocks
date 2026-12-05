using System.Data.Common;
using System.Text.RegularExpressions;

namespace AurorisNet.AppBlocks.Databases;

/// <summary>Describes a provider error for the backoffice while removing connection credentials.</summary>
public static partial class DatabaseProviderError
{
    // Key assignments (Npgsql's Username, SSL Password and Passfile, Oracle's Proxy Password and Proxy User Id), and scheme://user:pass@host.
    [GeneratedRegex(@"(?i)\b(?:(?:ssl\s*|proxy\s*)?password|pwd|access\s*token|client\s*secret|user\s*id|user\s*name|uid|pass\s*file|proxy\s*user\s*id)\s*=|[a-z][a-z0-9+.\-]*://[^/\s:@]+:[^/\s@]*@")]
    private static partial Regex CredentialAssignment();

    public static string Describe(Exception error, string? connectionString = null)
    {
        var detail = error.Message;
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            detail = detail.Replace(connectionString, "[connection string]", StringComparison.OrdinalIgnoreCase);
            try
            {
                var settings = new DbConnectionStringBuilder { ConnectionString = connectionString };
                foreach (string key in settings.Keys)
                    if (CredentialAssignment().IsMatch(key + "=") && settings[key] is string { Length: > 0 } secret)
                        detail = detail.Replace(secret, "[redacted]", StringComparison.Ordinal);
            }
            catch (ArgumentException) { return "The provider rejected the connection settings."; }
        }
        return CredentialAssignment().IsMatch(detail) ? "The provider rejected the connection settings." : detail;
    }
}
