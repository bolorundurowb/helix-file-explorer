using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class DuplicateFilesViewTests(ITestOutputHelper output) : IDisposable
{
    private static readonly DateTime Stamp = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Directory.CreateTempSubdirectory("helix-duplicate-view-").FullName;
    private readonly DeletingFileOperations _operations = new();
    private readonly AnsweringDialogs _dialogs = new();
    private readonly FakeStorage _storage = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Scan_shouldShowConfirmedMatchesWithNothingSelected()
    {
        Write("Photos/holiday.jpg", "identical", ageInDays: 9);
        Write("Backup/holiday copy.jpg", "identical");
        Write("Photos/other.jpg", "different");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);

            vm.DuplicateFiles.Rows.OfType<DuplicateLocationRow>().Count().Must().Be(2);
            vm.DuplicateFiles.Rows.OfType<DuplicateLocationRow>().Any(row => row.IsSelected).Must().BeFalse();
            Find<Button>(view, "RemoveDuplicatesButton").IsEffectivelyEnabled.Must().BeFalse();
            Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length.Must().Be(3);
        });
    }

    [Fact]
    public void Space_shouldSelectAFile_butNeverTheLastCopy()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);
            var rows = vm.DuplicateFiles.Rows.OfType<DuplicateLocationRow>().ToList();
            await FocusFirstRowAsync(view);

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Space, PhysicalKey.Space);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Space, PhysicalKey.Space);

            rows[0].IsSelected.Must().BeTrue();
            rows[1].IsSelected.Must().BeFalse();
            rows[1].IsKept.Must().BeTrue();
        });
    }

    [Fact]
    public void Cancel_shouldStopTheScan_andLeaveFilesAlone()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");
        var files = new WaitingFiles();

        Run(async (window, vm, view) =>
        {
            Find<Button>(view, "ScanDuplicatesButton").Focus();
            Press(window, Key.Enter, PhysicalKey.Enter);
            await files.Reading.Task;
            await SettleAsync();
            var cancel = Find<Button>(view, "CancelDuplicatesButton");
            Save(window, "DuplicateScanning");
            cancel.IsFocused.Must().BeTrue();
            vm.DuplicateFiles.ProgressText.Must().Contain("0 of 2 files");

            Press(window, Key.Enter, PhysicalKey.Enter);
            await vm.DuplicateFiles.ScanCommand.ExecutionTask!;
            await SettleAsync();

            vm.DuplicateFiles.IsBusy.Must().BeFalse();
            vm.DuplicateFiles.HasRows.Must().BeFalse();
            vm.DuplicateFiles.Message.Must().Contain("Scan cancelled");
            Find<Button>(view, "ScanDuplicatesButton").IsFocused.Must().BeTrue();
            Directory.GetFiles(_root).Length.Must().Be(2);
        }, services => services.AddSingleton<ITreeSyncFileAccessor>(files));
    }

    [Fact]
    public void RemoveSelected_shouldRecycleExtraCopies_andKeepTheOldest()
    {
        var oldest = Write("a.txt", "identical", ageInDays: 9);
        var extra = Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);

            await SelectExtrasAndRemoveAsync(window, vm, view);

            File.Exists(oldest).Must().BeTrue();
            _operations.Recycled.Must().BeEquivalentTo([extra]);
            _dialogs.WasDestructive.Must().BeTrue();
            vm.DuplicateFiles.HasGroups.Must().BeFalse();
            vm.DuplicateFiles.Feedback.Must().Contain("Moved 1 file");
        });
    }

    [Fact]
    public void RemoveSelected_shouldMoveNothing_whenTheConfirmationIsCancelled()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");
        _dialogs.Answer = false;

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);

            await SelectExtrasAndRemoveAsync(window, vm, view);

            _operations.Recycled.Count.Must().Be(0);
            vm.DuplicateFiles.HasGroups.Must().BeTrue();
        });
    }

    [Fact]
    public void RemoveSelected_shouldLeaveAFileInPlace_whenItChangedAfterTheScan()
    {
        Write("a.txt", "identical", ageInDays: 9);
        var extra = Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);
            File.WriteAllText(extra, "rewritten");

            await SelectExtrasAndRemoveAsync(window, vm, view);

            _operations.Recycled.Count.Must().Be(0);
            vm.DuplicateFiles.Feedback.Must().Contain("1 file left in place because the contents");
        });
    }

    [Fact]
    public void RemoveSelected_shouldLeaveAFileInPlace_whenTheRecycleBinIsNotAvailable()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");
        _operations.HasRecycleBin = false;

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);

            await SelectExtrasAndRemoveAsync(window, vm, view);

            _operations.Recycled.Count.Must().Be(0);
            vm.DuplicateFiles.HasGroups.Must().BeTrue();
            vm.DuplicateFiles.Feedback.Must().Contain("is not available there");
        });
    }

    [Fact]
    public void Escape_shouldCloseAndRestoreFocus_andKeepTheResults()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            vm.DuplicateFiles.CloseCommand.Execute(null);
            window.Width = 800;
            window.Measure(new Size(800, 760));
            window.Arrange(new Rect(0, 0, 800, 760));
            await SettleAsync();
            var invoker = window.FindControl<Button>("MoreCommands")!;
            invoker.Focus();
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleAsync();
            var menuItem = ((MenuFlyout)invoker.Flyout!).Items.OfType<MenuItem>()
                .Single(item => item.Command == vm.ShowDuplicateFilesCommand);
            menuItem.Focus();
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleAsync();
            vm.IsDuplicateFilesOpen.Must().BeTrue();
            await ScanAsync(window, view);

            Press(window, Key.Escape, PhysicalKey.Escape);
            await SettleAsync();

            vm.IsDuplicateFilesOpen.Must().BeFalse();
            invoker.IsFocused.Must().BeTrue();
            vm.ShowDuplicateFilesCommand.Execute(null);
            vm.DuplicateFiles.HasGroups.Must().BeTrue();
        });
    }

    [Fact]
    public void FolderMenu_shouldOpenTheOverlayForThatFolder()
        => Run(async (window, vm, view) =>
        {
            vm.DuplicateFiles.CloseCommand.Execute(null);
            await SettleAsync();
            var pane = window.GetVisualDescendants().OfType<PaneView>().First(item => item.IsEffectivelyVisible);
            var surface = (Control)pane.Content!;
            surface.RaiseEvent(new ContextRequestedEventArgs());
            var item = surface.ContextMenu!.Items.OfType<MenuItem>()
                .Single(entry => Equals(entry.Header, "Find duplicate files…"));
            item.IsVisible.Must().BeTrue();

            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            vm.IsDuplicateFilesOpen.Must().BeTrue();
            PathUtilities.PathsEqual(vm.DuplicateFiles.Roots.Single(), _root).Must().BeTrue();
            surface.ContextMenu!.Close();
        });

    [Fact]
    public void WindowShortcut_shouldNotRun_whenTheOverlayIsOpen()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);
            await FocusFirstRowAsync(view);
            var tabs = vm.Tabs.Count;
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

            window.KeyPress(Key.T, modifier, PhysicalKey.T, "t");
            var tabsWhileOpen = vm.Tabs.Count;
            vm.DuplicateFiles.CloseCommand.Execute(null);
            await SettleAsync();
            window.KeyPress(Key.T, modifier, PhysicalKey.T, "t");

            tabsWhileOpen.Must().Be(tabs);
            vm.Tabs.Count.Must().Be(tabs + 1);
        });
    }

    [Fact]
    public void Enter_shouldOpenTheFolderInANewTab()
    {
        Write("a.txt", "identical");
        Write("b.txt", "identical");

        Run(async (window, vm, view) =>
        {
            await ScanAsync(window, view);
            var tabs = vm.Tabs.Count;
            await FocusFirstRowAsync(view);

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Enter, PhysicalKey.Enter);

            vm.Tabs.Count.Must().Be(tabs + 1);
            PathUtilities.PathsEqual(vm.SelectedTab!.LeftPane.CurrentPath, _root).Must().BeTrue();
            vm.IsDuplicateFilesOpen.Must().BeFalse();
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, 100)]
    [InlineData(ThemeMode.Dark, 1200, 100)]
    [InlineData(ThemeMode.Light, 800, 100)]
    [InlineData(ThemeMode.Dark, 800, 150)]
    public void View_shouldKeepActionsVisible_acrossThemesWidthsAndScales(ThemeMode theme, int width, int scale)
    {
        CreateSampleLibrary();
        var suffix = $"{theme}-{width}-{scale}";

        var path = HeadlessScreenshot.Capture(
            $"DuplicateSelected-{suffix}",
            new PixelSize(width, 760),
            theme,
            ConfigureServices,
            async (window, vm, themes) =>
            {
                themes.ApplyLayout(LayoutDensity.Default, scale);
                vm.SelectedTab!.LeftPane.NavigateTo(_root);
                await SettleAsync();
                Save(window, $"DuplicateBefore-{suffix}");
                vm.ShowDuplicateFilesCommand.Execute(null);
                await SettleAsync();
                Save(window, $"DuplicateStart-{suffix}");
                var view = window.FindControl<DuplicateFilesView>("DuplicateFilesPanel")!;

                await ScanAsync(window, view);
                Save(window, $"DuplicateResults-{suffix}");
                vm.DuplicateFiles.ToggleIssuesCommand.Execute(null);
                Save(window, $"DuplicateIssues-{suffix}");
                vm.DuplicateFiles.ToggleIssuesCommand.Execute(null);
                vm.DuplicateFiles.SelectExtrasCommand.Execute(null);
                await FocusFirstRowAsync(view);
                Press(window, Key.Down, PhysicalKey.ArrowDown);
                window.UpdateLayout();

                foreach (var name in new[] { "RemoveDuplicatesButton", "SelectExtraCopiesButton", "ScanDuplicatesButton" })
                    IsInsideWindow(Find<Button>(view, name), window).Must().BeTrue();
            });

        output.WriteLine(path);
    }

    private void CreateSampleLibrary()
    {
        var video = new string('v', 4_800_000);
        Write("Videos/Lagos trip.mp4", video, ageInDays: 40);
        Write("Backup/Lagos trip (1).mp4", video, ageInDays: 12);
        Write("Phone/VID_20261114_0932.mp4", video, ageInDays: 3);
        var report = new string('r', 1_200_000);
        _storage.Link(
            Write("Documents/Annual report.pdf", report, ageInDays: 30),
            Write("Documents/Shared/Annual report.pdf", report, ageInDays: 30));
        Write("Downloads/Annual report with a very long descriptive name that needs shortening on compact windows and wide ones too.pdf",
            report, ageInDays: 2);
        _storage.OnlineOnly = Write("Backup/Archive.zip", new string('z', 5000));
        Write("Downloads/Archive.zip", new string('z', 5000));
    }

    private void Save(Window window, string name) => output.WriteLine(HeadlessScreenshot.SaveFrame(window, name));

    private void Run(Func<MainWindow, MainWindowViewModel, DuplicateFilesView, Task> test,
        Action<IServiceCollection>? configure = null)
        => HeadlessSession.RunOnUiThread(async () =>
        {
            var profile = Directory.CreateTempSubdirectory("helix-duplicate-profile-");
            var services = HeadlessWindowServices.Create(profile.FullName);
            ConfigureServices(services);
            configure?.Invoke(services);
            using (var provider = services.BuildServiceProvider(validateScopes: true))
            using (var scope = provider.CreateScope())
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
                try
                {
                    window.Show();
                    vm.SelectedTab!.LeftPane.NavigateTo(_root);
                    vm.ShowDuplicateFilesCommand.Execute(null);
                    await SettleAsync();
                    await test(window, vm, window.FindControl<DuplicateFilesView>("DuplicateFilesPanel")!);
                }
                finally
                {
                    window.Close();
                }
            }

            profile.Delete(recursive: true);
            return true;
        });

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IFileOperationService>(_operations);
        services.AddSingleton<IUserDialogService>(_dialogs);
        services.AddSingleton<IFileStorageInfoProvider>(_storage);
    }

    private static async Task ScanAsync(Window window, DuplicateFilesView view)
    {
        var vm = (DuplicateFilesViewModel)view.DataContext!;
        Find<Button>(view, "ScanDuplicatesButton").Focus();
        Press(window, Key.Enter, PhysicalKey.Enter);
        await vm.ScanCommand.ExecutionTask!;
        await SettleAsync();
    }

    private static async Task SelectExtrasAndRemoveAsync(Window window, MainWindowViewModel vm, DuplicateFilesView view)
    {
        foreach (var name in new[] { "SelectExtraCopiesButton", "RemoveDuplicatesButton" })
        {
            Find<Button>(view, name).Focus();
            Press(window, Key.Enter, PhysicalKey.Enter);
        }

        await vm.DuplicateFiles.RemoveSelectedCommand.ExecutionTask!;
        await SettleAsync();
    }

    private static async Task FocusFirstRowAsync(DuplicateFilesView view)
    {
        var list = Find<ListBox>(view, "DuplicateList");
        list.SelectedIndex = 0;
        await SettleAsync();
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
    }

    private static T Find<T>(DuplicateFilesView view, string name) where T : Control => view.FindControl<T>(name)!;

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private static async Task SettleAsync()
        => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static bool IsInsideWindow(Control control, Window window)
    {
        var bounds = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
        return bounds.Width > 0 && new Rect(window.ClientSize).Contains(bounds);
    }

    private sealed class FakeStorage : IFileStorageInfoProvider
    {
        private string[] _linked = [];

        public string? OnlineOnly { get; set; }

        public void Link(params string[] paths) => _linked = paths;

        public FileStorageInfo? GetStorageInfo(string filePath)
            => _linked.Contains(filePath)
                ? new FileStorageInfo(1, 1, (uint)_linked.Length, IsOnlineOnly: false)
                : new FileStorageInfo(2, (UInt128)(uint)filePath.GetHashCode(), 1, filePath == OnlineOnly);
    }

    /// <summary>Never finishes reading, so a test can act while a scan is running.</summary>
    private sealed class WaitingFiles : ITreeSyncFileAccessor
    {
        private readonly LocalTreeSyncFileAccessor _inner = LocalTreeSyncFileAccessor.Instance;

        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
            => _inner.EnumerateChildren(directoryPath, includeHidden);

        public string? ResolveCanonicalDirectoryPath(string directoryPath)
            => _inner.ResolveCanonicalDirectoryPath(directoryPath);

        public async Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
        {
            Reading.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }

        public FolderTreeEntrySide? TryStatFile(string filePath) => _inner.TryStatFile(filePath);

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class DeletingFileOperations : IFileOperationService
    {
        public List<string> Recycled { get; } = [];
        public bool HasRecycleBin { get; set; } = true;

        public ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default)
            => ValueTask.FromResult(HasRecycleBin);

        public ValueTask<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool permanently,
            IProgress<FileOperationProgress>? progress = null, CancellationToken ct = default, IFileOperationControl? control = null)
        {
            permanently.Must().BeFalse();
            foreach (var path in paths)
                File.Delete(path);
            Recycled.AddRange(paths);
            return ValueTask.FromResult(new FileOperationResult(paths.Count, 0, 0, []));
        }

        public ValueTask<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destination,
            IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null,
            CancellationToken ct = default, IFileOperationControl? control = null) => throw new NotSupportedException();

        public ValueTask<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destination,
            IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null,
            CancellationToken ct = default, IFileOperationControl? control = null) => throw new NotSupportedException();

        public ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<string> CreateFileAsync(string parentPath, ClipboardContent content,
            Func<string, Task<bool?>> chooseFormat, CancellationToken ct = default) => throw new NotSupportedException();

        public ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class AnsweringDialogs : IUserDialogService
    {
        public bool Answer { get; set; } = true;
        public bool WasDestructive { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null,
            string? cancelLabel = null, bool destructive = false)
        {
            WasDestructive = destructive;
            return Task.FromResult(Answer);
        }

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => Task.CompletedTask;
        public Task<bool?> ChoosePasteFormatAsync(string extension) => throw new NotSupportedException();
        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
            => throw new NotSupportedException();
        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private string Write(string relativePath, string contents, int ageInDays = 1)
    {
        var path = Path.GetFullPath(Path.Combine(_root, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        File.SetLastWriteTimeUtc(path, Stamp.AddDays(-ageInDays));
        return path;
    }
}
