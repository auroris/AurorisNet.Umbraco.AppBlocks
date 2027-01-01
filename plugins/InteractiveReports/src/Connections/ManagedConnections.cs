using System.Data.Common;
using System.Text.Json;
using InteractiveReport.AspNetCore;
using InteractiveReport.Core.Execution;
using InteractiveReport.Core.Model;
using AurorisNet.AppBlocks.Connections;

namespace AurorisNet.AppBlocks.InteractiveReports.Connections;

internal sealed class ManagedConnectionFactory(IReportConnectionFactory inner, ConnectionCatalog catalog) : IReportConnectionFactory
{
    public DbConnection CreateConnection(string name) => catalog.Contains(name) ? catalog.Openable(name) : AurorisNet.AppBlocks.Databases.ApplicationDatabase.RegisterTimeZoneFunction(inner.CreateConnection(name));
    public void SetDetectedDialect(string name, ReportDialect dialect) => inner.SetDetectedDialect(name, dialect);
}

/// <summary>Compiles a report definition against the AppBlocks connections, keeping their connection material out of what clients receive.</summary>
public static class ManagedReportCompiler
{
    /// <summary>AppBlocks' function and collation for SQLite text, which <see cref="ManagedConnectionFactory"/> has on every connection.</summary>
    internal static SqliteTextOptions SqliteText { get; } = new() { FoldFunction = Databases.SqliteText.FoldFunction, Collation = Databases.SqliteText.Collation };

    public static ReportDefinition CompileManaged(this ReportDefinitionCompiler compiler, string name, ReportDefinition definition, ConnectionCatalog? catalog)
    {
        if (catalog?.ForCompilation(definition.Connection ?? "") is not { } connection) return compiler.Compile(name, definition);
        var detached = JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(definition, IrJson.Options), IrJson.Options)!;
        detached.Connection = "";
        detached.DataSource = connection.ConnectionString;
        // Interactive Reports uses one Oracle driver token and a separate legacy SQL dialect.
        var legacyOracle = connection.Provider == DatabaseDialect.Oracle11g.ProviderName();
        detached.Provider = legacyOracle ? DatabaseDialect.Oracle.ProviderName() : connection.Provider;
        var compiled = compiler.Compile(name, detached);
        if (legacyOracle) compiled.Dialect = ReportDialect.Oracle11g;
        // Compiled from its connection string, the definition has no name for the report builder's rule to match.
        if (compiled.Dialect == ReportDialect.Sqlite) compiled.SqliteText ??= SqliteText;
        // The engine stores connection material privately under a content-addressed identifier.
        // Definitions returned to clients never include the material used to resolve that identifier.
        compiled.DataSource = null;
        compiled.Provider = null;
        // The engine opens what this name resolves to, and only the managed factory knows an application database's schema.
        if (catalog.IsApplicationDatabase(definition.Connection!)) compiled.Connection = definition.Connection!;
        return compiled;
    }
}
