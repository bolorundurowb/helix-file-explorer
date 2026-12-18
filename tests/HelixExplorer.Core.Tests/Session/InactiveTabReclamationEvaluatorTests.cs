using HelixExplorer.Core.Session;

namespace HelixExplorer.Core.Tests.Session;

public sealed class InactiveTabReclamationEvaluatorTests
{
    [Theory]
    [InlineData(InactiveTabReclamationMode.Off, -1)]
    [InlineData(InactiveTabReclamationMode.After5Minutes, 5)]
    [InlineData(InactiveTabReclamationMode.After15Minutes, 15)]
    [InlineData(InactiveTabReclamationMode.After30Minutes, 30)]
    public void GetIdleThreshold_shouldReturnExpectedDuration_forMode(InactiveTabReclamationMode mode, int expectedMinutes)
    {
        var threshold = InactiveTabReclamationEvaluator.GetIdleThreshold(mode);

        if (expectedMinutes < 0)
            threshold.Must().BeNull();
        else
            threshold.Must().Be(TimeSpan.FromMinutes(expectedMinutes));
    }

    [Fact]
    public void SelectTabsToSuspend_shouldReturnEmpty_whenPolicyIsOff()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var candidates = new[]
        {
            new TabReclamationCandidate(
                TabId: Guid.NewGuid(),
                IsBrowserTab: true,
                IsSelected: false,
                IsSuspended: false,
                HasActiveOperations: false,
                HasActiveEdits: false,
                LastActiveUtc: now - TimeSpan.FromHours(2)),
        };

        var result = InactiveTabReclamationEvaluator.SelectTabsToSuspend(
            candidates,
            InactiveTabReclamationMode.Off,
            now);

        result.Count.Must().Be(0);
    }

    [Fact]
    public void SelectTabsToSuspend_shouldSelectOnlyEligibleIdleBrowserTabs_whenThresholdElapses()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var old = now - TimeSpan.FromMinutes(20);
        var recent = now - TimeSpan.FromMinutes(3);
        var eligibleId = Guid.NewGuid();

        var candidates = new[]
        {
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: true, IsSelected: true, IsSuspended: false, HasActiveOperations: false, HasActiveEdits: false, LastActiveUtc: old),
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: false, IsSelected: false, IsSuspended: false, HasActiveOperations: false, HasActiveEdits: false, LastActiveUtc: old),
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: true, IsSelected: false, IsSuspended: true, HasActiveOperations: false, HasActiveEdits: false, LastActiveUtc: old),
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: true, IsSelected: false, IsSuspended: false, HasActiveOperations: true, HasActiveEdits: false, LastActiveUtc: old),
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: true, IsSelected: false, IsSuspended: false, HasActiveOperations: false, HasActiveEdits: true, LastActiveUtc: old),
            new TabReclamationCandidate(Guid.NewGuid(), IsBrowserTab: true, IsSelected: false, IsSuspended: false, HasActiveOperations: false, HasActiveEdits: false, LastActiveUtc: recent),
            new TabReclamationCandidate(eligibleId, IsBrowserTab: true, IsSelected: false, IsSuspended: false, HasActiveOperations: false, HasActiveEdits: false, LastActiveUtc: old),
        };

        var result = InactiveTabReclamationEvaluator.SelectTabsToSuspend(
            candidates,
            InactiveTabReclamationMode.After15Minutes,
            now);

        result.Count.Must().Be(1);
        result[0].Must().Be(eligibleId);
    }
}
