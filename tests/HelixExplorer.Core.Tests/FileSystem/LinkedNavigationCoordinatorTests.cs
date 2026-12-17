using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class LinkedNavigationCoordinatorTests
{
    [Fact]
    public void ResolvePeerNavigation_shouldMirrorMatchingChildAndRoot_whenPeerExists()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(@"C:\Alpha", @"C:\Beta").Must().BeTrue();
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Alpha", @"C:\Alpha\Docs", @"C:\Beta", @"C:\Beta\Docs",
        };

        var childDecision = coordinator.ResolvePeerNavigation(true, @"C:\Alpha\Docs", existing.Contains);
        var rootDecision = coordinator.ResolvePeerNavigation(false, @"C:\Beta", existing.Contains);

        childDecision.Action.Must().Be(LinkedNavigationAction.NavigatePeer);
        childDecision.PeerPath.Must().Be(@"C:\Beta\Docs");
        rootDecision.Action.Must().Be(LinkedNavigationAction.NavigatePeer);
        rootDecision.PeerPath.Must().Be(@"C:\Alpha");
        coordinator.State.Must().Be(LinkedNavigationState.Linked);
    }

    [Fact]
    public void ResolvePeerNavigation_shouldPauseWithoutCreatingFolders_whenPeerIsMissing()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(@"C:\Alpha", @"C:\Beta").Must().BeTrue();

        var decision = coordinator.ResolvePeerNavigation(true, @"C:\Alpha\OnlyLeft", _ => false);

        decision.Action.Must().Be(LinkedNavigationAction.Pause);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);
        coordinator.MissingPeerPath.Must().Be(@"C:\Beta\OnlyLeft");
        coordinator.PausedReason.Contains("OnlyLeft").Must().BeTrue();
    }

    [Fact]
    public void ResolvePeerNavigation_shouldPause_whenNavigatingOutsideRootBoundary()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(@"C:\Alpha\Sub", @"C:\Beta\Sub").Must().BeTrue();

        var decision = coordinator.ResolvePeerNavigation(true, @"C:\Alpha", _ => true);

        decision.Action.Must().Be(LinkedNavigationAction.Pause);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);
    }

    [Fact]
    public void TryResumeToRoots_shouldRestoreLinkedState_whenPaused()
    {
        var coordinator = new LinkedNavigationCoordinator();
        coordinator.Link(@"C:\Alpha", @"C:\Beta").Must().BeTrue();
        coordinator.ResolvePeerNavigation(true, @"C:\Alpha\Missing", _ => false);
        coordinator.State.Must().Be(LinkedNavigationState.Paused);

        var resumed = coordinator.TryResumeToRoots(out var left, out var right);

        resumed.Must().BeTrue();
        left.Must().Be(@"C:\Alpha");
        right.Must().Be(@"C:\Beta");
        coordinator.State.Must().Be(LinkedNavigationState.Linked);
    }
}
