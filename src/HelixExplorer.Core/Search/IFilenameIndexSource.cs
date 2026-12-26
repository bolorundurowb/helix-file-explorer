using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Search;

public interface IFilenameIndexSource
{
    bool Supports(string root);
    IDisposable Watch(string root, Action<string?> changed);
    IEnumerable<IndexedFile> Enumerate(string root, string path, bool includeSelf, Func<string, bool> excluded, CancellationToken token);
}

public readonly record struct IndexedFile(FileSystemEntry Entry, bool HiddenOrSystem);

public sealed record FilenameIndexConfiguration(bool Enabled, bool Paused, string[] Roots, string[] Exclusions)
{
    public static FilenameIndexConfiguration Empty { get; } = new(false, false, [], []);
}

public enum FilenameIndexState
{
    Disabled,
    Paused,
    Building,
    Updating,
    Ready,
    DirectSearch
}

public sealed record FilenameIndexStatus(string Root, FilenameIndexState State, int Count, DateTimeOffset? Updated)
{
    public string StateLabel => State == FilenameIndexState.DirectSearch ? "Direct search" : State.ToString();

    public string Freshness => Updated is { } updated
        ? $"Last updated {updated.ToLocalTime():g}"
        : State switch
        {
            FilenameIndexState.Building or FilenameIndexState.Updating => "Awaiting first scan",
            FilenameIndexState.DirectSearch => "Index unavailable",
            _ => "No previous scan"
        };
}
