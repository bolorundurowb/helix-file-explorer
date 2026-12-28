using Avalonia.Controls;
using System.Net;
using Avalonia;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.Views;

namespace HelixExplorer.ViewModels.Tests;

public sealed class UpdateDownloadScreenshotTests
{
    [Fact]
    public void CaptureUpdateSettings()
    {
        HeadlessScreenshot.Capture("UpdateInstalled-1200-after", new PixelSize(1200, 900), ThemeMode.Light, _ => { }, async (window, main) =>
        {
            using var metadata = new HttpClient();
            using var download = new HttpClient(new PendingDownloadHandler());
            main.OpenSettingsCommand.Execute(null);
            await Task.Yield();
            var page = window.GetVisualDescendants().OfType<SettingsPage>().Single(p => p.IsEffectivelyVisible);
            var installer = new ReleaseDownload("Helix-99.0.0-windows-x64.exe", new Uri("https://example.test"), 84000000, null);
            var portable = new ReleaseDownload("Helix-99.0.0-windows-x64-portable.zip", new Uri("https://example.test"), 92000000, null);
            SettingsPageViewModel ShowDistribution(DistributionKind kind, IReadOnlyList<ReleaseDownload> packages, ReleaseDownload? selected)
            {
                var settings = new SettingsPageViewModel(main, new WeakReferenceMessenger(),
                    new SettingsPageViewModelTests.DownloadDialogs(Path.GetTempPath()), null, new ReleaseMetadataClient(metadata), download, kind);
                settings.SelectSection(settings.Sections.Last());
                settings.UpdateStatus = $"Update available: v99.0.0 (current: v{settings.AppVersion.Split('+')[0]})";
                settings.ReleasePage = "https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v99.0.0";
                settings.Changelog = "Added\n\n- Read release notes, package size and download speed in About settings.\n- Download the package matching your distribution.";
                settings.AvailableDownloads = packages;
                settings.SelectedDownload = selected;
                page.DataContext = settings;
                return settings;
            }

            var unknown = ShowDistribution(DistributionKind.Unknown, [installer, portable], null);
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, "UpdateUnknown-1200-after");
            var picker = page.GetVisualDescendants().OfType<ComboBox>().Single(c => ReferenceEquals(c.ItemsSource, unknown.AvailableDownloads));
            picker.IsDropDownOpen = true;
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, "UpdateChoices-1200-after");
            picker.IsDropDownOpen = false;

            var portableSettings = ShowDistribution(DistributionKind.Portable, [portable], portable);
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, "UpdatePortable-1200-after");
            var task = portableSettings.DownloadUpdateCommand.ExecuteAsync(null);
            portableSettings.DownloadProgress = 42;
            portableSettings.DownloadDetails = SettingsPageViewModel.FormatDownloadDetails(new ReleaseDownloadProgress(38640000, 42, 5200000), portable.Size);
            await Task.Yield();
            HeadlessScreenshot.SaveFrame(window, "UpdateProgress-1200-after");
            portableSettings.DownloadUpdateCancelCommand.Execute(null);
            await task;

            ShowDistribution(DistributionKind.Installed, [installer], installer);
            await Task.Yield();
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
