namespace HelixExplorer.Core.Settings;

/// <summary>
/// Persisted user favourite entry keeping an optional display alias separate from path identity.
/// </summary>
public sealed record PinnedItem(string Path, string? Alias = null);

/// <summary>
/// Resolved favourite shared by the sidebar and Home so both surfaces display the same order,
/// alias, fallback label, and missing-target state.
/// </summary>
public sealed record ResolvedPin(
    string Path,
    string DefaultLabel,
    string? Alias,
    bool IsMissing)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Alias) ? DefaultLabel : Alias;

    public bool HasCustomAlias => !string.IsNullOrWhiteSpace(Alias);
}

/// <summary>
/// Snapshot of a removed favourite so undo can restore both its original position and custom alias.
/// </summary>
public sealed record RemovedPinRecord(
    string Path,
    string? Alias,
    string DefaultLabel,
    int OriginalIndex,
    bool WasDefault)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Alias) ? DefaultLabel : Alias;
}
