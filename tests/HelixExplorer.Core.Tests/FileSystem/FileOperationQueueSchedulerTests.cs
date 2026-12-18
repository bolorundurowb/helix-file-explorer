using System.Collections.Concurrent;
using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class FileOperationQueueSchedulerTests
{
    private const long HeavyBytes = 100L * 1024 * 1024;
    private const long SmallBytes = 512L * 1024;

    private static QueuedFileOperationRequest MakeRequest(
        string title,
        string source,
        string destination,
        long bytes,
        Guid? ownerWindowId = null,
        Guid? dependsOn = null)
        => new(
            Guid.NewGuid(),
            ownerWindowId ?? Guid.NewGuid(),
            FileOperationKind.Copy,
            title,
            [source],
            destination,
            bytes,
            dependsOn);

    [Fact]
    public async Task EnqueueAsync_shouldSerialiseCompetingHeavyTransfersByVolume_whileAllowingUnrelatedVolumesAndSmallJobs()
    {
        var scheduler = new FileOperationQueueScheduler(options: new FileOperationQueueOptions(HeavyTransferThresholdBytes: 64L * 1024 * 1024));
        var startOrder = new ConcurrentQueue<string>();

        var d1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var d1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var d2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var e1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var smallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var d1 = scheduler.EnqueueAsync(
            MakeRequest("Heavy D1", @"C:\Src\A.iso", @"D:\Backup\A", HeavyBytes),
            async ct =>
            {
                startOrder.Enqueue("D1");
                d1Started.TrySetResult();
                await d1Release.Task.WaitAsync(ct);
                return "D1";
            });

        await d1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Second heavy job on shared volume D: must queue behind D1.
        var d2Req = MakeRequest("Heavy D2", @"C:\Src\B.iso", @"D:\Backup\B", HeavyBytes);
        var d2 = scheduler.EnqueueAsync(
            d2Req,
            _ =>
            {
                startOrder.Enqueue("D2");
                d2Started.TrySetResult();
                return Task.FromResult("D2");
            });

        // Heavy job on completely unrelated volumes E: -> F: starts immediately!
        var e1 = scheduler.EnqueueAsync(
            MakeRequest("Heavy E1", @"E:\Raw\C.iso", @"F:\Archive\C", HeavyBytes),
            _ =>
            {
                startOrder.Enqueue("E1");
                e1Started.TrySetResult();
                return Task.FromResult("E1");
            });

        // Small non-overlapping job on D: proceeds without waiting for D1!
        var small = scheduler.EnqueueAsync(
            MakeRequest("Small D", @"G:\Notes\Readme.txt", @"D:\Docs\Readme", SmallBytes),
            _ =>
            {
                startOrder.Enqueue("Small");
                smallStarted.TrySetResult();
                return Task.FromResult("Small");
            });

        await Task.WhenAll(e1Started.Task, smallStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        d2Started.Task.IsCompleted.Must().BeFalse();

        // Snapshot shows D2 queued while D1 is running.
        var snapshot = scheduler.GetSnapshot();
        snapshot.Any(s => s.Id == d2Req.Id && s.State == QueuedOperationState.Queued).Must().BeTrue();

        // Release D1 -> D2 starts immediately and completes.
        d1Release.TrySetResult();
        await Task.WhenAll(d1, d2, e1, small).WaitAsync(TimeSpan.FromSeconds(5));
        d2Started.Task.IsCompleted.Must().BeTrue();
    }

    [Fact]
    public async Task ReorderPauseCancelAndFairness_shouldPreserveDependenciesRecoverAfterCancelAndStartEachJobAtMostOnce()
    {
        var scheduler = new FileOperationQueueScheduler(options: new FileOperationQueueOptions(HeavyTransferThresholdBytes: 1024));
        var startCounts = new ConcurrentDictionary<string, int>();
        var executionOrder = new ConcurrentQueue<string>();

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var req1 = MakeRequest("Job 1", @"D:\In\1.bin", @"D:\Out\1", 4096);
        var req2 = MakeRequest("Job 2", @"D:\In\2.bin", @"D:\Out\2", 4096);
        var req3 = MakeRequest("Job 3", @"D:\In\3.bin", @"D:\Out\3", 4096);
        var req4Dep = MakeRequest("Job 4 (dep 3)", @"D:\In\4.bin", @"D:\Out\4", 4096, dependsOn: req3.Id);

        var t1 = scheduler.EnqueueAsync(req1, async ct =>
        {
            startCounts.AddOrUpdate("1", 1, (_, c) => c + 1);
            executionOrder.Enqueue("1");
            firstStarted.TrySetResult();
            await firstRelease.Task.WaitAsync(ct);
            return 1;
        });

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var t2 = scheduler.EnqueueAsync(req2, _ =>
        {
            startCounts.AddOrUpdate("2", 1, (_, c) => c + 1);
            executionOrder.Enqueue("2");
            return Task.FromResult(2);
        });

        var t3 = scheduler.EnqueueAsync(req3, _ =>
        {
            startCounts.AddOrUpdate("3", 1, (_, c) => c + 1);
            executionOrder.Enqueue("3");
            return Task.FromResult(3);
        });

        var t4 = scheduler.EnqueueAsync(req4Dep, _ =>
        {
            startCounts.AddOrUpdate("4", 1, (_, c) => c + 1);
            executionOrder.Enqueue("4");
            return Task.FromResult(4);
        });

        // Cannot move Job 4 ahead of its dependency Job 3.
        scheduler.MoveQueued(req4Dep.Id, -1).Must().BeFalse();

        // Can move Job 3 ahead of Job 2.
        scheduler.MoveQueued(req3.Id, -1).Must().BeTrue();

        // Cancel Job 2 while queued — it must never start.
        scheduler.Cancel(req2.Id).Must().BeTrue();
        await Ensure.ThrowsAsync<TaskCanceledException>(() => t2);

        // Pause all before cancelling active Job 1 — Job 3 must wait until ResumeAll!
        scheduler.PauseAll();
        scheduler.Cancel(req1.Id).Must().BeTrue();
        await Ensure.ThrowsAsync<TaskCanceledException>(() => t1);
        t3.IsCompleted.Must().BeFalse();

        // Resume all -> Job 3 then Job 4 run in order, each exactly once.
        scheduler.ResumeAll();
        await Task.WhenAll(t3, t4).WaitAsync(TimeSpan.FromSeconds(5));

        startCounts.GetValueOrDefault("1").Must().Be(1);
        startCounts.GetValueOrDefault("2").Must().Be(0);
        startCounts.GetValueOrDefault("3").Must().Be(1);
        startCounts.GetValueOrDefault("4").Must().Be(1);

        var order = executionOrder.ToArray();
        order.Length.Must().Be(3);
        order[0].Must().Be("1");
        order[1].Must().Be("3");
        order[2].Must().Be("4");
    }
}
