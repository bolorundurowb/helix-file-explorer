using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class FileOperationRetryPlannerTests
{
    private static string TestPath(params string[] segments)
        => Path.Combine([Path.GetTempPath(), .. segments]);

    [Fact]
    public void BuildRequest_shouldSeparateSucceededFailedAndSkippedItems()
    {
        var sources = new[]
        {
            TestPath("Src", "a.txt"),
            TestPath("Src", "b.txt"),
            TestPath("Src", "c.txt"),
            TestPath("Src", "d.txt"),
            TestPath("Src", "e.txt"),
        };
        var result = new FileOperationResult(
            Succeeded: 2,
            Skipped: 1,
            Failed: 2,
            Failures:
            [
                new FileOperationFailure(TestPath("Src", "c.txt"), "File in use"),
                new FileOperationFailure(TestPath("Src", "d.txt"), "Access denied"),
            ])
        {
            Changes =
            [
                new FileOperationChange(TestPath("Src", "a.txt"), TestPath("Dst", "a.txt")),
                new FileOperationChange(TestPath("Src", "b.txt"), TestPath("Dst", "b.txt")),
            ],
        };

        var request = FileOperationRetryPlanner.BuildRequest(
            FileOperationKind.Move,
            sources,
            TestPath("Dst"),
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
            TestPath("Dst"),
            [
                new FileOperationItemOutcome(TestPath("Src", "a.txt"), TestPath("Dst", "a.txt"), FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(TestPath("Src", "b.txt"), TestPath("Dst", "b.txt"), FileOperationItemStatus.Skipped, "Skipped"),
                new FileOperationItemOutcome(TestPath("Src", "c.txt"), TestPath("Dst", "c.txt"), FileOperationItemStatus.Failed, "Locked"),
                new FileOperationItemOutcome(TestPath("Src", "d.txt"), TestPath("Dst", "d.txt"), FileOperationItemStatus.Failed, "Locked"),
                new FileOperationItemOutcome(TestPath("Src", "e.txt"), TestPath("Dst", "e.txt"), FileOperationItemStatus.Failed, "Missing"),
            ]);
        var checker = new FakePathChecker(
            directories: [TestPath("Dst")],
            paths: [TestPath("Src", "a.txt"), TestPath("Src", "b.txt"), TestPath("Src", "c.txt"), TestPath("Src", "d.txt"), TestPath("Dst", "d.txt")]);

        var plan = FileOperationRetryPlanner.PrepareRetry(request, checker);

        plan.EligibleSources.Count.Must().Be(2);
        plan.EligibleSources[0].Must().Be(TestPath("Src", "c.txt"));
        plan.EligibleSources[1].Must().Be(TestPath("Src", "d.txt"));
        plan.NewConflictDestinations.Count.Must().Be(1);
        plan.NewConflictDestinations[0].Must().Be(TestPath("Dst", "d.txt"));
        plan.PreflightIssues.Count.Must().Be(1);
        plan.PreflightIssues[0].SourcePath.Must().Be(TestPath("Src", "e.txt"));
    }

    [Fact]
    public void ReconcileOutcome_shouldPreservePriorSuccessesAndReconcileTotals()
    {
        var original = new FileOperationRetryRequest(
            FileOperationKind.Copy,
            TestPath("Dst"),
            [
                new FileOperationItemOutcome(TestPath("Src", "1.txt"), TestPath("Dst", "1.txt"), FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(TestPath("Src", "2.txt"), TestPath("Dst", "2.txt"), FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(TestPath("Src", "3.txt"), TestPath("Dst", "3.txt"), FileOperationItemStatus.Succeeded),
                new FileOperationItemOutcome(TestPath("Src", "4.txt"), TestPath("Dst", "4.txt"), FileOperationItemStatus.Failed, "Busy"),
                new FileOperationItemOutcome(TestPath("Src", "5.txt"), TestPath("Dst", "5.txt"), FileOperationItemStatus.Failed, "Busy"),
            ]);
        var plan = new PreparedRetryPlan(
            FileOperationKind.Copy,
            TestPath("Dst"),
            [TestPath("Src", "4.txt"), TestPath("Src", "5.txt")],
            [TestPath("Dst", "5.txt")],
            []);
        var retryResult = new FileOperationResult(
            Succeeded: 1,
            Skipped: 1,
            Failed: 0,
            Failures: [])
        {
            Changes = [new FileOperationChange(TestPath("Src", "4.txt"), TestPath("Dst", "4.txt"))],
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
