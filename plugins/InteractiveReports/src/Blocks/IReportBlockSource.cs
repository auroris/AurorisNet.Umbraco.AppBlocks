using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.Core.Definitions;

namespace AurorisNet.AppBlocks.InteractiveReports.Blocks;

/// <summary>
/// Supplies page-owned reports to the report engine, its row access checks and its administration listing. Each
/// <c>Find</c> answers a definition of its own, built for the request, which the caller may change.
/// </summary>
public interface IReportBlockSource : IReportDefinitionStore, IReportDefinitionAuthorizationStore
{
    Task<DataSourceDefinition?> ResolveSourceAsync(string name);
    Task<IReadOnlyList<AdministrationSource>> ListAsync(CancellationToken ct);
}
