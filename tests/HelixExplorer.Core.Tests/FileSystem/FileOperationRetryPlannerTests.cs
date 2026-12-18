using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class FileOperationRetryPlannerTests
{
    [Fact]
    public void BuildRequest_shouldSeparateSucceededFailedAndSkippedItems()
    {
        var sources = new[]
        {
            @"C:\Src\a.txt",
            @"C:\Src\b.txt",
            @"C:\Src\c.txt",
            @"C:\Src\d.txt",
            @"C:\Src\e.txt",
        };
        var result = new FileOperationResult(
            Succeeded: 2,
            Skipped: 1,
            Failed: 2,
            Failures:
            [
                new FileOperationFailure(@"C:\Src\c.txt", "File in use"),
                new FileOperationFailure(@"C:\Src\d.txt", "Access denied"),
            ])
        {
            Changes =
            [
                new FileOperationChange(@"C:\Src\a.txt", @"C:\Dst\a.txt"),
                new FileOperationChange(@"C:\Src\b.txt", @"C:\Dst\b.txt"),
            ],
        };

        var request = FileOperationRetryPlanner.BuildRequest(
            FileOperationKind.Move,
            sources,
            @"C:\Dst",
            result);

        request.SucceededCount.Must().Be(2);
        request.FailedCount.Must().Be(2);
        request.SkippedCount.Must().Be(1);
        request.TotalCount.Must().Be(5);
        request.SummaryLine.Must().Be("2 succeeded · 2 failed · 1 skipped");
    }

    [Fact]
    public void PrepareRetry_shouldSelectOnlyFailedItemsAndDetectNewDestinationConflicts()
    {
        var request = new FileOperationRetryRequest(
            FileOperationKind.Move,
            @"C:\Dst",
            [
                new FileOperationItemOutcome(@"C:\Src\a.txt", @"C:\Dst\a.txt", FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(@"C:\Src\b.txt", @"C:\Dst\b.txt", FileOperationItemStatus.Skipped, "Skipped"),
                new FileOperationItemOutcome(@"C:\Src\c.txt", @"C:\Dst\c.txt", FileOperationItemStatus.Failed, "Locked"),
                new FileOperationItemOutcome(@"C:\Src\d.txt", @"C:\Dst\d.txt", FileOperationItemStatus.Failed, "Locked"),
                new FileOperationItemOutcome(@"C:\Src\e.txt", @"C:\Dst\e.txt", FileOperationItemStatus.Failed, "Missing"),
            ]);
        var checker = new FakePathChecker(
            directories: [@"C:\Dst"],
            paths: [@"C:\Src\a.txt", @"C:\Src\b.txt", @"C:\Src\c.txt", @"C:\Src\d.txt", @"C:\Dst\d.txt"]);

        var plan = FileOperationRetryPlanner.PrepareRetry(request, checker);

        plan.EligibleSources.Count.Must().Be(2);
        plan.EligibleSources[0].Must().Be(@"C:\Src\c.txt");
        plan.EligibleSources[1].Must().Be(@"C:\Src\d.txt");
        plan.NewConflictDestinations.Count.Must().Be(1);
        plan.NewConflictDestinations[0].Must().Be(@"C:\Dst\d.txt");
        plan.PreflightIssues.Count.Must().Be(1);
        plan.PreflightIssues[0].SourcePath.Must().Be(@"C:\Src\e.txt");
    }

    [Fact]
    public void ReconcileOutcome_shouldPreservePriorSuccessesAndReconcileTotals()
    {
        var original = new FileOperationRetryRequest(
            FileOperationKind.Copy,
            @"C:\Dst",
            [
                new FileOperationItemOutcome(@"C:\Src\1.txt", @"C:\Dst\1.txt", FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(@"C:\Src\2.txt", @"C:\Dst\2.txt", FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(@"C:\Src\3.txt", @"C:\Dst\3.txt", FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(@"C:\Src\4.txt", @"C:\Dst\4.txt", FileOperationItemStatus.Failed, "Busy"),
                new FileOperationItemOutcome(@"C:\Src\5.txt", @"C:\Dst\5.txt", FileOperationItemStatus.Failed, "Busy"),
            ]);
        var plan = new PreparedRetryPlan(
            FileOperationKind.Copy,
            @"C:\Dst",
            [@"C:\Src\4.txt", @"C:\Src\5.txt"],
            [@"C:\Dst\5.txt"],
            []);
        var retryResult = new FileOperationResult(
            Succeeded: 1,
            Skipped: 1,
            Failed: 0,
            Failures: [])
        {
            Changes = [new FileOperationChange(@"C:\Src\4.txt", @"C:\Dst\4.txt")],
        };

        var reconciled = FileOperationRetryPlanner.ReconcileOutcome(original, plan, retryResult);

        reconciled.TotalCount.Must().Be(5);
        reconciled.SucceededCount.Must().Be(4);
        reconciled.SkippedCount.Must().Be(1);
        reconciled.FailedCount.Must().Be(0);
        reconciled.HasRetryableFailures.Must().BeFalse();
        reconciled.SummaryLine.Must().Be("4 succeeded · 1 skipped");
    }

    private sealed class FakePathChecker(IEnumerable<string> directories, IEnumerable<string> paths) : IRetryPathChecker
    {
        private readonly HashSet<string> _dirs = new(directories, StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _paths = new(paths, StringComparer.OrdinalIgnoreCase);

        public bool Exists(string path) => _paths.Contains(path);

        public bool DirectoryExists(string path) => _dirs.Contains(path);
    }
}
