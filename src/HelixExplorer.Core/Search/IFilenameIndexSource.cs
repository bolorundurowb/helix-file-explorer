using HelixExplorer.Core.Localization;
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
    public string StateLabel => State switch
    {
        FilenameIndexState.Disabled => DomainStrings.Get("IndexStateDisabled"),
        FilenameIndexState.Paused => DomainStrings.Get("IndexStatePaused"),
        FilenameIndexState.Building => DomainStrings.Get("IndexStateBuilding"),
        FilenameIndexState.Updating => DomainStrings.Get("IndexStateUpdating"),
        FilenameIndexState.Ready => DomainStrings.Get("IndexStateReady"),
        _ => DomainStrings.Get("IndexStateDirectSearch"),
    };

    public string CountLabel => DomainStrings.Format(Count == 1 ? "IndexEntriesOne" : "IndexEntriesOther", Count);

    public string Freshness => Updated is { } updated
        ? DomainStrings.Format("IndexLastUpdated", updated.ToLocalTime().ToString("g"))
        : State switch
        {
            FilenameIndexState.Building or FilenameIndexState.Updating => DomainStrings.Get("IndexAwaitingFirstScan"),
            FilenameIndexState.DirectSearch => DomainStrings.Get("IndexUnavailable"),
            _ => DomainStrings.Get("IndexNoPreviousScan")
        };
}
