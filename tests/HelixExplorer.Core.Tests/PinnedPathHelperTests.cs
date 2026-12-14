using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.Core.Tests;

public class PinnedPathHelperTests
{
    [Fact]
    public void MergeUserPins_PrefersUserOrderThenDefaults()
    {
        var user = new[] { @"D:\Projects", @"C:\Custom" };
        var defaults = new[] { @"C:\Users", @"D:\Projects" };

        var merged = PinnedPathHelper.MergeUserPins(user, defaults);

        merged.Count.Must().Be(3);
        merged[0].Path.Must().Be(@"D:\Projects");
        merged[1].Path.Must().Be(@"C:\Custom");
        merged[2].Path.Must().Be(@"C:\Users");
    }

    [Fact]
    public void MergeUserPins_SkipsUnpinnedDefaults()
    {
        var user = Array.Empty<string>();
        var defaults = new[] { @"C:\Users", @"C:\Desktop" };
        var unpinned = new[] { @"C:\Desktop" };

        var merged = PinnedPathHelper.MergeUserPins(user, defaults, unpinned);

        merged.Must().HaveCount(1);
        merged[0].Path.Must().Be(@"C:\Users");
    }

    [Fact]
    public void IsPinnedOrDefault_ReturnsFalseForUnpinnedDefault()
    {
        var pinned = new List<string>();
        var unpinned = new List<string> { @"C:\Desktop" };
        var defaults = new[] { @"C:\Desktop", @"C:\Users" };

        PinnedPathHelper.IsPinnedOrDefault(pinned, unpinned, defaults, @"C:\Desktop").Must().BeFalse();
        PinnedPathHelper.IsPinnedOrDefault(pinned, unpinned, defaults, @"C:\Users").Must().BeTrue();
    }

    [Fact]
    public void IsVisibleInSidebar_MatchesMergedSidebarState()
    {
        var pinned = new List<string> { @"D:\Work" };
        var unpinned = new List<string> { @"C:\Desktop" };
        var defaults = new[] { @"C:\Desktop", @"C:\Users" };

        PinnedPathHelper.IsVisibleInSidebar(pinned, unpinned, defaults, @"D:\Work").Must().BeTrue();
        PinnedPathHelper.IsVisibleInSidebar(pinned, unpinned, defaults, @"C:\Desktop").Must().BeFalse();
        PinnedPathHelper.IsVisibleInSidebar(pinned, unpinned, defaults, @"C:\Users").Must().BeTrue();
    }

    [Fact]
    public void IsPinned_IsCaseInsensitive()
    {
        var pins = new List<string> { @"C:\Work" };

        PinnedPathHelper.IsPinned(pins, @"c:\work").Must().BeTrue();
        PinnedPathHelper.IsPinned(pins, @"C:\Other").Must().BeFalse();
    }

    [Fact]
    public void ResolvePins_shouldMigrateLegacyPinnedPathsIntact_whenPinnedItemsIsEmpty()
    {
        var settings = new AppSettings
        {
            PinnedPaths = [@"D:\Projects", @"C:\Work"]
        };
        (string Path, string DisplayName)[] defaults = [(@"C:\Users\Documents", "Documents")];

        var resolved = PinnedPathHelper.ResolvePins(settings, defaults, static _ => true);

        resolved.Count.Must().Be(3);
        resolved[0].Path.Must().Be(@"D:\Projects");
        resolved[0].DisplayLabel.Must().Be("Projects");
        resolved[0].HasCustomAlias.Must().BeFalse();
        resolved[1].Path.Must().Be(@"C:\Work");
        resolved[2].Path.Must().Be(@"C:\Users\Documents");
        resolved[2].DisplayLabel.Must().Be("Documents");
    }

    [Fact]
    public void TrySetAlias_shouldKeepSameNamedFoldersDistinctAndRestoreOriginalLabel()
    {
        var settings = new AppSettings
        {
            PinnedPaths = [@"C:\Alpha\Reports", @"C:\Beta\Reports"]
        };
        (string Path, string DisplayName)[] defaults = [];

        PinnedPathHelper.TrySetAlias(settings, defaults, @"C:\Alpha\Reports", "Alpha reports").Must().BeTrue();
        PinnedPathHelper.TrySetAlias(settings, defaults, @"C:\Beta\Reports", "Beta reports").Must().BeTrue();

        var aliased = PinnedPathHelper.ResolvePins(settings, defaults, static _ => true);
        aliased[0].Path.Must().Be(@"C:\Alpha\Reports");
        aliased[0].DisplayLabel.Must().Be("Alpha reports");
        aliased[0].DefaultLabel.Must().Be("Reports");
        aliased[0].HasCustomAlias.Must().BeTrue();
        aliased[1].Path.Must().Be(@"C:\Beta\Reports");
        aliased[1].DisplayLabel.Must().Be("Beta reports");

        PinnedPathHelper.TryRestoreAlias(settings, defaults, @"C:\Alpha\Reports").Must().BeTrue();

        var restored = PinnedPathHelper.ResolvePins(settings, defaults, static _ => true);
        restored[0].DisplayLabel.Must().Be("Reports");
        restored[0].HasCustomAlias.Must().BeFalse();
        restored[1].DisplayLabel.Must().Be("Beta reports");
    }

    [Fact]
    public void TryMovePin_shouldReorderPinsAndPreserveAliases()
    {
        var settings = new AppSettings
        {
            PinnedItems =
            [
                new PinnedItem(@"C:\First", "Primary"),
                new PinnedItem(@"C:\Second", "Secondary")
            ]
        };
        (string Path, string DisplayName)[] defaults = [(@"C:\Docs", "Documents")];

        PinnedPathHelper.TryMovePin(settings, defaults, @"C:\Docs", -1).Must().BeTrue();

        var resolved = PinnedPathHelper.ResolvePins(settings, defaults, static _ => true);
        resolved.Select(p => p.Path).ToArray().Must().BeSequenceEqual([@"C:\First", @"C:\Docs", @"C:\Second"]);
        resolved[0].DisplayLabel.Must().Be("Primary");
        resolved[2].DisplayLabel.Must().Be("Secondary");
    }

    [Fact]
    public void TryUndoRemove_shouldRestoreOriginalPositionAndAlias_whenRemovedPinHadAlias()
    {
        var settings = new AppSettings
        {
            PinnedItems =
            [
                new PinnedItem(@"C:\Alpha\Reports", "Alpha reports"),
                new PinnedItem(@"C:\Beta\Reports", "Beta reports")
            ]
        };
        (string Path, string DisplayName)[] defaults = [(@"C:\Docs", "Documents")];

        PinnedPathHelper.TryUnpin(settings, defaults, @"C:\Beta\Reports", out var removed).Must().BeTrue();
        removed.Must().NotBeNull();
        removed!.OriginalIndex.Must().Be(1);
        removed.Alias.Must().Be("Beta reports");

        PinnedPathHelper.ResolvePins(settings, defaults, static _ => true)
            .Select(p => p.Path).ToArray().Must().BeSequenceEqual([@"C:\Alpha\Reports", @"C:\Docs"]);

        PinnedPathHelper.TryUndoRemove(settings, defaults, removed).Must().BeTrue();

        var restored = PinnedPathHelper.ResolvePins(settings, defaults, static _ => true);
        restored.Select(p => p.Path).ToArray().Must().BeSequenceEqual([@"C:\Alpha\Reports", @"C:\Beta\Reports", @"C:\Docs"]);
        restored[1].DisplayLabel.Must().Be("Beta reports");
        restored[1].HasCustomAlias.Must().BeTrue();
    }

    [Fact]
    public void ResolvePins_shouldKeepMissingTargetsManageable_whenDirectoryDoesNotExist()
    {
        var settings = new AppSettings
        {
            PinnedItems =
            [
                new PinnedItem(@"C:\Studio\Live", "Live"),
                new PinnedItem(@"C:\Studio\Gone", "Archived")
            ]
        };
        (string Path, string DisplayName)[] defaults = [];

        var resolved = PinnedPathHelper.ResolvePins(
            settings,
            defaults,
            path => string.Equals(path, @"C:\Studio\Live", StringComparison.OrdinalIgnoreCase));

        resolved.Count.Must().Be(2);
        resolved[0].IsMissing.Must().BeFalse();
        resolved[1].IsMissing.Must().BeTrue();
        resolved[1].DisplayLabel.Must().Be("Archived");

        PinnedPathHelper.TryMovePin(settings, defaults, @"C:\Studio\Gone", -1).Must().BeTrue();
        PinnedPathHelper.TrySetAlias(settings, defaults, @"C:\Studio\Gone", "Offline backup").Must().BeTrue();
        PinnedPathHelper.TryUnpin(settings, defaults, @"C:\Studio\Gone", out var removed).Must().BeTrue();
        PinnedPathHelper.TryUndoRemove(settings, defaults, removed!).Must().BeTrue();

        var afterUndo = PinnedPathHelper.ResolvePins(
            settings,
            defaults,
            path => string.Equals(path, @"C:\Studio\Live", StringComparison.OrdinalIgnoreCase));
        afterUndo[0].Path.Must().Be(@"C:\Studio\Gone");
        afterUndo[0].DisplayLabel.Must().Be("Offline backup");
        afterUndo[0].IsMissing.Must().BeTrue();
    }
}

public class ClipboardCutStateTests
{
    [Fact]
    public void IsPathCut_IsCaseInsensitive()
    {
        var clipboard = new InternalClipboardService();
        clipboard.SetCut([@"C:\Work\File.txt"], @"C:\Work");

        ClipboardCutState.IsPathCut(clipboard, @"c:\work\file.txt").Must().BeTrue();
        ClipboardCutState.IsPathCut(clipboard, @"C:\Other").Must().BeFalse();
    }

    [Fact]
    public void IsPathCut_ReturnsFalseForCopyOperation()
    {
        var clipboard = new InternalClipboardService();
        clipboard.SetCopy([@"C:\Work\File.txt"], @"C:\Work");

        ClipboardCutState.IsPathCut(clipboard, @"C:\Work\File.txt").Must().BeFalse();
    }
}
