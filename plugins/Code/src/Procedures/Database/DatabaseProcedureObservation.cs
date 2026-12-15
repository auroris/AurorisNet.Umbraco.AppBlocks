namespace AurorisNet.AppBlocks.Procedures;

internal sealed record DatabaseProcedureObservation(string Connection, string Dialect, string Database, string Schema,
    string ObjectName, string? ObjectKind, string? IdentityArguments, string? CatalogSha256, bool IsInvalid,
    ProcedureDefinition? Routine, string Revision);

internal sealed record PostgresReplacementPreview(string Token, string CurrentIdentity, string ProposedIdentity);

internal sealed class PostgresReplacementRequiredException(PostgresReplacementPreview preview)
    : InvalidOperationException("PostgreSQL needs to drop and recreate this routine. Review the replacement before confirming.")
{
    internal PostgresReplacementPreview Preview { get; } = preview;
}
