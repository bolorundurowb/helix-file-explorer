using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Controls;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class UiSurfaceStyleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Light, 840)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Dark, 840)]
    public void Capture_shouldRenderBrowsingSearchAndSettings(ThemeMode theme, int width)
    {
        var name = $"UiSurface-{theme}-{width}";
        var path = HeadlessScreenshot.Capture(name, new PixelSize(width, 720), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, Studio>();
            services.AddSingleton<IVolumeProvider, Studio>();
            services.AddSingleton<IFileSystemProvider, Studio>();
        }, async (window, vm) =>
        {
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiHome-{theme}-{width}"));
            var pane = vm.ActivePane!;
            pane.NavigateTo(Path.Combine(Studio.Root, "Projects"));
            await pane.RefreshAsync();
            window.UpdateLayout();
            pane.Entries.Count.Must().Be(5);
            var sizeHeader = window.GetVisualDescendants().OfType<SortColumnHeader>().Single(header => header.Title == "Size" && header.IsEffectivelyVisible);
            var headerContent = sizeHeader.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Classes.Contains("headerContent"));
            headerContent.HorizontalAlignment.Must().Be(HorizontalAlignment.Right);
            var sizeValue = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "16.0 KiB" && block.IsEffectivelyVisible);
            sizeValue.TextAlignment.Must().Be(TextAlignment.Right);
            var headerLabel = headerContent.Children.OfType<TextBlock>().Single();
            var headerRight = headerLabel.TranslatePoint(new Point(headerLabel.Bounds.Width, 0), window)!.Value.X;
            var sizeRight = sizeValue.TranslatePoint(new Point(sizeValue.Bounds.Width, 0), window)!.Value.X;
            Math.Abs(headerRight - sizeRight).Must().BeLessThanOrEqualTo(2d);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiDetails-{theme}-{width}"));

            sizeHeader.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            pane.SortColumn.Must().Be(SortColumn.Size);
            var sizePoint = sizeHeader.TranslatePoint(new Point(sizeHeader.Bounds.Width / 2, sizeHeader.Bounds.Height / 2), window)!.Value;
            var descending = pane.SortDescending;
            window.MouseDown(sizePoint, MouseButton.Left);
            window.MouseUp(sizePoint, MouseButton.Left);
            await Task.Yield();
            window.UpdateLayout();
            pane.SortDescending.Must().Be(!descending);
            pane.SortColumn = SortColumn.Name;
            pane.SortDescending = false;

            pane.UpdateSelection(pane.Entries.Where(entry => entry.Name == "Brief.txt").ToArray());
            vm.AddSelectionToShelfCommand.Execute(null);
            var shelf = window.FindControl<Button>("FileShelfButton")!;
            shelf.Flyout!.ShowAt(shelf);
            await Task.Yield();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiShelf-{theme}-{width}"));
            shelf.Flyout.Hide();

            pane.EnterFilterMode();
            await Task.Yield();
            window.UpdateLayout();
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FilterBox" && box.IsEffectivelyVisible);
            query.Focus(NavigationMethod.Tab).Must().BeTrue();
            query.Bounds.Width.Must().BeGreaterThan(300);
            var container = query.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("inputContainer"));
            ((ISolidColorBrush)container.BorderBrush!).Color.Must().Be(((ISolidColorBrush)container.FindResource("HelixFocusBorderBrush")!).Color);
            AssertCentredSearchPills(window);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiQuery-{theme}-{width}"));
            query.Text = "brief";
            await Task.Yield();
            window.UpdateLayout();
            AssertCentredSearchPills(window);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiQueryTyped-{theme}-{width}"));

            vm.OpenSettingsCommand.Execute(null);
            var settings = vm.SelectedTab!.Settings!;
            settings.SelectSection(settings.Sections[1]);
            await Task.Yield();
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<SettingsPage>().Single(page => page.IsEffectivelyVisible);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiSettings-{theme}-{width}"));

            vm.CloseSettingsCommand.Execute(null);
            await vm.ShowWorkspacesCommand.ExecuteAsync(null);
            vm.BeginSaveWorkspaceCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var workspaceName = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NameField");
            workspaceName.IsEffectivelyVisible.Must().BeTrue();
        });
        output.WriteLine(path);
    }

    private static void AssertCentredSearchPills(MainWindow window)
    {
        var pills = window.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible &&
                (button.Classes.Contains("scopePill") || button.Classes.Contains("quickFilterChip"))).ToArray();
        pills.Length.Must().BeGreaterThan(0);

        foreach (var pill in pills)
        {
            var presenter = pill.GetVisualDescendants().OfType<ContentPresenter>().Single();
            pill.Bounds.Height.Must().Be(22d);
            presenter.VerticalContentAlignment.Must().Be(VerticalAlignment.Center);
            presenter.HorizontalContentAlignment.Must().Be(HorizontalAlignment.Center);
            var label = presenter.Child!;
            var centre = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), pill)!.Value;
            Math.Abs(centre.Y - pill.Bounds.Height / 2).Must().BeLessThanOrEqualTo(1d);
            Math.Abs(centre.X - pill.Bounds.Width / 2).Must().BeLessThanOrEqualTo(1d);
        }
    }

    private sealed class Studio : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        internal static string Root { get; } = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Studio");

        public string GetPath(KnownFolderKind folder) => folder == KnownFolderKind.Home
            ? Root : Path.Combine(Root, folder.ToString());

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() =>
        [
            (KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
            (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads"),
            (KnownFolderKind.Pictures, GetPath(KnownFolderKind.Pictures), "Pictures")
        ];

        public IReadOnlyList<VolumeInfo> GetVolumes() =>
            [new(Path.GetPathRoot(Root)!, "Studio", "Studio", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = ["Artwork", "Reference", "Brief.txt", "Schedule.csv", "Notes.md"];
            var entries = names.Select((name, index) => new FileSystemEntry(Path.Combine(path, name), name,
                !Path.HasExtension(name), 1024L << (index * 2), new DateTime(2026, 12, 7, 10, 30, 0, DateTimeKind.Utc),
                Path.GetExtension(name))).ToArray();
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }
}
