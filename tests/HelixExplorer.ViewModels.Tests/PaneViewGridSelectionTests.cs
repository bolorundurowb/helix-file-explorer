using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Controls;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PaneViewGridSelectionTests
{
    [Fact]
    public void GridView_shouldTakeKeyboardFocus_whenATileIsClicked()
    {
        RunGridGesture((window, view, pane, entries) =>
        {
            ClickTile(window, view, entries[0]);

            var grid = view.GetVisualDescendants().OfType<VirtualizingFileGrid>().Single();
            grid.IsKeyboardFocusWithin.Must().BeTrue();
            pane.SelectedEntries.Select(entry => entry.Name).Must().BeSequenceEqual(["alpha.txt"]);
        });
    }

    [Fact]
    public void SelectGridNavigationTarget_shouldExtendTheSelection_whenShiftRightFollowsATileClick()
    {
        RunGridGesture((window, view, pane, entries) =>
        {
            ClickTile(window, view, entries[0]);
            PressShiftArrow(window, Key.Right, PhysicalKey.ArrowRight);

            pane.SelectedEntries.Select(entry => entry.Name).Must().BeSequenceEqual(["alpha.txt", "bravo.txt"]);
        });
    }

    [Fact]
    public void SelectGridNavigationTarget_shouldExtendTheSelection_whenShiftLeftFollowsATileClick()
    {
        RunGridGesture((window, view, pane, entries) =>
        {
            ClickTile(window, view, entries[1]);
            PressShiftArrow(window, Key.Left, PhysicalKey.ArrowLeft);

            pane.SelectedEntries.Select(entry => entry.Name).Must().BeSequenceEqual(["alpha.txt", "bravo.txt"]);
        });
    }

    [Fact]
    public void SelectGridNavigationTarget_shouldExtendTheSelection_whenTheGridIsFocusedFromTheKeyboard()
    {
        RunGridGesture((window, view, pane, entries) =>
        {
            pane.SelectEntry(entries[0], KeyModifiers.None);
            var grid = view.GetVisualDescendants().OfType<VirtualizingFileGrid>().Single();
            grid.Focus().Must().BeTrue();
            Dispatcher.UIThread.RunJobs();

            PressShiftArrow(window, Key.Right, PhysicalKey.ArrowRight);

            pane.SelectedEntries.Select(entry => entry.Name).Must().BeSequenceEqual(["alpha.txt", "bravo.txt"]);
        });
    }

    private static void RunGridGesture(Action<Window, PaneView, PaneViewModel, EntryItemViewModel[]> gesture)
    {
        var profile = Directory.CreateTempSubdirectory("helix-grid-shift-");
        try
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                using var provider = HeadlessWindowServices.Create(profile.FullName)
                    .BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                using var pane = scope.ServiceProvider.GetRequiredService<IPaneViewModelFactory>().Create();
                var entries = new[]
                {
                    CreateEntry(profile.FullName, "alpha.txt"),
                    CreateEntry(profile.FullName, "bravo.txt"),
                    CreateEntry(profile.FullName, "charlie.txt"),
                    CreateEntry(profile.FullName, "delta.txt"),
                };
                foreach (var entry in entries)
                    pane.Entries.Add(entry);

                pane.SetViewMode(LayoutMode.Grid);
                var view = new PaneView { DataContext = pane };
                var window = new Window { Content = view, Width = 900, Height = 600 };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    gesture(window, view, pane, entries);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    private static EntryItemViewModel CreateEntry(string folder, string name)
        => new(new(Path.Combine(folder, name), name, false, 12, DateTime.MinValue, ".txt"));

    private static void ClickTile(Window window, PaneView view, EntryItemViewModel entry)
    {
        var tile = view.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Classes.Contains("fileTile")
                              && border.IsEffectivelyVisible
                              && ReferenceEquals(border.DataContext, entry));
        var origin = tile.TranslatePoint(new Point(0, 0), window)!.Value;
        var point = new Point(origin.X + (tile.Bounds.Width / 2), origin.Y + (tile.Bounds.Height / 2));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressShiftArrow(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.Shift, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.Shift, physicalKey, null);
        Dispatcher.UIThread.RunJobs();
    }
}
