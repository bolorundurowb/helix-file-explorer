using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class SpringLoadedNavigationControllerTests
{
    [Fact]
    public void Hover_shouldActivateTarget_whenDelayElapses()
    {
        var scheduler = new ManualDelayScheduler();
        using var controller = new SpringLoadedNavigationController(scheduler, TimeSpan.FromMilliseconds(500));
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Folder, "folder:a", "Archive", @"C:\Work\Archive");
        SpringLoadedTarget? activated = null;

        controller.Hover(target, () => Snapshot(@"C:\Work"), t => activated = t);
        controller.ArmedTarget.Must().Be(target);
        activated.Must().BeNull();

        scheduler.Advance(TimeSpan.FromMilliseconds(499));
        activated.Must().BeNull();

        scheduler.Advance(TimeSpan.FromMilliseconds(1));

        activated.Must().Be(target);
        controller.ArmedTarget.Must().BeNull();
        controller.HasNavigated.Must().BeTrue();
        controller.ActivationCount.Must().Be(1);
    }

    [Fact]
    public void Leave_shouldCancelActivation_whenPointerLeavesBeforeDelay()
    {
        var scheduler = new ManualDelayScheduler();
        using var controller = new SpringLoadedNavigationController(scheduler, TimeSpan.FromMilliseconds(500));
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Breadcrumb, "crumb:root", "Work", @"C:\Work");
        var activations = 0;

        controller.Hover(target, () => Snapshot(@"C:\Work\Sub"), _ => activations++);
        scheduler.Advance(TimeSpan.FromMilliseconds(250));
        controller.Leave(target.Key);
        scheduler.Advance(TimeSpan.FromSeconds(2));

        activations.Must().Be(0);
        controller.ArmedTarget.Must().BeNull();
        controller.HasNavigated.Must().BeFalse();
    }

    [Fact]
    public void Hover_shouldKeepCountdownRunning_whenSameTargetIsHoveredRepeatedly()
    {
        var scheduler = new ManualDelayScheduler();
        using var controller = new SpringLoadedNavigationController(scheduler, TimeSpan.FromMilliseconds(500));
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Favourite, "fav:docs", "Documents", @"C:\Users\Me\Documents");
        var activations = 0;

        controller.Hover(target, () => Snapshot(@"C:\Work"), _ => activations++);
        scheduler.Advance(TimeSpan.FromMilliseconds(300));
        controller.Hover(target, () => Snapshot(@"C:\Work"), _ => activations++);
        scheduler.Advance(TimeSpan.FromMilliseconds(200));

        activations.Must().Be(1);
    }

    [Fact]
    public void Cancel_shouldRestoreInitialSnapshot_whenAdvancedAcrossTwoTargets()
    {
        var scheduler = new ManualDelayScheduler();
        using var controller = new SpringLoadedNavigationController(scheduler, TimeSpan.FromMilliseconds(400));
        var first = new SpringLoadedTarget(SpringLoadedTargetKind.Folder, "folder:1", "Level1", @"C:\Root\Level1");
        var second = new SpringLoadedTarget(SpringLoadedTargetKind.Tab, "tab:2", "Second", @"C:\Other");
        var currentPath = @"C:\Root";
        var snapshotCalls = 0;
        SpringLoadedSessionSnapshot? restored = null;

        controller.Hover(first, () => { snapshotCalls++; return Snapshot(currentPath); }, t => currentPath = t.DestinationPath!);
        scheduler.Advance(TimeSpan.FromMilliseconds(400));
        controller.Hover(second, () => { snapshotCalls++; return Snapshot(currentPath); }, t => currentPath = t.DestinationPath!);
        scheduler.Advance(TimeSpan.FromMilliseconds(400));

        var didRestore = controller.Cancel(s => restored = s);

        didRestore.Must().BeTrue();
        snapshotCalls.Must().Be(1);
        restored.Must().NotBeNull();
        restored!.Panes[0].Path.Must().Be(@"C:\Root");
        controller.HasNavigated.Must().BeFalse();
        controller.ActivationCount.Must().Be(0);
    }

    [Fact]
    public void CommitDrop_shouldDiscardSnapshotAndKeepDestination()
    {
        var scheduler = new ManualDelayScheduler();
        using var controller = new SpringLoadedNavigationController(scheduler, TimeSpan.FromMilliseconds(400));
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Folder, "folder:1", "Archive", @"C:\Root\Archive");
        var restored = false;

        controller.Hover(target, () => Snapshot(@"C:\Root"), _ => { });
        scheduler.Advance(TimeSpan.FromMilliseconds(400));
        controller.CommitDrop();

        controller.Cancel(_ => restored = true).Must().BeFalse();
        restored.Must().BeFalse();
        controller.HasNavigated.Must().BeFalse();
        controller.Snapshot.Must().BeNull();
    }

    private static SpringLoadedSessionSnapshot Snapshot(string path)
        => new("tab-1", "Root", "pane-1", [new SpringLoadedPaneSnapshot("pane-1", path, [$@"{path}\Brief.txt"])]);

    private sealed class ManualDelayScheduler : IDelayScheduler
    {
        private readonly List<ScheduledEntry> _entries = [];
        private TimeSpan _now;

        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            var entry = new ScheduledEntry(_now + delay, callback);
            _entries.Add(entry);
            return entry;
        }

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            while (true)
            {
                var next = _entries
                    .Where(e => !e.Cancelled && !e.Fired && e.Due <= _now)
                    .OrderBy(e => e.Due)
                    .FirstOrDefault();
                if (next is null)
                    break;

                next.Fired = true;
                next.Callback();
            }
        }

        private sealed class ScheduledEntry(TimeSpan due, Action callback) : IDisposable
        {
            public TimeSpan Due { get; } = due;
            public Action Callback { get; } = callback;
            public bool Cancelled { get; private set; }
            public bool Fired { get; set; }
            public void Dispose() => Cancelled = true;
        }
    }
}
