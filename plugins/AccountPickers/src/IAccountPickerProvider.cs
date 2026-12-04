using AurorisNet.AppBlocks.Forms;

namespace AurorisNet.AppBlocks.AccountPickers;

public sealed record AccountPickerItem(string Key, string DisplayName, string? Detail = null, IReadOnlyDictionary<string, string?>? Attributes = null);
public sealed record AccountPickerSearch(IReadOnlyList<AccountPickerItem> Items, bool Cached = false);
public sealed record AccountPickerSelection(AccountPickerItem Person, bool Cached = false);
public sealed class AccountPickerException(string message, bool unavailable = false) : Exception(message)
{
    public bool Unavailable { get; } = unavailable;
}

/// <summary>The accounts one picker may offer. Each provider defines its own scope and casts to it.</summary>
public interface IAccountPickerScope;

public interface IAccountPickerProvider
{
    Task<AccountPickerSearch> SearchAsync(IAccountPickerScope scope, string? query, CancellationToken ct);
    /// <summary>Resolve a key within the published scope. Submission is supplied only for a changed selection during save.</summary>
    Task<AccountPickerSelection?> ResolveAsync(IAccountPickerScope scope, string key, FormExecutionContext? submission, CancellationToken ct);
}
