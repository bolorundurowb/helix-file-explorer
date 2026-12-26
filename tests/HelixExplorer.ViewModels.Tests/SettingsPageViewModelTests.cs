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
            vm.UpdateStatus.StartsWith("Update available: v99.0.0", StringComparison.Ordinal).Must().BeTrue();
            vm.DownloadUpdateCommand.CanExecute(null).Must().BeTrue();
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
        Func<SettingsPageViewModel, string, Task> exercise)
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
                    new DownloadDialogs(destination.FullName), destination.FullName, new ReleaseMetadataClient(metadata), download);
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

    private sealed class DownloadDialogs(string folder) : IUserDialogService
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
