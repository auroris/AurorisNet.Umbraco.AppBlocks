using System.Runtime.CompilerServices;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>Runs only where SQL Server Express LocalDB is installed; elsewhere the test is skipped with the reason.</summary>
public sealed class LocalDbFactAttribute : FactAttribute
{
    public LocalDbFactAttribute(
        [CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!AurorisNet.AppBlocks.Testing.SiteDiagnostics.LocalDbInstalled()) Skip = "SQL Server Express LocalDB is not installed, so the SQL Server data source test cannot run here.";
    }
}
