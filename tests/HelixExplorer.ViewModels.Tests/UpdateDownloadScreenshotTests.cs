using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.Views;

namespace HelixExplorer.ViewModels.Tests;

public sealed class UpdateDownloadScreenshotTests
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200, 900, LayoutDensity.Default)]
    [InlineData(ThemeMode.Dark, 1200, 900, LayoutDensity.Default)]
    [InlineData(ThemeMode.Dark, 840, 600, LayoutDensity.Compact)]
    public void CaptureUpdateSettings(ThemeMode theme, int width, int height, LayoutDensity density)
    {
        var suffix = theme == ThemeMode.Dark ? "Dark" : string.Empty;
        HeadlessScreenshot.Capture($"UpdateInstalled{suffix}-{width}-after", new PixelSize(width, height), theme, _ => { }, async (window, main, themes) =>
        {
            themes.ApplyLayout(density, 100);
            using var metadata = new HttpClient();
            using var download = new HttpClient(new PendingDownloadHandler());
            main.OpenSettingsCommand.Execute(null);
            await Task.Yield();
            var page = window.GetVisualDescendants().OfType<SettingsPage>().Single(p => p.IsEffectivelyVisible);
            var modal = window.FindControl<UpdateDialog>("UpdateDialogPanel")!;
            ReferenceEquals(modal.DataContext, main.UpdateSettings).Must().BeTrue();
            var installer = new ReleaseDownload("Helix-99.0.0-windows-x64.exe", new Uri("https://example.test"), 84000000, null);
            var portable = new ReleaseDownload("Helix-99.0.0-windows-x64-portable.zip", new Uri("https://example.test"), 92000000, null);
            SettingsPageViewModel ShowDistribution(DistributionKind kind, IReadOnlyList<ReleaseDownload> packages, ReleaseDownload? selected)
            {
                main.IsUpdateDialogOpen = false;
                var settings = new SettingsPageViewModel(main, new WeakReferenceMessenger(),
                    new SettingsPageViewModelTests.DownloadDialogs(Path.GetTempPath()), null, new ReleaseMetadataClient(metadata), download, kind);
                settings.SelectSection(settings.Sections.Last());
                settings.UpdateStatus = $"Update available: v99.0.0 (current: v{settings.AppVersion.Split('+')[0]})";
                settings.ReleasePage = "https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v99.0.0";
                settings.Changelog = "Added\n\n- Read release notes, package size and download speed in the update dialogue.\n- Download the package matching your distribution.";
                settings.AvailableDownloads = packages;
                settings.SelectedDownload = selected;
                page.DataContext = settings;
                modal.DataContext = settings;
                return settings;
            }

            var unknown = ShowDistribution(DistributionKind.Unknown, [installer, portable], null);
            await Task.Yield();
            window.UpdateLayout();
            var review = page.FindControl<Button>("ReviewUpdateButton")!;
            page.FindControl<Button>("CheckUpdateButton")!.Classes.Contains("action").Must().BeTrue();
            page.FindControl<Button>("OpenLogsButton")!.Classes.Contains("action").Must().BeTrue();
            review.Classes.Contains("action").Must().BeTrue();
            review.Classes.Contains("primary").Must().BeTrue();
            HeadlessScreenshot.SaveFrame(window, $"UpdateSettings{suffix}-{width}-after");
            unknown.ShowUpdateDialogCommand.Execute(null);
            await Task.Yield();
            modal.IsEffectivelyVisible.Must().BeTrue();
            HeadlessScreenshot.SaveFrame(window, $"UpdateUnknown{suffix}-{width}-after");
            var picker = modal.FindControl<ComboBox>("PackagePicker")!;
            picker.IsDropDownOpen = true;
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, $"UpdateChoices{suffix}-{width}-after");
            picker.IsDropDownOpen = false;

            var portableSettings = ShowDistribution(DistributionKind.Portable, [portable], portable);
            portableSettings.ShowUpdateDialogCommand.Execute(null);
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, $"UpdatePortable{suffix}-{width}-after");
            var button = modal.FindControl<Button>("DownloadUpdateButton")!;
            button.Classes.Contains("primary").Must().BeTrue();
            var task = portableSettings.DownloadUpdateCommand.ExecuteAsync(null);
            portableSettings.DownloadProgress = 42;
            portableSettings.DownloadDetails = SettingsPageViewModel.FormatDownloadDetails(new ReleaseDownloadProgress(38640000, 42, 5200000), portable.Size);
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, $"UpdateProgress{suffix}-{width}-after");
            portableSettings.DownloadUpdateCancelCommand.Execute(null);
            await task;

            var installed = ShowDistribution(DistributionKind.Installed, [installer], installer);
            installed.ShowUpdateDialogCommand.Execute(null);
            await Task.Yield();
        });
    }

    [Fact]
    public void ShowUpdateDialog_shouldKeepActionsAccessible_whenReleaseNotesAreLong()
    {
        HeadlessScreenshot.Capture("UpdateLongNotesDark-840-closed", new PixelSize(840, 600), ThemeMode.Dark, _ => { }, async (window, main, themes) =>
        {
            themes.ApplyLayout(LayoutDensity.Compact, 100);
            main.OpenSettingsCommand.Execute(null);
            var settings = main.UpdateSettings;
            settings.SelectSection(settings.Sections.Last());
            settings.UpdateStatus = "Update available: v99.0.0";
            settings.ReleasePage = "https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v99.0.0";
            settings.Changelog = """
                Added

                - Search across indexed folders without leaving the current file view.
                - Compare two open folders and review their differences before synchronising.
                - Review release notes and download the package matching your distribution.
                - Find duplicate files and choose which copies to keep.
                - Inspect large folders by size and see how storage is used.
                - Open nested archives directly from the file manager.
                - Choose the application's language in Appearance settings.
                - Keep frequently used folders and files on the home page.

                Changed

                - Show clearer transfer progress for large downloads and file operations.
                - Improve keyboard navigation in Details and Grid views.
                - Keep context menus and controls consistent in light and dark themes.
                - Preserve per-folder view preferences when reopening a location.

                Fixed

                - Restore the selected tab when reopening the last session.
                - Keep selection visible after sorting and filtering a large folder.
                - Avoid overlapping the tab preview with its title tooltip.
                - Preserve archive navigation when opening files from nested folders.
                """;
            var package = new ReleaseDownload("Helix-99.0.0-windows-x64.exe", new Uri("https://example.test"), 84000000, null);
            settings.AvailableDownloads = [package];
            settings.SelectedDownload = package;
            await Task.Yield();
            window.UpdateLayout();
            var page = window.GetVisualDescendants().OfType<SettingsPage>().Single(p => p.IsEffectivelyVisible);
            var review = page.FindControl<Button>("ReviewUpdateButton")!;
            review.Focus().Must().BeTrue();

            settings.ShowUpdateDialogCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var modal = window.FindControl<UpdateDialog>("UpdateDialogPanel")!;
            var scroll = modal.FindControl<ScrollViewer>("UpdateContentScroll")!;
            var action = modal.FindControl<Button>("DownloadUpdateButton")!;

            modal.IsEffectivelyVisible.Must().BeTrue();
            scroll.Extent.Height.Must().BeGreaterThan(scroll.Viewport.Height);
            action.IsEffectivelyVisible.Must().BeTrue();
            var bottom = action.TranslatePoint(new Point(0, action.Bounds.Height), window)!.Value.Y;
            bottom.Must().BeLessThanOrEqualTo(window.Bounds.Height);
            HeadlessScreenshot.SaveFrame(window, "UpdateLongNotesDark-840-after");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            main.IsUpdateDialogOpen.Must().BeFalse();
            review.IsFocused.Must().BeTrue();
        });
    }

    private sealed class PendingDownloadHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
