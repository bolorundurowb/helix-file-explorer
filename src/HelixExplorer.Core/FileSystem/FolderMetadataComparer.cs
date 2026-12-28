using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

public enum FolderComparisonStatus
{
    None = 0,
    EqualMetadata = 1,
    LeftOnly = 2,
    RightOnly = 3,
    Newer = 4,
    SizeMismatch = 5,
    Unknown = 6,
}

public sealed record FolderComparisonResult(
    IReadOnlyDictionary<string, FolderComparisonStatus> LeftStatuses,
    IReadOnlyDictionary<string, FolderComparisonStatus> RightStatuses,
    int LeftOnlyCount,
    int RightOnlyCount,
    int NewerCount,
    int SizeMismatchCount,
    int UnknownCount,
    int EqualMetadataCount)
{
    public int TotalDifferences => LeftOnlyCount + RightOnlyCount + NewerCount + SizeMismatchCount + UnknownCount;

    public string SummaryText
    {
        get
        {
            var parts = new List<string>(6);
            if (LeftOnlyCount > 0)
                parts.Add(DomainStrings.Format("LeftOnly2", LeftOnlyCount));
            if (RightOnlyCount > 0)
                parts.Add(DomainStrings.Format("RightOnly2", RightOnlyCount));
            if (NewerCount > 0)
                parts.Add(DomainStrings.Format("Newer2", NewerCount));
            if (SizeMismatchCount > 0)
                parts.Add(DomainStrings.Format("SizeMismatch2", SizeMismatchCount));
            if (UnknownCount > 0)
                parts.Add(DomainStrings.Format("Unknown2", UnknownCount));
            if (EqualMetadataCount > 0)
                parts.Add(DomainStrings.Format("EqualMetadataNotByteVerified2", EqualMetadataCount));

            return parts.Count == 0
                ? DomainStrings.Get("BothFoldersAreEmpty")
                : string.Join(" · ", parts);
        }
    }
}

public static class FolderMetadataComparer
{
    public static bool IsDifference(FolderComparisonStatus status)
        => status is FolderComparisonStatus.LeftOnly
            or FolderComparisonStatus.RightOnly
            or FolderComparisonStatus.Newer
            or FolderComparisonStatus.SizeMismatch
            or FolderComparisonStatus.Unknown;

    public static string FormatLabel(FolderComparisonStatus status)
        => status switch
        {
            FolderComparisonStatus.LeftOnly => DomainStrings.Get("Left"),
            FolderComparisonStatus.RightOnly => DomainStrings.Get("Right"),
            FolderComparisonStatus.Newer => DomainStrings.Get("Newer"),
            FolderComparisonStatus.SizeMismatch => DomainStrings.Get("Size"),
            FolderComparisonStatus.Unknown => DomainStrings.Get("Unknown"),
            FolderComparisonStatus.EqualMetadata => DomainStrings.Get("Equal"),
            _ => string.Empty,
        };

    public static string FormatTooltip(FolderComparisonStatus status)
        => status switch
        {
            FolderComparisonStatus.LeftOnly => DomainStrings.Get("LeftOnly"),
            FolderComparisonStatus.RightOnly => DomainStrings.Get("RightOnly"),
            FolderComparisonStatus.Newer => DomainStrings.Get("NewerTimestamp"),
            FolderComparisonStatus.SizeMismatch => DomainStrings.Get("SizeMismatch"),
            FolderComparisonStatus.Unknown => DomainStrings.Get("UnknownOrInaccessibleMetadata"),
            FolderComparisonStatus.EqualMetadata => DomainStrings.Get("EqualMetadataNotByteVerified"),
            _ => string.Empty,
        };

    public static FolderComparisonResult Compare(
        IReadOnlyList<FileSystemEntry> leftEntries,
        IReadOnlyList<FileSystemEntry> rightEntries,
        StringComparison nameComparison = StringComparison.OrdinalIgnoreCase,
        CancellationToken cancellationToken = default)
    {
        var comparer = nameComparison == StringComparison.Ordinal
            ? StringComparer.Ordinal
            : StringComparer.OrdinalIgnoreCase;

        var leftByName = new Dictionary<string, FileSystemEntry>(leftEntries.Count, comparer);
        foreach (var entry in leftEntries)
            leftByName[entry.Name] = entry;

        var rightByName = new Dictionary<string, FileSystemEntry>(rightEntries.Count, comparer);
        foreach (var entry in rightEntries)
            rightByName[entry.Name] = entry;

        var leftStatuses = new Dictionary<string, FolderComparisonStatus>(leftEntries.Count, comparer);
        var rightStatuses = new Dictionary<string, FolderComparisonStatus>(rightEntries.Count, comparer);

        var leftOnly = 0;
        var rightOnly = 0;
        var newer = 0;
        var sizeMismatch = 0;
        var unknown = 0;
        var equalMetadata = 0;

        foreach (var left in leftEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!rightByName.TryGetValue(left.Name, out var right))
            {
                if (IsInaccessible(left))
                {
                    leftStatuses[left.FullPath] = FolderComparisonStatus.Unknown;
                    unknown++;
                }
                else
                {
                    leftStatuses[left.FullPath] = FolderComparisonStatus.LeftOnly;
                    leftOnly++;
                }

                continue;
            }

            if (left.IsDirectory != right.IsDirectory || IsInaccessible(left) || IsInaccessible(right))
            {
                leftStatuses[left.FullPath] = FolderComparisonStatus.Unknown;
                rightStatuses[right.FullPath] = FolderComparisonStatus.Unknown;
                unknown++;
                continue;
            }

            if (left.IsDirectory)
            {
                leftStatuses[left.FullPath] = FolderComparisonStatus.EqualMetadata;
                rightStatuses[right.FullPath] = FolderComparisonStatus.EqualMetadata;
                equalMetadata++;
                continue;
            }

            var timestampsEqual = left.ModifiedUtc == right.ModifiedUtc;
            var sizesEqual = left.SizeBytes == right.SizeBytes;

            if (sizesEqual && timestampsEqual)
            {
                leftStatuses[left.FullPath] = FolderComparisonStatus.EqualMetadata;
                rightStatuses[right.FullPath] = FolderComparisonStatus.EqualMetadata;
                equalMetadata++;
            }
            else if (timestampsEqual && !sizesEqual)
            {
                leftStatuses[left.FullPath] = FolderComparisonStatus.SizeMismatch;
                rightStatuses[right.FullPath] = FolderComparisonStatus.SizeMismatch;
                sizeMismatch++;
            }
            else if (left.ModifiedUtc > right.ModifiedUtc)
            {
                leftStatuses[left.FullPath] = FolderComparisonStatus.Newer;
                rightStatuses[right.FullPath] = sizesEqual
                    ? FolderComparisonStatus.None
                    : FolderComparisonStatus.SizeMismatch;
                newer++;
            }
            else
            {
                rightStatuses[right.FullPath] = FolderComparisonStatus.Newer;
                leftStatuses[left.FullPath] = sizesEqual
                    ? FolderComparisonStatus.None
                    : FolderComparisonStatus.SizeMismatch;
                newer++;
            }
        }

        foreach (var right in rightEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (leftByName.ContainsKey(right.Name))
                continue;

            if (IsInaccessible(right))
            {
                rightStatuses[right.FullPath] = FolderComparisonStatus.Unknown;
                unknown++;
            }
            else
            {
                rightStatuses[right.FullPath] = FolderComparisonStatus.RightOnly;
                rightOnly++;
            }
        }

        return new FolderComparisonResult(
            leftStatuses,
            rightStatuses,
            leftOnly,
            rightOnly,
            newer,
            sizeMismatch,
            unknown,
            equalMetadata);
    }

    private static bool IsInaccessible(in FileSystemEntry entry)
        => !entry.IsDirectory && (entry.SizeBytes < 0 || entry.ModifiedUtc == default);
}
