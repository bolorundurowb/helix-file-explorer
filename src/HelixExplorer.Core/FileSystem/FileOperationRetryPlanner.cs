using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.FileSystem;

public enum FileOperationItemStatus
{
    Succeeded,
    Failed,
    Skipped,
    Cancelled,
}

public sealed record FileOperationItemOutcome(
    string SourcePath,
    string? DestinationPath,
    FileOperationItemStatus Status,
    string? Reason = null)
{
    public string DisplayName => Path.GetFileName(SourcePath);
}

/// <summary>
/// Immutable per-item outcomes and retry inputs captured at the end of a file operation so a
/// partial failure can retry only its failed items without repeating successful or skipped work.
/// </summary>
public sealed record FileOperationRetryRequest(
    FileOperationKind Kind,
    string? DestinationDirectory,
    IReadOnlyList<FileOperationItemOutcome> Outcomes)
{
    public int SucceededCount => Outcomes.Count(o => o.Status == FileOperationItemStatus.Succeeded);
    public int FailedCount => Outcomes.Count(o => o.Status == FileOperationItemStatus.Failed);
    public int SkippedCount => Outcomes.Count(o => o.Status == FileOperationItemStatus.Skipped);
    public int CancelledCount => Outcomes.Count(o => o.Status == FileOperationItemStatus.Cancelled);
    public int TotalCount => Outcomes.Count;

    public bool HasRetryableFailures => FailedCount > 0;

    public string SummaryLine
    {
        get
        {
            var parts = new List<string>(4);
            if (SucceededCount > 0)
                parts.Add(DomainStrings.Format("Succeeded", SucceededCount));
            if (FailedCount > 0)
                parts.Add(DomainStrings.Format("Failed", FailedCount));
            if (SkippedCount > 0)
                parts.Add(DomainStrings.Format("Skipped2", SkippedCount));
            if (CancelledCount > 0)
                parts.Add(DomainStrings.Format("Cancelled", CancelledCount));
            return string.Join(" · ", parts);
        }
    }
}

public sealed record RetryValidationIssue(string SourcePath, string Reason);

public sealed record PreparedRetryPlan(
    FileOperationKind Kind,
    string? DestinationDirectory,
    IReadOnlyList<string> EligibleSources,
    IReadOnlyList<string> NewConflictDestinations,
    IReadOnlyList<RetryValidationIssue> PreflightIssues);

public interface IRetryPathChecker
{
    bool Exists(string path);
    bool DirectoryExists(string path);
}

public sealed class LocalRetryPathChecker : IRetryPathChecker
{
    public static LocalRetryPathChecker Instance { get; } = new();

    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);
}

public static class FileOperationRetryPlanner
{
    /// <summary>
    /// Builds per-item outcomes from the submitted source list and a completed <see cref="FileOperationResult"/>,
    /// categorising succeeded, failed and skipped items distinctly.
    /// </summary>
    public static FileOperationRetryRequest BuildRequest(
        FileOperationKind kind,
        IReadOnlyList<string> submittedSources,
        string? destinationDirectory,
        FileOperationResult result)
    {
        ArgumentNullException.ThrowIfNull(submittedSources);
        ArgumentNullException.ThrowIfNull(result);

        var succeededBySource = new Dictionary<string, string>(PathUtilities.PathComparer);
        foreach (var change in result.Changes)
            succeededBySource[change.SourcePath] = change.DestinationPath;

        var failedBySource = new Dictionary<string, string>(PathUtilities.PathComparer);
        foreach (var failure in result.Failures)
            failedBySource[failure.Path] = failure.Message;

        var outcomes = new List<FileOperationItemOutcome>(submittedSources.Count);
        var remainingSucceeded = result.Succeeded - succeededBySource.Count;

        foreach (var src in submittedSources)
        {
            if (failedBySource.TryGetValue(src, out var reason))
            {
                var expectedDest = !string.IsNullOrEmpty(destinationDirectory)
                    ? Path.Combine(destinationDirectory, Path.GetFileName(src))
                    : null;
                outcomes.Add(new FileOperationItemOutcome(src, expectedDest, FileOperationItemStatus.Failed, reason));
            }
            else if (succeededBySource.TryGetValue(src, out var dest))
            {
                outcomes.Add(new FileOperationItemOutcome(src, dest, FileOperationItemStatus.Succeeded));
            }
            else if (remainingSucceeded > 0)
            {
                remainingSucceeded--;
                var expectedDest = !string.IsNullOrEmpty(destinationDirectory)
                    ? Path.Combine(destinationDirectory, Path.GetFileName(src))
                    : null;
                outcomes.Add(new FileOperationItemOutcome(src, expectedDest, FileOperationItemStatus.Succeeded));
            }
            else
            {
                outcomes.Add(new FileOperationItemOutcome(src, null, FileOperationItemStatus.Skipped, DomainStrings.Get("Skipped")));
            }
        }

        return new FileOperationRetryRequest(kind, destinationDirectory, outcomes);
    }

    /// <summary>
    /// Revalidates only failed items against the current filesystem state. Previously succeeded,
    /// skipped and cancelled items are never resubmitted.
    /// </summary>
    public static PreparedRetryPlan PrepareRetry(
        FileOperationRetryRequest request,
        IRetryPathChecker? checker = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        checker ??= LocalRetryPathChecker.Instance;

        var eligible = new List<string>();
        var newConflicts = new List<string>();
        var issues = new List<RetryValidationIssue>();

        var needsDestination = request.Kind is FileOperationKind.Copy or FileOperationKind.Move;
        if (needsDestination && (string.IsNullOrWhiteSpace(request.DestinationDirectory)
                                 || !checker.DirectoryExists(request.DestinationDirectory)))
        {
            foreach (var item in request.Outcomes)
            {
                if (item.Status == FileOperationItemStatus.Failed)
                    issues.Add(new RetryValidationIssue(item.SourcePath, DomainStrings.Get("DestinationFolderNoLongerExists")));
            }

            return new PreparedRetryPlan(request.Kind, request.DestinationDirectory, eligible, newConflicts, issues);
        }

        foreach (var item in request.Outcomes)
        {
            if (item.Status != FileOperationItemStatus.Failed)
                continue;

            if (!checker.Exists(item.SourcePath))
            {
                issues.Add(new RetryValidationIssue(item.SourcePath, DomainStrings.Get("SourceItemNoLongerExists")));
                continue;
            }

            if (needsDestination && !string.IsNullOrWhiteSpace(request.DestinationDirectory))
            {
                var target = Path.Combine(request.DestinationDirectory, Path.GetFileName(item.SourcePath));
                if (checker.Exists(target))
                    newConflicts.Add(target);
            }

            eligible.Add(item.SourcePath);
        }

        return new PreparedRetryPlan(request.Kind, request.DestinationDirectory, eligible, newConflicts, issues);
    }

    /// <summary>
    /// Merges the retry run's result back into the original batch outcomes so counts always
    /// reconcile to the original total item count.
    /// </summary>
    public static FileOperationRetryRequest ReconcileOutcome(
        FileOperationRetryRequest original,
        PreparedRetryPlan plan,
        FileOperationResult retryResult)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(retryResult);

        var preflightBySource = plan.PreflightIssues.ToDictionary(i => i.SourcePath, i => i.Reason, PathUtilities.PathComparer);
        var retrySucceeded = retryResult.Changes.ToDictionary(c => c.SourcePath, c => c.DestinationPath, PathUtilities.PathComparer);
        var retryFailed = retryResult.Failures.ToDictionary(f => f.Path, f => f.Message, PathUtilities.PathComparer);
        var eligibleSet = new HashSet<string>(plan.EligibleSources, PathUtilities.PathComparer);
        var extraSuccesses = retryResult.Succeeded - retrySucceeded.Count;

        var reconciled = new List<FileOperationItemOutcome>(original.Outcomes.Count);
        foreach (var item in original.Outcomes)
        {
            if (item.Status != FileOperationItemStatus.Failed)
            {
                reconciled.Add(item);
                continue;
            }

            if (preflightBySource.TryGetValue(item.SourcePath, out var preflightReason))
            {
                reconciled.Add(item with { Status = FileOperationItemStatus.Failed, Reason = preflightReason });
            }
            else if (retryFailed.TryGetValue(item.SourcePath, out var failReason))
            {
                reconciled.Add(item with { Status = FileOperationItemStatus.Failed, Reason = failReason });
            }
            else if (retrySucceeded.TryGetValue(item.SourcePath, out var dest))
            {
                reconciled.Add(new FileOperationItemOutcome(item.SourcePath, dest, FileOperationItemStatus.Succeeded));
            }
            else if (eligibleSet.Contains(item.SourcePath) && extraSuccesses > 0)
            {
                extraSuccesses--;
                reconciled.Add(new FileOperationItemOutcome(item.SourcePath, item.DestinationPath, FileOperationItemStatus.Succeeded));
            }
            else if (eligibleSet.Contains(item.SourcePath))
            {
                reconciled.Add(item with { Status = FileOperationItemStatus.Skipped, Reason = DomainStrings.Get("SkippedDuringRetry") });
            }
            else
            {
                reconciled.Add(item);
            }
        }

        return new FileOperationRetryRequest(original.Kind, original.DestinationDirectory, reconciled);
    }
}
