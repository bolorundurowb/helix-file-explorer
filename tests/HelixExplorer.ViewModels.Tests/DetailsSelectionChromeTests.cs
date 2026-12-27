using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using HelixExplorer.Windows.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace HelixExplorer.ViewModels.Tests;

public sealed class DetailsSelectionChromeTests
{
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Click_shouldKeepRowChromeWithoutCurrentCellOutline_whenADetailsRowIsSelected(ThemeMode theme)
    {
        var folder = Directory.CreateTempSubdirectory("helix-192-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "Harbour notes.md"), "notes");
            File.WriteAllText(Path.Combine(folder.FullName, "Ledger.txt"), "ledger");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "Sketches"));

            HeadlessScreenshot.Capture($"DetailsChrome-{theme}", new PixelSize(1200, 720), theme, services =>
            {
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(folder.FullName);
                await pane.RefreshAsync();
                pane.SetViewMode(LayoutMode.Details);
                window.UpdateLayout();

                var paneView = window.GetVisualDescendants().OfType<PaneView>()
                    .Single(view => view.IsEffectivelyVisible && view.DataContext == pane);
                var notes = pane.Entries.Single(entry => entry.Name == "Harbour notes.md");
                ClickRow(window, paneView, notes);
                window.UpdateLayout();

                pane.SelectedEntries.Single().Must().Be(notes);
                AssertSelectedDetailsChrome(window, paneView, notes, accentBar: true);
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Click_shouldKeepInactiveDetailsSelectionCoherent_whenTheOtherPaneHasFocus()
    {
        var folder = Directory.CreateTempSubdirectory("helix-192-inactive-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "Harbour notes.md"), "notes");
            File.WriteAllText(Path.Combine(folder.FullName, "Ledger.txt"), "ledger");

            HeadlessScreenshot.Capture("DetailsChrome-Inactive", new PixelSize(1360, 720), ThemeMode.Dark, services =>
            {
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }, async (window, vm) =>
            {
                var tab = vm.SelectedTab!;
                tab.LeftPane.NavigateTo(folder.FullName);
                window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
                tab.IsDualPane.Must().BeTrue();
                tab.RightPane!.NavigateTo(folder.FullName);
                await tab.LeftPane.RefreshAsync();
                await tab.RightPane.RefreshAsync();
                tab.LeftPane.SetViewMode(LayoutMode.Details);
                tab.RightPane.SetViewMode(LayoutMode.Details);
                window.UpdateLayout();

                var panes = window.GetVisualDescendants().OfType<PaneView>().Where(view => view.IsEffectivelyVisible).ToArray();
                var left = panes.Single(view => view.DataContext == tab.LeftPane);
                var right = panes.Single(view => view.DataContext == tab.RightPane);
                var notes = tab.LeftPane.Entries.Single(entry => entry.Name == "Harbour notes.md");
                var ledger = tab.RightPane.Entries.Single(entry => entry.Name == "Ledger.txt");
                ClickRow(window, left, notes);
                ClickRow(window, right, ledger);
                window.UpdateLayout();

                left.Classes.Contains("inactive").Must().BeTrue();
                tab.LeftPane.SelectedEntries.Single().Must().Be(notes);
                AssertSelectedDetailsChrome(window, left, notes, accentBar: false);
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void AssertSelectedDetailsChrome(Window window, PaneView paneView, EntryItemViewModel entry, bool accentBar)
    {
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("No frame was rendered.");
        using var stream = new MemoryStream();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using var bitmap = SKBitmap.Decode(stream)
            ?? throw new InvalidOperationException("The captured frame could not be decoded.");

        var row = paneView.GetVisualDescendants().OfType<DataGridRow>()
            .Single(candidate => candidate.IsEffectivelyVisible && candidate.DataContext == entry);
        var cells = row.GetVisualDescendants().OfType<DataGridCell>().Where(cell => cell.IsEffectivelyVisible).ToArray();
        cells.Length.Must().BeGreaterThanOrEqualTo(2);
        var nameCell = cells[0];
        var dateCell = cells[1];

        // Sample the cell padding above the filename so glyph pixels are not treated as chrome.
        const double padY = 3;
        var nameInterior = Sample(bitmap, window, nameCell, nameCell.Bounds.Width - 10, padY);
        var nameRightEdge = Sample(bitmap, window, nameCell, nameCell.Bounds.Width - 1.5, padY);
        var dateInterior = Sample(bitmap, window, dateCell, 8, padY);
        Contrast(nameRightEdge, nameInterior).Must().BeLessThan(48);
        Contrast(nameRightEdge, dateInterior).Must().BeLessThan(48);

        var rowTop = Sample(bitmap, window, row, row.Bounds.Width / 2, 0.5);
        var aboveRow = Sample(bitmap, window, row, row.Bounds.Width / 2, -3);
        Contrast(rowTop, aboveRow).Must().BeGreaterThan(24);

        var selectionBar = Sample(bitmap, window, nameCell, 1, nameCell.Bounds.Height / 2);
        if (accentBar)
            IsAccentBar(selectionBar).Must().BeTrue();
        nameCell.BorderThickness.Left.Must().BeGreaterThan(0);
        row.IsSelected.Must().BeTrue();
        ((ISolidColorBrush)nameCell.BorderBrush!).Color.A.Must().BeGreaterThan((byte)0);
    }

    private static SKColor Sample(SKBitmap bitmap, Window window, Visual visual, double x, double y)
    {
        var point = visual.TranslatePoint(new Point(x, y), window)
            ?? throw new InvalidOperationException("The sampled control is not in the window.");
        var px = Math.Clamp((int)Math.Round(point.X), 0, bitmap.Width - 1);
        var py = Math.Clamp((int)Math.Round(point.Y), 0, bitmap.Height - 1);
        return bitmap.GetPixel(px, py);
    }

    private static int Contrast(SKColor left, SKColor right)
        => Math.Abs(left.Red - right.Red) + Math.Abs(left.Green - right.Green) + Math.Abs(left.Blue - right.Blue);

    private static bool IsAccentBar(SKColor colour)
        => colour.Blue > colour.Red + 20 && colour.Blue > colour.Green;

    private static void ClickRow(Window window, PaneView pane, EntryItemViewModel item)
    {
        var row = pane.GetVisualDescendants().OfType<DataGridRow>().Single(r => r.IsEffectivelyVisible && r.DataContext == item);
        var point = row.TranslatePoint(new Point(45, row.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
