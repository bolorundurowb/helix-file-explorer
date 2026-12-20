using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class LinkedNavigationCoordinatorTests
{
    private static string TestPath(params string[] segments)
        => Path.Combine([Path.GetTempPath(), .. segments]);

    [Fact]
    public void ResolvePeerNavigation_shouldMirrorMatchingChildAndRoot_whenPeerExists()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(TestPath("Alpha"), TestPath("Beta")).Must().BeTrue();
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            TestPath("Alpha"), TestPath("Alpha", "Docs"), TestPath("Beta"), TestPath("Beta", "Docs"),
        };

        var childDecision = coordinator.ResolvePeerNavigation(true, TestPath("Alpha", "Docs"), existing.Contains);
        var rootDecision = coordinator.ResolvePeerNavigation(false, TestPath("Beta"), existing.Contains);

        childDecision.Action.Must().Be(LinkedNavigationAction.NavigatePeer);
        childDecision.PeerPath.Must().Be(TestPath("Beta", "Docs"));
        rootDecision.Action.Must().Be(LinkedNavigationAction.NavigatePeer);
        rootDecision.PeerPath.Must().Be(TestPath("Alpha"));
        coordinator.State.Must().Be(LinkedNavigationState.Linked);
    }

    [Fact]
    public void ResolvePeerNavigation_shouldPauseWithoutCreatingFolders_whenPeerIsMissing()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(TestPath("Alpha"), TestPath("Beta")).Must().BeTrue();

        var decision = coordinator.ResolvePeerNavigation(true, TestPath("Alpha", "OnlyLeft"), _ => false);

        decision.Action.Must().Be(LinkedNavigationAction.Pause);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);
        coordinator.MissingPeerPath.Must().Be(TestPath("Beta", "OnlyLeft"));
        coordinator.PausedReason.Contains("OnlyLeft").Must().BeTrue();
    }

    [Fact]
    public void ResolvePeerNavigation_shouldPause_whenNavigatingOutsideRootBoundary()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(TestPath("Alpha", "Sub"), TestPath("Beta", "Sub")).Must().BeTrue();

        var decision = coordinator.ResolvePeerNavigation(true, TestPath("Alpha"), _ => true);

        decision.Action.Must().Be(LinkedNavigationAction.Pause);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);
    }

    [Fact]
    public void TryResumeToRoots_shouldRestoreLinkedState_whenPaused()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(TestPath("Alpha"), TestPath("Beta")).Must().BeTrue();
        coordinator.ResolvePeerNavigation(true, TestPath("Alpha", "Missing"), _ => false);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);

        var resumed = coordinator.TryResumeToRoots(out var left, out var right);

        resumed.Must().BeTrue();
        left.Must().Be(TestPath("Alpha"));
        right.Must().Be(TestPath("Beta"));
        coordinator.State.Must().Be(LinkedNavigationState.Linked);
    }
}
