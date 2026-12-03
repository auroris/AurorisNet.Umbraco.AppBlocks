namespace AurorisNet.AppBlocks;

/// <summary>A synchronous catalogue lookup needs its asynchronous load to complete first.</summary>
public sealed class NotLoadedException(Type catalogue) : InvalidOperationException($"Await {catalogue.Name}.LoadAsync() before reading the catalogue.");
