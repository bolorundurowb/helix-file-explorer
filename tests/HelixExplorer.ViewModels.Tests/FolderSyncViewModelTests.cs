using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class FolderSyncViewModelTests(ITestOutputHelper output)
{
    private sealed class InaccessibleChildAccessor(string blockedDir) : ITreeSyncFileAccessor
    {
        private readonly LocalTreeSyncFileAccessor _inner = LocalTreeSyncFileAccessor.Instance;

        public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
        {
            if (string.Equals(directoryPath, blockedDir, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Access denied.");

            return _inner.EnumerateChildren(directoryPath, includeHidden);
        }

        public string? ResolveCanonicalDirectoryPath(string directoryPath)
            => _inner.ResolveCanonicalDirectoryPath(directoryPath);

        public Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
            => _inner.ComputeSha256Async(filePath, cancellationToken);

        public FolderTreeEntrySide? TryStatFile(string filePath)
            => _inner.TryStatFile(filePath);

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
            => _inner.CopyFileAsync(sourcePath, destinationPath, cancellationToken);
    }

    [Fact]
    public void CancelPlan_shouldWriteNothing_andApplyPlanShouldSkipChangedSourceAndRecordHistory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-sync-vm-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var left = Path.Combine(tempRoot, "Left");
        var right = Path.Combine(tempRoot, "Right");
        var blocked = Path.Combine(left, "Private");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(Path.Combine(left, "Reports"));
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(Path.Combine(right, "Reports"));

        var stamp = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        var leftEqualSizeDiff = Path.Combine(left, "Reports", "Budget.csv");
        var rightEqualSizeDiff = Path.Combine(right, "Reports", "Budget.csv");
        File.WriteAllText(leftEqualSizeDiff, "1000");
        File.WriteAllText(rightEqualSizeDiff, "9999");
        File.SetLastWriteTimeUtc(leftEqualSizeDiff, stamp);
        File.SetLastWriteTimeUtc(rightEqualSizeDiff, stamp);

        var leftNew = Path.Combine(left, "Reports", "Summary.md");
        var leftChanged = Path.Combine(left, "Reports", "Mutable.md");
        File.WriteAllText(leftNew, "new report");
        File.WriteAllText(leftChanged, "v1");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var services = HeadlessWindowServices.Create(profileDir);
                services.AddSingleton<ITreeSyncFileAccessor>(new InaccessibleChildAccessor(blocked));
                using var root = services.BuildServiceProvider(validateScopes: true);
                using var scope = root.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                var history = root.GetRequiredService<IFileOperationHistory>();
                vm.InitializeWindow(restoreSession: false);

                try
                {
                    var tab = vm.SelectedTab!;
                    tab.LeftPane.NavigateTo(left);
                    tab.ToggleDualPaneCommand.Execute(null);
                    tab.RightPane!.NavigateTo(right);

                    vm.FolderSync.VerifyContent = true;
                    await vm.OpenFolderSyncAsync();

                    vm.IsFolderSyncOpen.Must().BeTrue();
                    vm.FolderSync.Rows.Any(r => r.Item.Status == FolderTreeEntryStatus.ContentMismatch).Must().BeTrue();
                    vm.FolderSync.Rows.Any(r => r.Item.Status == FolderTreeEntryStatus.Inaccessible).Must().BeTrue();

                    // Cancelling the plan writes nothing.
                    vm.FolderSync.CancelAndCloseCommand.Execute(null);
                    vm.IsFolderSyncOpen.Must().BeFalse();
                    File.Exists(Path.Combine(right, "Reports", "Summary.md")).Must().BeFalse();

                    // Reopen, mutate one source file, and apply.
                    await vm.OpenFolderSyncAsync();
                    File.WriteAllText(leftChanged, "v2 modified after compare");
                    File.SetLastWriteTimeUtc(leftChanged, DateTime.UtcNow.AddMinutes(3));

                    var result = await vm.FolderSync.ApplyPlanAsync();

                    result.CopiedCount.Must().Be(1);
                    result.SourceChangedCount.Must().Be(1);
                    File.Exists(Path.Combine(right, "Reports", "Summary.md")).Must().BeTrue();
                    File.Exists(Path.Combine(right, "Reports", "Mutable.md")).Must().BeFalse();
                    history.CanUndo.Must().BeTrue();
                }
                finally
                {
                    vm.Dispose();
                }

                return true;
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Light, 840)]
    public void FolderSyncView_shouldRenderCleanlyAcrossThemesAndWidths(ThemeMode theme, int width)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-sync-shot-{Guid.NewGuid():N}");
        var left = Path.Combine(tempRoot, "Staging");
        var right = Path.Combine(tempRoot, "Production");
        var blocked = Path.Combine(left, "Secrets");
        Directory.CreateDirectory(Path.Combine(left, "Docs"));
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(Path.Combine(right, "Docs"));

        var stamp = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        var lMatch = Path.Combine(left, "Docs", "Readme.md");
        var rMatch = Path.Combine(right, "Docs", "Readme.md");
        File.WriteAllText(lMatch, "identical");
        File.WriteAllText(rMatch, "identical");
        File.SetLastWriteTimeUtc(lMatch, stamp);
        File.SetLastWriteTimeUtc(rMatch, stamp);

        var lConflict = Path.Combine(left, "Docs", "Config.json");
        var rConflict = Path.Combine(right, "Docs", "Config.json");
        File.WriteAllText(lConflict, "{\"env\":\"stg\"}");
        File.WriteAllText(rConflict, "{\"env\":\"prd\"}");
        File.SetLastWriteTimeUtc(lConflict, stamp);
        File.SetLastWriteTimeUtc(rConflict, stamp);

        File.WriteAllText(Path.Combine(left, "Docs", "ReleaseNotes.md"), "new release notes");
        File.WriteAllText(Path.Combine(right, "LegacyBackup.txt"), "kept untouched");

        try
        {
            var afterPath = HeadlessScreenshot.Capture(
                $"FolderSyncAfter-{theme}-{width}",
                new PixelSize(width, 720),
                theme,
                services =>
                {
                    services.AddSingleton<ITreeSyncFileAccessor>(new InaccessibleChildAccessor(blocked));
                },
                async (window, vm) =>
                {
                    var tab = vm.SelectedTab!;
                    tab.LeftPane.NavigateTo(left);
                    tab.ToggleDualPaneCommand.Execute(null);
                    tab.RightPane!.NavigateTo(right);
                    await tab.CompareFoldersCommand.ExecuteAsync(null);
                    window.UpdateLayout();

                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FolderSyncBefore-{theme}-{width}"));

                    vm.FolderSync.VerifyContent = true;
                    vm.FolderSync.ShowUnchanged = true;
                    await vm.OpenFolderSyncAsync();
                    window.UpdateLayout();

                    var syncPanel = window.FindControl<Views.FolderSyncView>("FolderSyncPanel")!;
                    var applyBtn = syncPanel.FindControl<Button>("ApplyFolderSyncButton")!;
                    applyBtn.IsEffectivelyVisible.Must().BeTrue();
                });

            output.WriteLine(afterPath);
            File.Exists(afterPath).Must().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
