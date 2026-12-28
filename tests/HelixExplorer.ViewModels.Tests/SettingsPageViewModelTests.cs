using System.Net;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SettingsPageViewModelTests
{
    private const string NewRelease = """
        {
          "tag_name":"v99.0.0",
          "html_url":"https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v99.0.0",
          "body":"Release body fallback",
          "assets":[
            {"name":"Helix-99.0.0-windows-x64.exe","size":3,"browser_download_url":"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v99.0.0/Helix-99.0.0-windows-x64.exe"},
            {"name":"Helix-99.0.0-osx-arm64.dmg","size":3,"browser_download_url":"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v99.0.0/Helix-99.0.0-osx-arm64.dmg"}
          ]
        }
        """;

    [Theory]
    [InlineData(UpdateChannel.Stable)]
    [InlineData(UpdateChannel.Preview)]
    public void CheckForUpdates_shouldOfferCompatibleAssets(UpdateChannel channel)
    {
        var payload = channel == UpdateChannel.Preview ? $"[{NewRelease}]" : NewRelease;
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, payload);
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            vm.Main.UpdateChannel = channel;
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            vm.HasUpdate.Must().BeTrue();
            vm.SelectedDownload.Must().NotBeNull();
            vm.AvailableDownloads.Count.Must().Be(1);
            vm.PackageDetails.Must().Be(OperatingSystem.IsMacOS() ? "Disk image · 3 B" : "Installer · 3 B");
            vm.Changelog.Must().Be("Release body fallback");
            vm.UpdateStatus.StartsWith("Update available: v99.0.0", StringComparison.Ordinal).Must().BeTrue();
            vm.DownloadUpdateCommand.CanExecute(null).Must().BeTrue();
        });
    }

    [Fact]
    public void CheckForUpdatesAndShowDialog_shouldOpenTheUpdateDialogue_whenAReleaseIsAvailable()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, NewRelease);
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesAndShowDialogCommand.ExecuteAsync(null);

            vm.Main.IsUpdateDialogOpen.Must().BeTrue();
            vm.Changelog.Must().Be("Release body fallback");
            vm.CloseUpdateDialogCommand.Execute(null);
            vm.Main.IsUpdateDialogOpen.Must().BeFalse();
            vm.ShowUpdateDialogCommand.Execute(null);
            vm.Main.IsUpdateDialogOpen.Must().BeTrue();
        });
    }

    [Fact]
    public void CheckForUpdatesAndShowDialog_shouldKeepTheDialogueClosed_whenUpToDate()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, """{"tag_name":"v0.0.0","html_url":"https://example.test"}""");
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesAndShowDialogCommand.ExecuteAsync(null);

            vm.Main.IsUpdateDialogOpen.Must().BeFalse();
            vm.HasUpdate.Must().BeFalse();
        });
    }

    [Fact]
    public void CloseUpdateDialog_shouldKeepTheDialogueOpen_whenDownloading()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, NewRelease);
        using var download = new HttpClient(new ResponseHandler(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesAndShowDialogCommand.ExecuteAsync(null);
            var active = vm.DownloadUpdateCommand.ExecuteAsync(null);
            vm.CloseUpdateDialogCommand.Execute(null);

            vm.Main.IsUpdateDialogOpen.Must().BeTrue();
            vm.CloseUpdateDialogCommand.CanExecute(null).Must().BeFalse();
            vm.DownloadUpdateCancelCommand.Execute(null);
            await active;
            vm.CloseUpdateDialogCommand.CanExecute(null).Must().BeTrue();
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Could not check for updates (rate limited). Try again later.")]
    [InlineData(HttpStatusCode.TooManyRequests, "Could not check for updates (rate limited). Try again later.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Could not check for updates. Try again later.")]
    public void CheckForUpdates_shouldReportAnHttpFailure(HttpStatusCode statusCode, string expected)
    {
        using var metadata = CreateMetadataClient(statusCode, "");
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            vm.UpdateStatus.Must().Be(expected);
            vm.HasUpdate.Must().BeFalse();
            vm.IsCheckingForUpdates.Must().BeFalse();
        });
    }

    [Theory]
    [InlineData("0.0.0", "You are up to date")]
    [InlineData("99.0.0", "no compatible download found")]
    [InlineData("invalid", "No release information found.")]
    public void CheckForUpdates_shouldExplainWhenNoDownloadIsOffered(string version, string expected)
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, $$"""
            {"tag_name":"v{{version}}","html_url":"https://example.test"}
            """);
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            vm.HasUpdate.Must().BeFalse();
            vm.UpdateStatus.Contains(expected, StringComparison.Ordinal).Must().BeTrue();
        });
    }

    [Fact]
    public void DownloadUpdate_shouldSaveTheSelectedAsset()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, NewRelease);
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, folder) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);
            var path = Path.Combine(folder, vm.SelectedDownload!.Name);

            await vm.DownloadUpdateCommand.ExecuteAsync(null);

            File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3 }).Must().BeTrue();
            vm.DownloadStatus.Must().Be($"Update saved to {path}");
            vm.IsDownloading.Must().BeFalse();
        });
    }

    [Fact]
    public void DownloadUpdate_shouldReportFailure_whenAssetIsUnavailable()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, NewRelease);
        using var download = CreateDownloadClient(HttpStatusCode.NotFound);

        RunWithSettings(metadata, download, async (vm, folder) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            await vm.DownloadUpdateCommand.ExecuteAsync(null);

            vm.DownloadStatus.Must().Be("Could not save the update. Check the destination and try again.");
            Directory.GetFiles(folder).Length.Must().Be(0);
            vm.IsDownloading.Must().BeFalse();
        });
    }

    [Fact]
    public void DownloadUpdate_shouldReportCancellation()
    {
        using var metadata = CreateMetadataClient(HttpStatusCode.OK, NewRelease);
        using var download = new HttpClient(new ResponseHandler(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        RunWithSettings(metadata, download, async (vm, folder) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            var task = vm.DownloadUpdateCommand.ExecuteAsync(null);
            vm.DownloadUpdateCancelCommand.Execute(null);
            await task;

            vm.DownloadStatus.Must().Be("Download cancelled.");
            Directory.GetFiles(folder).Length.Must().Be(0);
            vm.IsDownloading.Must().BeFalse();
        });
    }

    [Theory]
    [InlineData(DistributionKind.Installed, 1, false)]
    [InlineData(DistributionKind.Portable, 1, false)]
    [InlineData(DistributionKind.Unknown, 2, true)]
    public void CheckForUpdates_shouldOfferPackagesForTheDistribution(DistributionKind kind, int count, bool showPicker)
    {
        var asset = new ReleaseDownload("Helix-99.0.0", new Uri("https://example.test"), 3, null);
        var suffixes = DistributionType.PackageSuffixes(System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, DistributionKind.Unknown);
        var assets = suffixes.Select(suffix => new
        {
            name = $"{asset.Name}-{suffix}", size = 3,
            browser_download_url = $"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v99.0.0/{asset.Name}-{suffix}"
        });
        var json = System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v99.0.0", html_url = "https://example.test", assets });
        using var metadata = new HttpClient(new ChangelogHandler(json, HttpStatusCode.OK));
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            vm.AvailableDownloads.Count.Must().Be(count);
            vm.ShowPackagePicker.Must().Be(showPicker);
            (vm.SelectedDownload is null).Must().Be(showPicker);
            vm.Changelog.Must().Be("- User-facing update notes");
        }, kind);
    }

    [Fact]
    public void FormatDownloadDetails_shouldShowProgressSizeAndSpeed()
    {
        var progress = new ReleaseDownloadProgress(1048576, 25, 524288);

        var details = SettingsPageViewModel.FormatDownloadDetails(progress, 4194304);

        details.Must().Be("25% · 1.0 MiB of 4.0 MiB · 512.0 KiB/s");
    }

    [Fact]
    public void CheckForUpdates_shouldUseReleaseBody_whenChangelogIsUnavailable()
    {
        using var metadata = new HttpClient(new ChangelogHandler(NewRelease, HttpStatusCode.NotFound));
        using var download = CreateDownloadClient(HttpStatusCode.OK);

        RunWithSettings(metadata, download, async (vm, _) =>
        {
            await vm.CheckForUpdatesCommand.ExecuteAsync(null);

            vm.Changelog.Must().Be("Release body fallback");
            vm.ReleasePage.Must().Be("https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v99.0.0");
        });
    }

    private sealed class ChangelogHandler(string json, HttpStatusCode changelogStatus) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(request.RequestUri!.Host == "raw.githubusercontent.com" ? changelogStatus : HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.Host == "raw.githubusercontent.com"
                    ? "## [99.0.0](https://example.test)\n- User-facing update notes\n## [98.0.0]\n- Older notes"
                    : json)
            });
    }

    private static HttpClient CreateMetadataClient(HttpStatusCode status, string json)
        => new(new ResponseHandler(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json)
        })));

    private static HttpClient CreateDownloadClient(HttpStatusCode status)
        => new(new ResponseHandler(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent([1, 2, 3])
        })));

    private static void RunWithSettings(HttpClient metadata, HttpClient download,
        Func<SettingsPageViewModel, string, Task> exercise, DistributionKind kind = DistributionKind.Unknown)
    {
        var root = Directory.CreateTempSubdirectory("helix-updates-");
        var destination = Directory.CreateDirectory(Path.Combine(root.FullName, "downloads"));
        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var services = HeadlessWindowServices.Create(root.FullName);
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var main = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                var vm = new SettingsPageViewModel(main, scope.ServiceProvider.GetRequiredService<IMessenger>(),
                    new DownloadDialogs(destination.FullName), destination.FullName, new ReleaseMetadataClient(metadata), download, kind);
                await exercise(vm, destination.FullName);
                return true;
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class ResponseHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(cancellationToken);
    }

    internal sealed class DownloadDialogs(string folder) : IUserDialogService
    {
        public Task<bool?> ChoosePasteFormatAsync(string extension) => Task.FromResult<bool?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null, string? cancelLabel = null, bool destructive = false)
            => Task.FromResult(false);
        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => Task.CompletedTask;
        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
            => Task.FromResult<FileConflictResolution?>(null);
        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title, string? initialPath = null, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(folder);
    }
}
