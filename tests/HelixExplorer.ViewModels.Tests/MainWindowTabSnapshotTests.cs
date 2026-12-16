using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class MainWindowTabSnapshotTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(800, ThemeMode.Dark)]
    [InlineData(1360, ThemeMode.Light)]
    public void ReopenClosedTab_shouldRestoreSplitTabsInReverseCloseOrder(int width, ThemeMode theme)
    {
        var watchers = new List<VirtualFileChangeWatcher>();

        var screenshot = HeadlessScreenshot.Capture($"ReopenSplit-{width}", new PixelSize(width, 650), theme,
            services => services.AddTransient<IFileChangeWatcher>(_ =>
            {
                var watcher = new VirtualFileChangeWatcher();
                watchers.Add(watcher);
                return watcher;
            }),
            (window, vm) =>
            {
                var first = ArrangeSplitTab(vm, "Projects", "Assets", PaneSplitOrientation.Horizontal);
                var second = ArrangeSplitTab(vm, "Invoices", "Receipts", PaneSplitOrientation.Vertical);
                vm.CloseTabCommand.Execute(first);
                vm.CloseTabCommand.Execute(second);

                window.KeyPress(Key.T, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.T, null);
                var reopenedSecond = vm.SelectedTab!;
                window.KeyPress(Key.T, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.T, null);
                var reopenedFirst = vm.SelectedTab!;

                reopenedSecond.Label.Must().Be("Invoices");
                reopenedSecond.Orientation.Must().Be(PaneSplitOrientation.Vertical);
                reopenedSecond.LeftPane.CurrentPath.Must().Be(second.LeftPane.CurrentPath);
                reopenedFirst.Label.Must().Be("Projects");
                reopenedFirst.Orientation.Must().Be(PaneSplitOrientation.Horizontal);
                reopenedFirst.LeftPane.ViewMode.Must().Be(LayoutMode.List);
                reopenedFirst.RightPane!.ViewMode.Must().Be(LayoutMode.Grid);
                reopenedFirst.ActivePane.Must().Be(reopenedFirst.RightPane);
                reopenedFirst.RightPane.CurrentPath.Must().Be(first.ActivePane.CurrentPath);
                watchers.Skip(1).Take(4).All(watcher => !watcher.IsWatching).Must().BeTrue();
                vm.HasClosedTab.Must().BeFalse();
                return Task.CompletedTask;
            });

        output.WriteLine(screenshot);
    }

    [Fact]
    public void Duplicate_shouldOpenAnIndependentTabWithTheSamePresentation()
    {
        var screenshot = HeadlessScreenshot.Capture("DuplicateSplit", new PixelSize(1360, 650), ThemeMode.Light,
            _ => { }, (_, vm) =>
            {
                var source = ArrangeSplitTab(vm, "Work", "Review", PaneSplitOrientation.Vertical);
                source.IsPinned = true;
                source.Tint = Avalonia.Media.Colors.CornflowerBlue;

                source.DuplicateCommand.Execute(null);
                var duplicate = vm.SelectedTab!;

                ReferenceEquals(source, duplicate).Must().BeFalse();
                duplicate.Label.Must().Be(source.Label);
                duplicate.Tint.Must().Be(source.Tint);
                duplicate.IsPinned.Must().BeTrue();
                duplicate.LeftPane.CurrentPath.Must().Be(source.LeftPane.CurrentPath);
                duplicate.RightPane!.ViewMode.Must().Be(source.RightPane!.ViewMode);
                duplicate.ActivePane.NavigateTo(Path.Combine(Path.GetTempPath(), "Other"));
                Path.GetFileName(Path.TrimEndingDirectorySeparator(source.ActivePane.CurrentPath)).Must().Be("Review");
                Path.TrimEndingDirectorySeparator(duplicate.ActivePane.CurrentPath).Must().Be(Path.Combine(Path.GetTempPath(), "Other"));
                return Task.CompletedTask;
            });

        output.WriteLine(screenshot);
    }

    private static TabViewModel ArrangeSplitTab(MainWindowViewModel vm, string left, string right,
        PaneSplitOrientation orientation)
    {
        vm.NewTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Label = left;
        tab.LeftPane.NavigateTo(Path.Combine(Path.GetTempPath(), "Helix Workspace", left));
        tab.ToggleDualPaneCommand.Execute(null);
        tab.Orientation = orientation;
        tab.RightPane!.NavigateTo(Path.Combine(Path.GetTempPath(), "Helix Workspace", right));
        tab.LeftPane.SetViewMode(LayoutMode.List);
        tab.RightPane.SetViewMode(LayoutMode.Grid);
        tab.SetActivePane(tab.RightPane);
        return tab;
    }
}
