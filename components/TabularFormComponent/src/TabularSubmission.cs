namespace AurorisNet.AppBlocks.Tabular;

/// <summary>A batch of changes to one record's rows, under one submission key so a retry is harmless.</summary>
public sealed record TabularSubmission(string? SubmissionKey, IReadOnlyList<TabularChange>? Changes);
