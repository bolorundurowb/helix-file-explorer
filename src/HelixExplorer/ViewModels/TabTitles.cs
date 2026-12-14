namespace HelixExplorer.ViewModels;

internal static class TabTitles
{
    public static void Refresh(IEnumerable<TabViewModel> tabs)
    {
        var groups = tabs.GroupBy(t => t.IsBrowserTab && !t.IsDualPane && !t.ActivePane.IsHome && !t.HasLabel
            ? t.FolderTitle : null, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            if (group.Key is null || group.Count() == 1)
            {
                foreach (var tab in group)
                    tab.Ancestor = null;
                continue;
            }

            var parents = group.Select(t => (Tab: t, Path: Path.GetDirectoryName(
                Path.TrimEndingDirectorySeparator(t.ActivePane.CurrentPath)))).ToArray();

            // Only climb past a shared parent for tabs that still need distinguishing.
            while (parents.Length > 0)
            {
                List<(TabViewModel Tab, string? Path)>? unresolved = null;
                foreach (var peers in parents.GroupBy(p => ParentName(p.Path)))
                {
                    var first = peers.First().Path;
                    if (first is not null && peers.Any(p => p.Path != first))
                    {
                        unresolved ??= [];
                        foreach (var peer in peers)
                            unresolved.Add((peer.Tab, Path.GetDirectoryName(peer.Path)));
                    }
                    else
                    {
                        foreach (var peer in peers)
                            peer.Tab.Ancestor = peers.Key;
                    }
                }

                parents = unresolved?.ToArray() ?? [];
            }
        }
    }

    private static string? ParentName(string? path)
        => Path.GetFileName(path) is { Length: > 0 } name ? name : path;
}
