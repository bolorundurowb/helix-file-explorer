using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Controls;
using HelixExplorer.Converters;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PaneViewTests
{
    [Theory]
    [InlineData(LayoutMode.List)]
    [InlineData(LayoutMode.Grid)]
    public void InlineRename_shouldAcceptTyping_whenTheLayoutHasChanged(LayoutMode layout)
    {
        var profile = Directory.CreateTempSubdirectory("helix-rename-");
        try
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                using var provider = HeadlessWindowServices.Create(profile.FullName)
                    .BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                using var pane = scope.ServiceProvider.GetRequiredService<IPaneViewModelFactory>().Create();
                var entry = new EntryItemViewModel(new(
                    Path.Combine(profile.FullName, "report.txt"), "report.txt", false, 12, DateTime.MinValue, ".txt"));
                pane.Entries.Add(entry);
                var view = new PaneView { DataContext = pane };
                var window = new Window { Content = view, Width = 900, Height = 600 };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    pane.SetViewMode(layout);
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    pane.SelectedEntry = entry;

                    pane.BeginRenameCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    window.KeyTextInput("notes");

                    var editor = view.GetVisualDescendants().OfType<TextBox>()
                        .Single(box => box.IsEffectivelyVisible && ReferenceEquals(box.DataContext, entry));
                    editor.IsKeyboardFocusWithin.Must().BeTrue();
                    entry.RenameText.Must().Be("notes.txt");
                }
                finally
                {
                    pane.CancelRenameCommand.Execute(null);
                    window.Close();
                }
            });
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("12 B")]
    [InlineData("TXT File")]
    public void DetailsRename_shouldNotStart_whenANonNameCellOnASelectedRowIsClicked(string cellText)
    {
        var renamed = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            Click(window, FindCellText(view, entry, cellText));
            await WaitForRenameDelay();
            return pane.IsRenaming;
        });

        renamed.Must().BeFalse();
    }

    [Fact]
    public void DetailsRename_shouldNotStart_whenTheDateModifiedCellOnASelectedRowIsClicked()
    {
        var renamed = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            Click(window, FindDateModifiedCell(view, entry));
            await WaitForRenameDelay();
            return pane.IsRenaming;
        });

        renamed.Must().BeFalse();
    }

    [Fact]
    public void DetailsRename_shouldStart_whenTheSelectedNameIsClicked()
    {
        var renamed = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            Click(window, FindNameText(view, entry));
            await WaitForRenameDelay();
            return pane.IsRenaming;
        });

        renamed.Must().BeTrue();
    }

    [Fact]
    public void DetailsRename_shouldStart_whenTheSelectedIconIsClicked()
    {
        var renamed = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            var icon = view.GetVisualDescendants().OfType<EntryVisualView>()
                .Single(visual => visual.IsEffectivelyVisible && ReferenceEquals(visual.DataContext, entry));
            Click(window, icon);
            await WaitForRenameDelay();
            return pane.IsRenaming;
        });

        renamed.Must().BeTrue();
    }

    [Theory]
    [InlineData("12 B")]
    [InlineData("TXT File")]
    public void ActivateEntry_shouldOpenTheItem_whenANonNameCellIsDoubleClicked(string cellText)
    {
        var opened = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            string? activated = null;
            pane.EntryActivated += (_, item) => activated = item.FullPath;
            pane.SelectEntry(entry, KeyModifiers.None);
            DoubleClick(window, FindCellText(view, entry, cellText));
            await WaitForRenameDelay();
            pane.IsRenaming.Must().BeFalse();
            return activated;
        });

        opened.Must().EndWith("report.txt");
    }

    [Fact]
    public void ActivateEntry_shouldOpenTheItem_whenTheDateModifiedCellIsDoubleClicked()
    {
        var opened = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            string? activated = null;
            pane.EntryActivated += (_, item) => activated = item.FullPath;
            pane.SelectEntry(entry, KeyModifiers.None);
            DoubleClick(window, FindDateModifiedCell(view, entry));
            await WaitForRenameDelay();
            pane.IsRenaming.Must().BeFalse();
            return activated;
        });

        opened.Must().EndWith("report.txt");
    }

    [Fact]
    public void ActivateEntry_shouldOpenTheItem_whenTheNameIsDoubleClicked()
    {
        var opened = RunDetailsGesture(async (window, view, pane, entry) =>
        {
            string? activated = null;
            pane.EntryActivated += (_, item) => activated = item.FullPath;
            pane.SelectEntry(entry, KeyModifiers.None);
            DoubleClick(window, FindNameText(view, entry));
            await WaitForRenameDelay();
            pane.IsRenaming.Must().BeFalse();
            return activated;
        });

        opened.Must().EndWith("report.txt");
    }

    [Fact]
    public void BeginRename_shouldStart_whenRenameIsRequestedAfterASizeClick()
    {
        var renamed = RunDetailsGesture((window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            Click(window, FindCellText(view, entry, "12 B"));
            pane.BeginRenameCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            return Task.FromResult(pane.IsRenaming);
        });

        renamed.Must().BeTrue();
    }

    [Fact]
    public void CancelRename_shouldEndRename_whenEscapeIsPressed()
    {
        var renamed = RunDetailsGesture((window, view, pane, entry) =>
        {
            pane.SelectEntry(entry, KeyModifiers.None);
            pane.BeginRenameCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            pane.IsRenaming.Must().BeTrue();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            return Task.FromResult(pane.IsRenaming);
        });

        renamed.Must().BeFalse();
    }

    private static readonly TimeSpan RenameWait = TimeSpan.FromMilliseconds(900);

    private static Task WaitForRenameDelay() => Task.Delay(RenameWait);

    private static T RunDetailsGesture<T>(
        Func<Window, PaneView, PaneViewModel, EntryItemViewModel, Task<T>> gesture)
    {
        var profile = Directory.CreateTempSubdirectory("helix-details-rename-");
        try
        {
            return HeadlessSession.RunOnUiThread(async () =>
            {
                using var provider = HeadlessWindowServices.Create(profile.FullName)
                    .BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                using var pane = scope.ServiceProvider.GetRequiredService<IPaneViewModelFactory>().Create();
                var path = Path.Combine(profile.FullName, "report.txt");
                File.WriteAllText(path, "hello");
                var entry = new EntryItemViewModel(new(path, "report.txt", false, 12, DateTime.UtcNow, ".txt"));
                pane.Entries.Add(entry);
                pane.SetViewMode(LayoutMode.Details);
                var view = new PaneView { DataContext = pane };
                var window = new Window { Content = view, Width = 900, Height = 600 };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    return await gesture(window, view, pane, entry);
                }
                finally
                {
                    pane.CancelRenameCommand.Execute(null);
                    window.Close();
                }
            });
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    private static TextBlock FindNameText(PaneView view, EntryItemViewModel entry)
        => view.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.IsEffectivelyVisible
                             && ReferenceEquals(block.DataContext, entry)
                             && block.Text == entry.DisplayStem);

    private static TextBlock FindCellText(PaneView view, EntryItemViewModel entry, string text)
        => view.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.IsEffectivelyVisible
                             && ReferenceEquals(block.DataContext, entry)
                             && block.Text == text);

    private static TextBlock FindDateModifiedCell(PaneView view, EntryItemViewModel entry)
    {
        var text = (string)ModifiedDateConverter.Instance.Convert(
            entry.ModifiedUtc, typeof(string), null, System.Globalization.CultureInfo.CurrentCulture)!;
        return FindCellText(view, entry, text);
    }

    private static void Click(Window window, Control target)
    {
        var point = Centre(target, window);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void DoubleClick(Window window, Control target)
    {
        Click(window, target);
        Click(window, target);
    }

    private static Point Centre(Control control, Window window)
    {
        var origin = control.TranslatePoint(new Point(0, 0), window)!.Value;
        return new Point(origin.X + (control.Bounds.Width / 2), origin.Y + (control.Bounds.Height / 2));
    }
}
