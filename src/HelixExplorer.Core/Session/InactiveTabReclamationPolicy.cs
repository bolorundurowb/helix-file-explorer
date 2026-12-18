namespace HelixExplorer.Core.Session;

public enum InactiveTabReclamationMode
{
    Off,
    After5Minutes,
    After15Minutes,
    After30Minutes
}

public readonly record struct TabReclamationCandidate(
    Guid TabId,
    bool IsBrowserTab,
    bool IsSelected,
    bool IsSuspended,
    bool HasActiveOperations,
    bool HasActiveEdits,
    DateTimeOffset LastActiveUtc);

/// <summary>
/// Pure policy deciding which idle background tabs can safely release expensive visuals, listings
/// and watchers. Never suspends the focused tab, tabs with active operations, or tabs mid-edit.
/// </summary>
public static class InactiveTabReclamationEvaluator
{
    public static TimeSpan? GetIdleThreshold(InactiveTabReclamationMode mode) => mode switch
    {
        InactiveTabReclamationMode.After5Minutes => TimeSpan.FromMinutes(5),
        InactiveTabReclamationMode.After15Minutes => TimeSpan.FromMinutes(15),
        InactiveTabReclamationMode.After30Minutes => TimeSpan.FromMinutes(30),
        _ => null
    };

    public static IReadOnlyList<Guid> SelectTabsToSuspend(
        IReadOnlyList<TabReclamationCandidate> candidates,
        InactiveTabReclamationMode mode,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var threshold = GetIdleThreshold(mode);
        if (threshold is null || candidates.Count == 0)
            return [];

        List<Guid>? result = null;
        foreach (var candidate in candidates)
        {
            if (!candidate.IsBrowserTab
                || candidate.IsSelected
                || candidate.IsSuspended
                || candidate.HasActiveOperations
                || candidate.HasActiveEdits)
            {
                continue;
            }

            if (nowUtc - candidate.LastActiveUtc >= threshold.Value)
            {
                result ??= [];
                result.Add(candidate.TabId);
            }
        }

        return result is null ? [] : result;
    }
}
