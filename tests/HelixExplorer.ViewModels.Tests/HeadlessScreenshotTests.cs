using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Windows.FileSystem;
using Avalonia.Threading;
using HelixExplorer.Core.Models;
using HelixExplorer.Views;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class HeadlessScreenshotTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, false, 800, 650)]
    [InlineData(false, true, 800, 650)]
    [InlineData(true, false, 1360, 640)]
    [InlineData(true, true, 1360, 640)]
    public void Capture_shouldRenderTheRequestedWindow(bool split, bool dark, int width, int height)
    {
        var theme = dark ? ThemeMode.Dark : ThemeMode.Light;
        var previous = HeadlessSession.RunOnUiThread(() => Application.Current!.RequestedThemeVariant);
        var name = $"{(split ? "Split" : "Home")}-{theme}";

        var path = HeadlessScreenshot.Capture(name, new PixelSize(width, height), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, SampleLocations>();
            services.AddSingleton<IVolumeProvider, SampleLocations>();
            services.AddSingleton<IFileSystemProvider, SampleLocations>();
        }, split ? ShowSplitAsync : ShowHomeAsync);

        output.WriteLine(path);
        using var bitmap = SKBitmap.Decode(path);
        bitmap.Width.Must().Be(width);
        bitmap.Height.Must().Be(height);
        // Reject flat or empty surfaces without making glyph antialiasing part of the contract.
        bitmap.Pixels.Distinct().Take(64).Count().Must().Be(64);
        (bitmap.GetPixel(10, height / 2).Red < 128).Must().Be(dark);
        HeadlessSession.RunOnUiThread(() => Application.Current!.RequestedThemeVariant).Must().Be(previous);
    }

    [Theory]
    [InlineData(1360)]
    [InlineData(840)]
    public void Capture_shouldRetainBothSelections_whenFocusAndThemeChange(int width)
    {
        var size = new PixelSize(width, 640);

        var path = HeadlessScreenshot.Capture($"FocusDark-{width}", size, ThemeMode.Light, services =>
        {
            services.AddSingleton<IQuickAccessProvider, SampleLocations>();
            services.AddSingleton<IVolumeProvider, SampleLocations>();
            services.AddSingleton<IFileSystemProvider, SampleLocations>();
            services.AddSingleton<IGitProvider, SampleGit>();
        }, async (window, vm, themes) =>
        {
            await ShowSplitAsync(window, vm);
            window.UpdateLayout();
            var tab = vm.SelectedTab!;
            var panes = window.GetVisualDescendants().OfType<PaneView>().Where(p => p.IsEffectivelyVisible).ToArray();
            var left = panes.Single(p => p.DataContext == tab.LeftPane);
            var right = panes.Single(p => p.DataContext == tab.RightPane);
            var brief = tab.LeftPane.Entries.Single(item => item.Name == "Brief.txt");
            var notes = tab.RightPane!.Entries.Single(item => item.Name == "Notes.md");
            await Task.WhenAll(WaitForGitAsync(brief), WaitForGitAsync(notes));
            brief.GitStatus.Must().Be(GitFileStatus.Modified);
            notes.GitStatus.Must().Be(GitFileStatus.AddedOrStaged);
            ClickRow(window, right, notes);
            ClickRow(window, left, brief);
            window.MouseMove(RowPoint(window, left, tab.LeftPane.Entries.Single(item => item.Name == "Artwork")));
            left.Classes.Contains("inactive").Must().BeFalse();
            right.Classes.Contains("inactive").Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FocusLight-{width}"));

            PressF6(window);
            right.IsKeyboardFocusWithin.Must().BeTrue();
            PressF6(window);
            window.FindControl<Border>("StatusBar")!.IsKeyboardFocusWithin.Must().BeTrue();
            PressF6(window);
            window.FindControl<ListBox>("SidebarList")!.IsKeyboardFocusWithin.Must().BeTrue();
            PressF6(window);
            await Task.Yield();
            tab.RightPane.IsEditingPath.Must().BeTrue();
            PressF6(window);
            left.IsKeyboardFocusWithin.Must().BeTrue();
            PressF6(window);
            themes.ApplyTheme(ThemeMode.Dark);
            window.UpdateLayout();

            right.IsKeyboardFocusWithin.Must().BeTrue();
            vm.ActivePane.Must().Be(tab.RightPane);
            left.Classes.Contains("inactive").Must().BeTrue();
            right.Classes.Contains("inactive").Must().BeFalse();
            tab.LeftPane.SelectedEntries.Single().Must().Be(brief);
            tab.RightPane.SelectedEntries.Single().Must().Be(notes);
        });

        output.WriteLine(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void AddSelectionToShelf_shouldKeepUniqueReferencesAcrossPanes(ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"FileShelf-{theme}", new PixelSize(840, 650), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, SampleLocations>();
            services.AddSingleton<IVolumeProvider, SampleLocations>();
            services.AddSingleton<IFileSystemProvider, SampleLocations>();
        }, async (window, vm) =>
        {
            await ShowSplitAsync(window, vm);
            window.UpdateLayout();
            var tab = vm.SelectedTab!;
            var panes = window.GetVisualDescendants().OfType<PaneView>().Where(pane => pane.IsEffectivelyVisible).ToArray();
            var left = panes.Single(pane => pane.DataContext == tab.LeftPane);
            var right = panes.Single(pane => pane.DataContext == tab.RightPane);
            var button = window.FindControl<Button>("FileShelfButton")!;
            button.Flyout!.ShowAt(button);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FileShelfEmpty-{theme}"));
            button.Flyout.Hide();
            ClickRow(window, left, tab.LeftPane.Entries.Single(item => item.Name == "Brief.txt"));
            window.KeyPress(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.S, null);
            window.KeyPress(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.S, null);
            ClickRow(window, right, tab.RightPane!.Entries.Single(item => item.Name == "Notes.md"));
            window.KeyPress(Key.S, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.S, null);

            vm.FileShelf.Items.Count.Must().Be(2);
            vm.FileShelf.Summary.Must().Be("2 items · 4.0 KiB known");
            await vm.FileShelf.RefreshCommand.ExecuteAsync(null);
            vm.FileShelf.Items[0].IsMissing.Must().BeTrue();
            vm.FileShelf.SelectedItem = vm.FileShelf.Items[0];
            vm.FileShelf.RemoveSelectedCommand.Execute(null);
            vm.FileShelf.SelectedItem!.Name.Must().Be("Notes.md");

            button.Focus(NavigationMethod.Tab).Must().BeTrue();
            button.Flyout!.ShowAt(button);
        });

        output.WriteLine(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void OpenWorkspace_shouldRestoreSavedTabsInAFreshWindow(ThemeMode theme)
    {
        var root = Directory.CreateTempSubdirectory("helix-workspaces-");
        try
        {
            var settings = Path.Combine(root.FullName, "settings.json");
            var first = root.CreateSubdirectory("Design");
            var second = root.CreateSubdirectory("Reference");

            void Configure(IServiceCollection services)
            {
                services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(settings));
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }

            new JsonSettingsStore(settings).Save(new AppSettings { AutoCheckForUpdates = false });
            _ = HeadlessScreenshot.Capture("WorkspaceSetup", new PixelSize(840, 650), theme, Configure, async (window, vm) =>
            {
                vm.ActivePane!.NavigateTo(first.FullName);
                vm.SelectedTab!.Label = "Design";
                await vm.ActivePane.RefreshAsync();
                await vm.ShowWorkspacesCommand.ExecuteAsync(null);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"WorkspaceEmpty-{theme}"));
                vm.BeginSaveWorkspaceCommand.Execute(null);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"WorkspaceSave-{theme}"));
                vm.WorkspaceName = "Design review";
                await vm.ApplyWorkspaceEditCommand.ExecuteAsync(null);

                vm.NewTabCommand.Execute(null);
                vm.ActivePane!.NavigateTo(second.FullName);
                vm.SelectedTab!.Label = "Reference";
                await vm.ActivePane.RefreshAsync();
                vm.BeginSaveWorkspaceCommand.Execute(null);
                vm.WorkspaceName = "Release planning";
                await vm.ApplyWorkspaceEditCommand.ExecuteAsync(null);
                vm.BeginRenameWorkspaceCommand.Execute(null);
                vm.WorkspaceName = "Release review";
                await vm.ApplyWorkspaceEditCommand.ExecuteAsync(null);
                vm.ConfirmDeleteWorkspaceCommand.Execute(null);
                vm.CloseWorkspacesCommand.Execute(null);
                vm.CloseWorkspacesCommand.Execute(null);
                vm.OpenSettingsCommand.Execute(null);
                window.UpdateLayout();
                var settingsPage = window.GetVisualDescendants().OfType<SettingsPage>().Single(page => page.IsEffectivelyVisible);
                var startupChoice = settingsPage.FindControl<ComboBox>("StartupChoiceBox")!;
                startupChoice.SelectedIndex = 0;
                vm.StartupSelection.Label.Must().Be("Home");
                startupChoice.SelectedIndex = 1;
                vm.StartupSelection.Label.Must().Be("Last session");
                startupChoice.SelectedItem = vm.StartupChoices.Single(choice => choice.Label == "Workspace: Release review");
                vm.StartupSelection.WorkspaceId.Must().Be(vm.SelectedWorkspace!.Id);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StartupChoice-{theme}"));
            });

            second.Delete();
            var path = HeadlessScreenshot.Capture($"Workspaces-{theme}", new PixelSize(840, 650), theme, Configure, async (window, vm) =>
            {
                await vm.ShowWorkspacesCommand.ExecuteAsync(null);
                vm.Workspaces.Select(item => item.Name).SequenceEqual(new[] { "Design review", "Release review" }).Must().BeTrue();
                vm.SelectedWorkspace = vm.Workspaces.Single(item => item.Name == "Release review");
                new JsonSettingsStore(settings).Load().StartupWorkspaceId.Must().Be(vm.SelectedWorkspace.Id);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"WorkspaceManager-{theme}"));
                vm.OpenWorkspaceCommand.Execute(null);
                vm.Tabs.Count.Must().Be(2);
                vm.SelectedTab!.Label.Must().Be("Reference");
                await vm.ActivePane!.RefreshAsync();
                vm.SelectedWorkspace = vm.Workspaces.Single(item => item.Name == "Design review");
                vm.OpenWorkspaceCommand.Execute(null);
                vm.Tabs.Count.Must().Be(1);
                vm.SelectedTab!.Label.Must().Be("Design");
                Path.TrimEndingDirectorySeparator(vm.ActivePane!.CurrentPath).Must().Be(first.FullName);
            });

            output.WriteLine(path);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void ApplyBatchRename_shouldSwapNamesAndUndoWithoutTouchingOtherFiles(ThemeMode theme)
    {
        var root = Directory.CreateTempSubdirectory("helix-rename-");
        try
        {
            var first = Path.Combine(root.FullName, "AB.txt");
            var second = Path.Combine(root.FullName, "BA.txt");
            var unrelated = Path.Combine(root.FullName, "Other.txt");
            File.WriteAllText(first, "first");
            File.WriteAllText(second, "second");
            File.WriteAllText(unrelated, "unrelated");
            var path = HeadlessScreenshot.Capture($"BatchRenameFinished-{theme}", new PixelSize(840, 650), theme,
                services => services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>(), async (window, vm) =>
                {
                    var pane = vm.ActivePane!;
                    pane.NavigateTo(root.FullName);
                    await pane.RefreshAsync();
                    pane.UpdateSelection(pane.Entries.Where(item => item.FullPath == first || item.FullPath == second).ToArray());

                    window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
                    vm.IsBatchRenameOpen.Must().BeTrue();
                    vm.BatchRule = BatchRenameRule.Regex;
                    vm.BatchPattern = "^(.)(.)$";
                    vm.BatchValue = "same";
                    await vm.PendingBatchPreview;
                    vm.CanApplyBatchPreview.Must().BeFalse();
                    vm.BatchRows.All(row => row.Error == "Duplicate destination").Must().BeTrue();
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"BatchRenameConflict-{theme}"));

                    vm.CloseBatchRenameCommand.Execute(null);
                    File.ReadAllText(first).Must().Be("first");
                    File.ReadAllText(second).Must().Be("second");

                    vm.TryBeginBatchRename().Must().BeTrue();
                    vm.BatchValue = "$2$1";
                    await vm.PendingBatchPreview;
                    vm.CanApplyBatchPreview.Must().BeTrue();
                    vm.BatchRows.Single(row => row.OriginalName == "AB.txt").ProposedName.Must().Be("BA.txt");
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"BatchRename-{theme}"));
                    using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Read))
                        await vm.ApplyBatchRenameCommand.ExecuteAsync(null);
                    File.ReadAllText(first).Must().Be("first");
                    File.ReadAllText(second).Must().Be("second");

                    await vm.ApplyBatchRenameCommand.ExecuteAsync(null);
                    File.ReadAllText(first).Must().Be("second");
                    File.ReadAllText(second).Must().Be("first");
                    await vm.UndoCommand.ExecuteAsync(null);
                    File.ReadAllText(first).Must().Be("first");
                    File.ReadAllText(second).Must().Be("second");
                    File.ReadAllText(unrelated).Must().Be("unrelated");
                });
            output.WriteLine(path);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Space_shouldKeepTheLatestPreview_whenReadsCompleteOutOfOrder(ThemeMode theme)
    {
        var root = Directory.CreateTempSubdirectory("helix-preview-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "A brief.txt"), "Synthetic brief");
            File.WriteAllText(Path.Combine(root.FullName, "B artwork.png"), string.Empty);
            File.WriteAllText(Path.Combine(root.FullName, "C unavailable.bin"), string.Empty);
            var previewSource = new DelayedPreviewSource();
            var path = HeadlessScreenshot.Capture($"PreviewReturned-{theme}", new PixelSize(840, 650), theme, services =>
            {
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
                services.AddSingleton<IFilePreviewSource>(previewSource);
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(root.FullName);
                await pane.RefreshAsync();
                window.UpdateLayout();
                var view = window.GetVisualDescendants().OfType<PaneView>().Single(item => item.IsEffectivelyVisible);
                ClickRow(window, view, pane.Entries.Single(item => item.Name == "A brief.txt"));
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                var preview = window.OwnedWindows.OfType<FilePreviewWindow>().Single();
                var status = preview.FindControl<TextBlock>("PreviewStatus")!;
                status.Text.Must().Be("Loading preview…");
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"PreviewLoading-{theme}"));

                preview.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                previewSource.Image.SetResult(CreatePreviewArtwork());
                var picture = preview.FindControl<Image>("PreviewImage")!;
                await WaitUntilAsync(() => picture.Source is not null);
                var zoomIn = preview.FindControl<Button>("ZoomIn")!;
                var fit = preview.FindControl<Button>("ZoomLevel")!;
                var fittedWidth = picture.Width;
                zoomIn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                picture.Width.Must().BeGreaterThan(fittedWidth);
                fit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                picture.Width.Must().Be(fittedWidth);
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"PreviewImage-{theme}"));
                preview.Width = 460;
                preview.Height = 360;
                preview.UpdateLayout();
                await WaitUntilAsync(() => picture.Width < fittedWidth);
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"PreviewCompact-{theme}"));
                preview.Width = 680;
                preview.Height = 500;
                await WaitUntilAsync(() => preview.ClientSize.Width >= 679);

                previewSource.Text.SetResult("Synthetic brief"u8.ToArray());
                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                status.Text.Must().Be("B artwork.png");
                preview.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                await WaitUntilAsync(() => status.Text == "Preview unavailable");
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"PreviewUnavailable-{theme}"));
                preview.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                preview.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                await WaitUntilAsync(() => status.Text == "A brief.txt");
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"PreviewText-{theme}"));
                preview.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.OwnedWindows.Count().Must().Be(0);
                view.IsKeyboardFocusWithin.Must().BeTrue();
            });
            output.WriteLine(path);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void MoveHere_shouldKeepFailedSourcesOnTheShelfAndUndoMovedFiles(ThemeMode theme)
    {
        var root = Directory.CreateTempSubdirectory("helix-shelf-transfer-");
        try
        {
            var firstFolder = root.CreateSubdirectory("Briefs");
            var secondFolder = root.CreateSubdirectory("Notes");
            var destination = root.CreateSubdirectory("Delivery");
            var first = Path.Combine(firstFolder.FullName, "Summary.txt");
            var second = Path.Combine(secondFolder.FullName, "Summary.txt");
            var missing = Path.Combine(firstFolder.FullName, "Missing.txt");
            File.WriteAllText(first, "brief");
            File.WriteAllText(second, "notes");
            var dialogs = new ShelfDialogs();
            var path = HeadlessScreenshot.Capture($"ShelfUndo-{theme}", new PixelSize(840, 650), theme, services =>
            {
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
                services.AddSingleton<IUserDialogService>(dialogs);
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(destination.FullName);
                await pane.RefreshAsync();
                vm.FileShelf.AddReference(first, "Summary.txt", false);
                vm.FileShelf.AddReference(second, "Summary.txt", false);
                vm.FileShelf.AddReference(missing, "Missing.txt", false);

                var statusFlyout = window.FindControl<StatusCentreFlyout>("StatusCentreOverlay")!;
                statusFlyout.Transitions = null;
                if (statusFlyout.RenderTransform is Avalonia.Media.TranslateTransform slide)
                    slide.Transitions = null;
                await vm.FileShelf.MoveHereCommand.ExecuteAsync(pane);
                dialogs.Result!.Failed.Must().Be(1);
                dialogs.Result.Succeeded.Must().Be(2);
                destination.EnumerateFiles().Select(file => File.ReadAllText(file.FullName)).Order().SequenceEqual(new[] { "brief", "notes" }).Must().BeTrue();
                vm.FileShelf.Items.Single().Path.Must().Be(missing);
                vm.OperationReporter.Completed.First().Failed.Must().BeTrue();
                vm.IsStatusCentreOpen.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"ShelfPartialTransfer-{theme}"));
                vm.CloseStatusCentreCommand.Execute(null);

                await vm.UndoCommand.ExecuteAsync(null);
                File.ReadAllText(first).Must().Be("brief");
                File.ReadAllText(second).Must().Be("notes");
                destination.EnumerateFiles().Any().Must().BeFalse();

                await vm.RedoCommand.ExecuteAsync(null);
                destination.EnumerateFiles().Count().Must().Be(2);
                await vm.UndoCommand.ExecuteAsync(null);
                File.ReadAllText(second).Must().Be("notes");

                File.WriteAllText(missing, "restored");
                await vm.FileShelf.MoveHereCommand.ExecuteAsync(pane);
                File.ReadAllText(Path.Combine(destination.FullName, "Missing.txt")).Must().Be("restored");
                vm.FileShelf.Items.Count.Must().Be(0);
            });
            output.WriteLine(path);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class ShelfDialogs : IUserDialogService
    {
        public FileOperationResult? Result { get; private set; }

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task<bool?> ChoosePasteFormatAsync(string extension) => throw new NotSupportedException();
        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null,
            string? cancelLabel = null, bool destructive = false) => throw new NotSupportedException();

        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName)
        {
            Result = result;
            return Task.CompletedTask;
        }

        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
            => Task.FromResult<FileConflictResolution?>(new(FileConflictChoice.KeepBoth, false));

        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private static byte[] CreatePreviewArtwork()
    {
        using var bitmap = new SKBitmap(720, 480);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 480),
            [SKColor.Parse("#355477"), SKColor.Parse("#DEAA91")], null, SKShaderTileMode.Clamp);
        paint.Shader = sky;
        canvas.DrawRect(0, 0, 720, 480, paint);
        paint.Shader = null;
        paint.Color = SKColor.Parse("#F4D1A5");
        canvas.DrawCircle(528, 149, 52, paint);
        using var ridge = SKPath.ParseSvgPathData("M0 385 L112 264 182 300 313 173 416 282 484 247 617 363 720 306 V480 H0 Z");
        paint.Color = SKColor.Parse("#344C62");
        canvas.DrawPath(ridge, paint);
        using var foreground = SKPath.ParseSvgPathData("M0 385 L105 347 225 383 334 350 461 412 603 380 720 415 V480 H0 Z");
        paint.Color = SKColor.Parse("#152A39");
        canvas.DrawPath(foreground, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private sealed class DelayedPreviewSource : IFilePreviewSource
    {
        public TaskCompletionSource<byte[]?> Text { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte[]?> Image { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
            => Path.GetExtension(path) switch
            {
                ".txt" => Text.Task,
                ".png" => Image.Task,
                _ => Task.FromResult<byte[]?>(null),
            };
    }

    private static async Task WaitForGitAsync(EntryItemViewModel item)
    {
        if (item.GitStatus != GitFileStatus.None)
            return;

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EntryItemViewModel.GitStatus))
                ready.TrySetResult();
        }

        item.PropertyChanged += OnChanged;
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            item.PropertyChanged -= OnChanged;
        }
    }

    private static void PressF6(Window window)
        => window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);

    private static void ClickRow(Window window, PaneView pane, EntryItemViewModel item)
    {
        var point = RowPoint(window, pane, item);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static Point RowPoint(Window window, PaneView pane, EntryItemViewModel item)
    {
        var row = pane.GetVisualDescendants().OfType<DataGridRow>().Single(r => r.IsEffectivelyVisible && r.DataContext == item);
        return row.TranslatePoint(new Point(45, row.Bounds.Height / 2), window)!.Value;
    }

    private static Task ShowHomeAsync(Window window, MainWindowViewModel vm)
    {
        vm.ActivePane!.IsHome.Must().BeTrue();
        window.UpdateLayout();
        var card = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("homeCard"));
        card.Focus(NavigationMethod.Tab).Must().BeTrue();
        card.IsKeyboardFocusWithin.Must().BeTrue();
        return Task.CompletedTask;
    }

    private static async Task ShowSplitAsync(Window window, MainWindowViewModel vm)
    {
        var tab = vm.SelectedTab!;
        tab.LeftPane.NavigateTo(@"C:\Studio\Projects");
        window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
        tab.IsDualPane.Must().BeTrue();
        tab.RightPane!.NavigateTo(@"C:\Studio\Archive");
        await tab.LeftPane.RefreshAsync();
        await tab.RightPane.RefreshAsync();
        tab.LeftPane.Entries.Any(item => item.Name == "Brief.txt").Must().BeTrue();
        tab.RightPane.Entries.Any(item => item.Name == "Notes.md").Must().BeTrue();
    }

    private sealed class SampleGit : IGitProvider
    {
        public bool IsInsideRepository(string path) => true;

        public ValueTask<GitStatusSnapshot> GetStatusAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new GitStatusSnapshot(new GitStatus("main", 1, 1, 0, false), @"C:\Studio",
                new Dictionary<string, GitFileStatus>
                {
                    ["Projects/Brief.txt"] = GitFileStatus.Modified,
                    ["Archive/Notes.md"] = GitFileStatus.AddedOrStaged
                }));

        public ValueTask<IReadOnlyList<string>> ListBranchesAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<string>>(["main"]);

        public ValueTask<bool> CheckoutBranchAsync(string path, string branch, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    internal sealed class SampleLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
                 (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads"),
                 (KnownFolderKind.Pictures, GetPath(KnownFolderKind.Pictures), "Pictures")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = Path.TrimEndingDirectorySeparator(path).EndsWith("Projects", StringComparison.OrdinalIgnoreCase)
                ? ["Artwork", "Brief.txt", "Schedule.csv"]
                : ["Invoices", "Receipts", "Notes.md"];
            return ValueTask.FromResult(new DirectoryListing(path, names.Select(name =>
                new FileSystemEntry(Path.Combine(path, name), name, !Path.HasExtension(name), 2048,
                    new DateTime(2026, 1, 12, 10, 30, 0, DateTimeKind.Utc), Path.GetExtension(name))).ToArray()));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }
}
