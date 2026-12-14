using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Settings;

public static class PinnedPathHelper
{
    public static IReadOnlyList<(string Path, string DisplayName)> MergeUserPins(
        IEnumerable<string> userPinnedPaths,
        IEnumerable<string> defaultPaths,
        IEnumerable<string>? unpinnedPaths = null)
    {
        var unpinned = new HashSet<string>(
            (unpinnedPaths ?? []).Select(Normalize),
            StringComparer.OrdinalIgnoreCase);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string Path, string DisplayName)>();

        foreach (var path in userPinnedPaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var normalized = Normalize(path);
            if (!seen.Add(normalized))
                continue;

            result.Add((normalized, GetDisplayName(normalized)));
        }

        foreach (var path in defaultPaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var normalized = Normalize(path);
            if (unpinned.Contains(normalized) || !seen.Add(normalized))
                continue;

            result.Add((normalized, GetDisplayName(normalized)));
        }

        return result;
    }

    public static IReadOnlyList<ResolvedPin> ResolvePins(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        Func<string, bool>? directoryExists = null)
        => ResolvePins(
            settings.PinnedItems,
            settings.PinnedPaths,
            settings.UnpinnedPaths,
            defaults,
            directoryExists);

    public static IReadOnlyList<ResolvedPin> ResolvePins(
        IReadOnlyList<PinnedItem>? pinnedItems,
        IReadOnlyList<string>? legacyPinnedPaths,
        IReadOnlyList<string>? unpinnedPaths,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        Func<string, bool>? directoryExists = null)
    {
        var unpinned = new HashSet<string>(
            (unpinnedPaths ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize),
            StringComparer.OrdinalIgnoreCase);

        var defaultLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (defaultPath, defaultName) in defaults)
        {
            if (string.IsNullOrWhiteSpace(defaultPath))
                continue;

            var normalizedDefault = Normalize(defaultPath);
            if (!defaultLabels.ContainsKey(normalizedDefault))
                defaultLabels[normalizedDefault] = string.IsNullOrWhiteSpace(defaultName)
                    ? GetDisplayName(normalizedDefault)
                    : defaultName;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ResolvedPin>();

        if (pinnedItems is not null)
        {
            foreach (var item in pinnedItems)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Path))
                    continue;

                var normalized = Normalize(item.Path);
                if (!seen.Add(normalized))
                    continue;

                var defaultLabel = defaultLabels.TryGetValue(normalized, out var knownLabel)
                    ? knownLabel
                    : GetDisplayName(normalized);
                result.Add(new ResolvedPin(
                    normalized,
                    defaultLabel,
                    NormalizeAlias(item.Alias),
                    IsMissingTarget(normalized, directoryExists)));
            }
        }

        // Preserve any legacy PinnedPaths entries not yet migrated into PinnedItems.
        if (legacyPinnedPaths is not null)
        {
            foreach (var path in legacyPinnedPaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                var normalized = Normalize(path);
                if (!seen.Add(normalized))
                    continue;

                var defaultLabel = defaultLabels.TryGetValue(normalized, out var knownLabel)
                    ? knownLabel
                    : GetDisplayName(normalized);
                result.Add(new ResolvedPin(
                    normalized,
                    defaultLabel,
                    Alias: null,
                    IsMissingTarget(normalized, directoryExists)));
            }
        }

        foreach (var (defaultPath, defaultName) in defaults)
        {
            if (string.IsNullOrWhiteSpace(defaultPath))
                continue;

            var normalized = Normalize(defaultPath);
            if (unpinned.Contains(normalized) || !seen.Add(normalized))
                continue;

            var defaultLabel = string.IsNullOrWhiteSpace(defaultName)
                ? GetDisplayName(normalized)
                : defaultName;
            result.Add(new ResolvedPin(
                normalized,
                defaultLabel,
                Alias: null,
                IsMissingTarget(normalized, directoryExists)));
        }

        return result;
    }

    public static bool TryPin(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path,
        string? alias = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        settings.UnpinnedPaths.RemoveAll(p =>
            string.Equals(Normalize(p), normalized, StringComparison.OrdinalIgnoreCase));

        var current = MaterializeUserPins(settings, defaults);
        var existingIndex = FindIndex(current, normalized);
        if (existingIndex >= 0)
        {
            if (alias is not null)
                current[existingIndex] = current[existingIndex] with { Alias = NormalizeAlias(alias) };
        }
        else
        {
            current.Insert(0, new PinnedItem(normalized, NormalizeAlias(alias)));
        }

        SyncPinnedLists(settings, current);
        return true;
    }

    public static bool TryUnpin(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path,
        out RemovedPinRecord? removed)
    {
        removed = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        var resolved = ResolvePins(settings, defaults, static _ => true);
        var index = -1;
        for (var i = 0; i < resolved.Count; i++)
        {
            if (string.Equals(resolved[i].Path, normalized, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
            return false;

        var pin = resolved[index];
        var wasDefault = defaults.Any(d =>
            !string.IsNullOrWhiteSpace(d.Path) &&
            string.Equals(Normalize(d.Path), normalized, StringComparison.OrdinalIgnoreCase));

        removed = new RemovedPinRecord(
            pin.Path,
            pin.Alias,
            pin.DefaultLabel,
            index,
            wasDefault);

        // Keep remaining user pins (and any custom order/aliases) intact without forcing defaults into PinnedItems
        // unless the list was already materialized.
        var remaining = MaterializeUserPins(settings, defaults);
        remaining.RemoveAll(p => string.Equals(Normalize(p.Path), normalized, StringComparison.OrdinalIgnoreCase));
        SyncPinnedLists(settings, remaining);

        if (wasDefault && !settings.UnpinnedPaths.Any(p =>
                string.Equals(Normalize(p), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            settings.UnpinnedPaths.Add(normalized);
        }

        return true;
    }

    public static bool TryUndoRemove(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        RemovedPinRecord removed)
    {
        if (string.IsNullOrWhiteSpace(removed.Path))
            return false;

        var normalized = Normalize(removed.Path);
        settings.UnpinnedPaths.RemoveAll(p =>
            string.Equals(Normalize(p), normalized, StringComparison.OrdinalIgnoreCase));

        var current = MaterializeUserPins(settings, defaults);
        var existingIndex = FindIndex(current, normalized);
        if (existingIndex >= 0)
            current.RemoveAt(existingIndex);

        var targetIndex = Math.Clamp(removed.OriginalIndex, 0, current.Count);
        current.Insert(targetIndex, new PinnedItem(normalized, NormalizeAlias(removed.Alias)));
        SyncPinnedLists(settings, current);
        return true;
    }

    public static bool TrySetAlias(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path,
        string? alias)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        var current = MaterializeUserPins(settings, defaults);
        var index = FindIndex(current, normalized);
        if (index < 0)
            return false;

        var normalizedAlias = NormalizeAlias(alias);
        if (string.Equals(current[index].Alias, normalizedAlias, StringComparison.Ordinal))
            return false;

        current[index] = current[index] with { Alias = normalizedAlias };
        SyncPinnedLists(settings, current);
        return true;
    }

    public static bool TryRestoreAlias(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path)
        => TrySetAlias(settings, defaults, path, alias: null);

    public static bool CanMovePin(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path,
        int delta)
    {
        if (string.IsNullOrWhiteSpace(path) || delta == 0)
            return false;

        var normalized = Normalize(path);
        var resolved = ResolvePins(settings, defaults, static _ => true);
        for (var i = 0; i < resolved.Count; i++)
        {
            if (string.Equals(resolved[i].Path, normalized, StringComparison.OrdinalIgnoreCase))
            {
                var target = i + delta;
                return target >= 0 && target < resolved.Count;
            }
        }

        return false;
    }

    public static bool TryMovePin(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string path,
        int delta)
    {
        if (string.IsNullOrWhiteSpace(path) || delta == 0)
            return false;

        var normalized = Normalize(path);
        var current = MaterializeUserPins(settings, defaults);
        var index = FindIndex(current, normalized);
        var targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= current.Count)
            return false;

        var item = current[index];
        current.RemoveAt(index);
        current.Insert(targetIndex, item);
        SyncPinnedLists(settings, current);
        return true;
    }

    public static bool TryReorderPin(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults,
        string sourcePath,
        string targetPath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetPath))
            return false;

        var normalizedSource = Normalize(sourcePath);
        var normalizedTarget = Normalize(targetPath);
        if (string.Equals(normalizedSource, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            return false;

        var current = MaterializeUserPins(settings, defaults);
        var sourceIndex = FindIndex(current, normalizedSource);
        var targetIndex = FindIndex(current, normalizedTarget);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
            return false;

        var item = current[sourceIndex];
        current.RemoveAt(sourceIndex);
        current.Insert(targetIndex, item);
        SyncPinnedLists(settings, current);
        return true;
    }

    public static bool IsPinned(IReadOnlyList<string> pinnedPaths, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        foreach (var pinned in pinnedPaths)
        {
            if (string.Equals(Normalize(pinned), normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsPinned(AppSettings settings, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        foreach (var item in settings.PinnedItems)
        {
            if (!string.IsNullOrWhiteSpace(item.Path) &&
                string.Equals(Normalize(item.Path), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return IsPinned(settings.PinnedPaths, normalized);
    }

    public static bool IsVisibleInSidebar(
        IReadOnlyList<string> pinnedPaths,
        IReadOnlyList<string> unpinnedPaths,
        IEnumerable<string> defaultPaths,
        string path)
    {
        var normalized = Normalize(path);
        if (IsPinned(pinnedPaths, normalized))
            return true;

        foreach (var unpinned in unpinnedPaths)
        {
            if (string.Equals(Normalize(unpinned), normalized, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var defaultPath in defaultPaths)
        {
            if (string.Equals(Normalize(defaultPath), normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsVisibleInSidebar(
        AppSettings settings,
        IEnumerable<string> defaultPaths,
        string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        if (IsPinned(settings, normalized))
            return true;

        foreach (var unpinned in settings.UnpinnedPaths)
        {
            if (string.Equals(Normalize(unpinned), normalized, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var defaultPath in defaultPaths)
        {
            if (string.Equals(Normalize(defaultPath), normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsPinnedOrDefault(
        IReadOnlyList<string> pinnedPaths,
        IReadOnlyList<string> unpinnedPaths,
        IEnumerable<string> defaultPaths,
        string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = Normalize(path);
        if (IsPinned(pinnedPaths, normalized))
            return true;

        foreach (var unpinned in unpinnedPaths)
        {
            if (string.Equals(Normalize(unpinned), normalized, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var defaultPath in defaultPaths)
        {
            if (string.Equals(Normalize(defaultPath), normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsPinnedOrDefault(
        AppSettings settings,
        IEnumerable<string> defaultPaths,
        string path)
        => IsVisibleInSidebar(settings, defaultPaths, path);

    private static List<PinnedItem> MaterializeUserPins(
        AppSettings settings,
        IReadOnlyList<(string Path, string DisplayName)> defaults)
        => ResolvePins(settings, defaults, static _ => true)
            .Select(pin => new PinnedItem(pin.Path, pin.Alias))
            .ToList();

    private static void SyncPinnedLists(AppSettings settings, List<PinnedItem> items)
    {
        settings.PinnedItems = items;
        settings.PinnedPaths = items.Select(item => item.Path).ToList();
    }

    private static int FindIndex(List<PinnedItem> items, string normalizedPath)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(Normalize(items[i].Path), normalizedPath, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private static bool IsMissingTarget(string normalizedPath, Func<string, bool>? directoryExists)
    {
        if (ShellPath.IsShellPath(normalizedPath))
            return false;

        return !(directoryExists?.Invoke(normalizedPath) ?? Directory.Exists(normalizedPath));
    }

    private static string? NormalizeAlias(string? alias)
        => string.IsNullOrWhiteSpace(alias) ? null : alias.Trim();

    private static string GetDisplayName(string normalized)
    {
        var name = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? normalized : name;
    }

    private static string Normalize(string path)
        => PathUtilities.NormalizePath(path);
}
