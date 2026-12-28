using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

public enum LinkedNavigationState
{
    Unlinked = 0,
    Linked = 1,
    Paused = 2,
}

public enum LinkedNavigationAction
{
    None = 0,
    NavigatePeer = 1,
    Pause = 2,
}

public readonly record struct LinkedNavigationDecision(
    LinkedNavigationAction Action,
    string? PeerPath = null,
    string? PausedReason = null);

/// <summary>
/// Tab-scoped coordinator that mirrors relative folder navigation between two split panes
/// while respecting root boundaries and pausing cleanly when a peer folder is missing.
/// </summary>
public sealed class LinkedNavigationCoordinator
{
    public LinkedNavigationState State { get; private set; } = LinkedNavigationState.Unlinked;

    public string LeftRoot { get; private set; } = string.Empty;

    public string RightRoot { get; private set; } = string.Empty;

    public string PausedReason { get; private set; } = string.Empty;

    public string? MissingPeerPath { get; private set; }

    public bool Link(string leftPath, string rightPath)
    {
        if (!IsLinkableFolder(leftPath) || !IsLinkableFolder(rightPath))
            return false;

        LeftRoot = PathUtilities.NormalizePath(leftPath);
        RightRoot = PathUtilities.NormalizePath(rightPath);
        PausedReason = string.Empty;
        MissingPeerPath = null;
        State = LinkedNavigationState.Linked;
        return true;
    }

    public void Unlink()
    {
        State = LinkedNavigationState.Unlinked;
        LeftRoot = string.Empty;
        RightRoot = string.Empty;
        PausedReason = string.Empty;
        MissingPeerPath = null;
    }

    public bool TryResumeToRoots(out string leftRoot, out string rightRoot)
    {
        if (State == LinkedNavigationState.Unlinked || string.IsNullOrEmpty(LeftRoot) || string.IsNullOrEmpty(RightRoot))
        {
            leftRoot = string.Empty;
            rightRoot = string.Empty;
            return false;
        }

        State = LinkedNavigationState.Linked;
        PausedReason = string.Empty;
        MissingPeerPath = null;
        leftRoot = LeftRoot;
        rightRoot = RightRoot;
        return true;
    }

    public LinkedNavigationDecision ResolvePeerNavigation(
        bool fromLeft,
        string newSourcePath,
        Func<string, bool> directoryExists)
    {
        ArgumentNullException.ThrowIfNull(directoryExists);

        if (State != LinkedNavigationState.Linked)
            return new LinkedNavigationDecision(LinkedNavigationAction.None);

        var sourceRoot = fromLeft ? LeftRoot : RightRoot;
        var peerRoot = fromLeft ? RightRoot : LeftRoot;
        var peerSideLabel = fromLeft ? DomainStrings.Get("RightPaneSide") : DomainStrings.Get("LeftPaneSide");

        if (!IsLinkableFolder(newSourcePath))
        {
            return Pause(DomainStrings.Format("LinkedNavigationPausedBecauseThePaneLeftIts", (fromLeft ? DomainStrings.Get("LeftPaneSide") : DomainStrings.Get("RightPaneSide"))), null);
        }

        var normalizedSource = PathUtilities.NormalizePath(newSourcePath);
        if (!TryGetRelativeSubpath(sourceRoot, normalizedSource, out var relative))
        {
            return Pause(DomainStrings.Format("LinkedNavigationPausedMovedOutsideLinkedRoot", DescribeFolder(sourceRoot)), null);
        }

        var peerTarget = string.IsNullOrEmpty(relative)
            ? peerRoot
            : PathUtilities.NormalizePath(Path.Combine(peerRoot, relative));

        if (!directoryExists(peerTarget))
        {
            var missingName = DescribeFolder(peerTarget);
            return Pause(DomainStrings.Format("DoesNotExistInThePane", missingName, peerSideLabel), peerTarget);
        }

        return new LinkedNavigationDecision(LinkedNavigationAction.NavigatePeer, PeerPath: peerTarget);
    }

    private LinkedNavigationDecision Pause(string reason, string? missingPeerPath)
    {
        State = LinkedNavigationState.Paused;
        PausedReason = reason;
        MissingPeerPath = missingPeerPath;
        return new LinkedNavigationDecision(LinkedNavigationAction.Pause, missingPeerPath, reason);
    }

    private static bool IsLinkableFolder(string? path)
        => !string.IsNullOrWhiteSpace(path)
           && !string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal)
           && !ShellPath.IsRecycleBin(path)
           && !ArchivePath.IsVirtual(path);

    private static bool TryGetRelativeSubpath(string root, string candidate, out string relative)
    {
        if (PathUtilities.PathsEqual(root, candidate))
        {
            relative = string.Empty;
            return true;
        }

        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (candidate.StartsWith(rootWithSep, PathUtilities.GetComparison(root)))
        {
            relative = candidate[rootWithSep.Length..];
            return true;
        }

        relative = string.Empty;
        return false;
    }

    private static string DescribeFolder(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
