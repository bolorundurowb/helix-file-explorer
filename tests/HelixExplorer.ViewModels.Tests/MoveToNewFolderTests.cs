using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.Windows.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class MoveToNewFolderTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(800, ThemeMode.Dark)]
    [InlineData(1360, ThemeMode.Light)]
    public void ConfirmMoveToNewFolder_shouldPreserveOriginalsAndUndoOnlyMovedItems(int width, ThemeMode theme)
    {
        var workspace = Directory.CreateTempSubdirectory("helix-organise-");
        try
        {
            var report = new MoveDialogs();
            var brief = Path.Combine(workspace.FullName, "Brief.txt");
            var budget = Path.Combine(workspace.FullName, "Budget.csv");
            var existing = workspace.CreateSubdirectory("Existing");
            var folder = Path.Combine(workspace.FullName, "Project files");
            File.WriteAllText(brief, "brief");
            File.WriteAllText(budget, "budget");

            var screenshot = HeadlessScreenshot.Capture($"MoveFolderRecovery-{width}", new PixelSize(width, 650), theme,
                services =>
                {
                    services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
                    services.AddSingleton<IUserDialogService>(report);
                }, async (window, vm) =>
                {
                    var pane = vm.SelectedTab!.ActivePane;
                    pane.NavigateTo(workspace.FullName);
                    await pane.RefreshAsync(showLoading: false);
                    pane.UpdateSelection(pane.Entries.Where(entry => !entry.IsDirectory).ToArray());

                    pane.BeginMoveToNewFolderCommand.Execute(null);
                    window.UpdateLayout();
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    var editor = FindEditor(window);
                    editor.IsFocused.Must().BeTrue();
                    editor.Text = "Cancelled";
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

                    pane.MoveFolderEditor.Must().BeNull();
                    Directory.Exists(Path.Combine(workspace.FullName, "Cancelled")).Must().BeFalse();
                    File.Exists(brief).Must().BeTrue();
                    File.Exists(budget).Must().BeTrue();

                    pane.BeginMoveToNewFolderCommand.Execute(null);
                    window.UpdateLayout();
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    editor = FindEditor(window);
                    editor.Text = existing.Name;
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"MoveFolderNaming-{width}"));
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    await pane.ConfirmMoveToNewFolderCommand.ExecutionTask!;

                    pane.MoveFolderError.Must().Be("An item with that name already exists.");
                    existing.EnumerateFileSystemInfos().Any().Must().BeFalse();
                    File.Exists(brief).Must().BeTrue();
                    File.Exists(budget).Must().BeTrue();
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"MoveFolderConflict-{width}"));

                    FindEditor(window).Text = "Project files";
                    using (File.Open(budget, FileMode.Open, FileAccess.Read, FileShare.Read))
                        await pane.ConfirmMoveToNewFolderCommand.ExecuteAsync(null);

                    report.Title.Must().Be("Moved 1 of 2 items");
                    report.Message!.Contains("Moved:" + Environment.NewLine + "Brief.txt").Must().BeTrue();
                    report.Message.Contains("Could not move:" + Environment.NewLine + "Budget.csv").Must().BeTrue();
                    pane.SelectedEntry!.Name.Must().Be("Project files");
                    File.Exists(budget).Must().BeTrue();
                    File.Exists(brief).Must().BeFalse();
                    File.ReadAllText(Path.Combine(folder, "Brief.txt")).Must().Be("brief");

                    var unrelated = Path.Combine(folder, "Added later.txt");
                    File.WriteAllText(unrelated, "keep");
                    await vm.UndoCommand.ExecuteAsync(null);

                    File.ReadAllText(brief).Must().Be("brief");
                    File.ReadAllText(budget).Must().Be("budget");
                    File.ReadAllText(unrelated).Must().Be("keep");
                    File.Exists(Path.Combine(folder, "Brief.txt")).Must().BeFalse();
                });

            output.WriteLine(screenshot);
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static TextBox FindEditor(Window window)
        => window.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "MoveFolderNameBox");

    private sealed class MoveDialogs : IUserDialogService
    {
        public string? Title { get; private set; }
        public string? Message { get; private set; }

        public Task ShowErrorAsync(string title, string message)
        {
            Title = title;
            Message = message;
            return Task.CompletedTask;
        }

        public Task<bool?> ChoosePasteFormatAsync(string extension) => throw new NotSupportedException();
        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null,
            string? cancelLabel = null, bool destructive = false) => throw new NotSupportedException();
        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => throw new NotSupportedException();
        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
            => throw new NotSupportedException();
        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
