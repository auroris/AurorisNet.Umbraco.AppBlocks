using System.Text.Json;
using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.Tabular;

/// <summary>One change the runtime sends: <c>create</c>, <c>update</c> or <c>delete</c>, the row's key and checksum for the latter two, and the values.</summary>
public sealed record TabularChange(string Operation, string? Key, string? Checksum, JsonElement? Values)
    : FormRowChange(Operation, Key, Checksum, Values);
