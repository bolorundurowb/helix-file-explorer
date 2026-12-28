using HelixExplorer.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

public sealed class AvaloniaUserDialogService(
    IWindowOwnerContext ownerContext,
    IAttentionService? attention = null) : IUserDialogService
{
    public Task<bool?> ChoosePasteFormatAsync(string extension) => RunOnUiAsync(async () =>
    {
        var owner = GetOwnerWindow();
        var dialog = BuildDialog(owner, UiStrings.Get("PasteAsFile"), 440);
        var plainText = CreateButton(UiStrings.Get("PlainTextTxt"), () => dialog.Close(false), primary: true, isDefault: true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = UiStrings.Get("ChooseAFileFormatForTheClipboardText") },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children =
                    {
                        CreateButton(UiStrings.Get("Cancel"), () => dialog.Close(), isCancel: true),
                        CreateButton(UiStrings.Format("SaveAs", extension), () => dialog.Close(true)),
                        plainText
                    }
                }
            }
        };
        dialog.Opened += (_, _) => plainText.Focus();
        using var _ = attention?.BeginIntervention(UiStrings.Get("ChooseAPasteFormatToContinue"));
        return await dialog.ShowDialog<bool?>(owner!);
    });

    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string? confirmLabel = null,
        string? cancelLabel = null,
        bool destructive = false)
        => RunOnUiAsync(() => ShowConfirmAsync(title, message, confirmLabel, cancelLabel, destructive));

    public Task ShowErrorAsync(string title, string message)
        => RunOnUiAsync(async () =>
        {
            await ShowMessageAsync(title, message, UiStrings.Get("OK")).ConfigureAwait(true);
        });

    public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName)
        => RunOnUiAsync(async () =>
        {
            var lines = new List<string>();
            if (result.Succeeded > 0)
                lines.Add(UiStrings.Format("ItemSCompleted", result.Succeeded));
            if (result.Skipped > 0)
                lines.Add(UiStrings.Format("ItemSSkipped", result.Skipped));
            if (result.Failed > 0)
                lines.Add(UiStrings.Format("ItemSFailed", result.Failed));

            foreach (var failure in result.Failures.Take(5))
                lines.Add($"• {Path.GetFileName(failure.Path)}: {failure.Message}");

            if (result.Failures.Count > 5)
                lines.Add(UiStrings.Format("AndMore", result.Failures.Count - 5));

            await ShowMessageAsync(UiStrings.Format("Summary", operationName), string.Join(Environment.NewLine, lines), UiStrings.Get("OK"))
                .ConfigureAwait(true);
        });

    public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
        => RunOnUiAsync(() => ShowConflictAsync(conflict, canApplyToAll));

    public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default)
        => RunOnUiAsync(() => ShowPickFolderIconAsync(cancellationToken));

    public Task<string?> PickFolderAsync(string title, string? initialPath = null, CancellationToken cancellationToken = default)
        => RunOnUiAsync(() => ShowPickFolderAsync(title, initialPath, cancellationToken));

    public Task<string?> PromptTextAsync(
        string title,
        string message,
        string? initialValue = null,
        string? placeholder = null,
        string? confirmLabel = null)
        => RunOnUiAsync(() => ShowPromptTextAsync(title, message, initialValue, placeholder, confirmLabel));

    public Task<string?> PromptPasswordAsync(
        string title,
        string message,
        string? confirmLabel = null,
        CancellationToken cancellationToken = default)
        => RunOnUiAsync(() => ShowPromptPasswordAsync(title, message, confirmLabel, cancellationToken));

    private static async Task RunOnUiAsync(Func<Task> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            await action().ConfigureAwait(true);
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(action).ConfigureAwait(true);
    }

    private static async Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return await action().ConfigureAwait(true);

        return await Dispatcher.UIThread.InvokeAsync(action).ConfigureAwait(true);
    }

    private async Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string? confirmLabel,
        string? cancelLabel,
        bool destructive)
    {
        var owner = GetOwnerWindow();
        var result = new TaskCompletionSource<bool>();
        var dialog = CreateConfirmWindow(title, message, confirmLabel, cancelLabel, destructive, result, owner);
        using var _ = attention?.BeginIntervention(UiStrings.Format("ConfirmationRequired", title));
        await dialog.ShowDialog(owner!).ConfigureAwait(true);
        return await result.Task.ConfigureAwait(true);
    }

    /// <summary>
    /// Builds the confirm dialog without showing it so tests can assert button defaults.
    /// Enter activates <see cref="Button.IsDefault"/> and Escape activates <see cref="Button.IsCancel"/>.
    /// A destructive confirm puts both on Cancel so the keyboard cannot destroy files.
    /// </summary>
    internal Window CreateConfirmWindow(
        string title,
        string message,
        string? confirmLabel,
        string? cancelLabel,
        bool destructive,
        TaskCompletionSource<bool> result,
        Window? owner = null)
    {
        var confirmText = string.IsNullOrWhiteSpace(confirmLabel) ? UiStrings.Get("OK") : confirmLabel;
        var cancelText = string.IsNullOrWhiteSpace(cancelLabel) ? UiStrings.Get("Cancel") : cancelLabel;
        var dialog = BuildDialog(owner, title, 420);

        var cancel = CreateButton(
            cancelText,
            () => { result.TrySetResult(false); dialog.Close(); },
            isDefault: destructive,
            isCancel: true);
        var confirm = CreateButton(
            confirmText,
            () => { result.TrySetResult(true); dialog.Close(); },
            primary: !destructive,
            isDefault: !destructive,
            destructive: destructive);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancel, confirm }
                }
            }
        };

        // Focus the safe action so the first Enter matches IsDefault even if a button takes focus.
        var defaultButton = destructive ? cancel : confirm;
        dialog.Opened += (_, _) => defaultButton.Focus();
        dialog.Closed += (_, _) => result.TrySetResult(false);
        return dialog;
    }

    private async Task ShowMessageAsync(string title, string message, string buttonText)
    {
        var owner = GetOwnerWindow();
        var dialog = BuildDialog(owner, title, 420);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { CreateButton(buttonText, () => dialog.Close(), primary: true) }
                }
            }
        };

        await dialog.ShowDialog(owner!).ConfigureAwait(true);
    }

    private async Task<FileConflictResolution?> ShowConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
    {
        var owner = GetOwnerWindow();
        var result = new TaskCompletionSource<FileConflictResolution?>();
        var dialog = CreateConflictWindow(conflict, canApplyToAll, result, owner);
        // A long copy is often left in the background; the batch is stalled until this is answered.
        using var _ = attention?.BeginIntervention(UiStrings.Format("WaitingOnFileConflict", FileNameOf(conflict.DestinationPath)));
        await dialog.ShowDialog(owner!).ConfigureAwait(true);
        return await result.Task.ConfigureAwait(true);
    }

    internal Window CreateConflictWindow(
        FileConflictInfo conflict,
        bool canApplyToAll,
        TaskCompletionSource<FileConflictResolution?> result,
        Window? owner = null)
    {
        var applyToAll = new CheckBox { Content = UiStrings.Get("ApplyToAll"), IsVisible = canApplyToAll };
        var dialog = BuildDialog(
            owner,
            conflict.IsDirectory ? UiStrings.Get("FolderAlreadyExists") : UiStrings.Get("ReplaceOrSkipFiles"),
            520);

        var destName = FileNameOf(conflict.DestinationPath);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        buttons.Children.Add(CreateButton(
            UiStrings.Get("Cancel"),
            () => { result.TrySetResult(null); dialog.Close(); },
            isCancel: true));
        buttons.Children.Add(CreateButton(UiStrings.Get("Skip"), () => Complete(FileConflictChoice.Skip)));
        var keepBoth = CreateButton(
            UiStrings.Get("KeepBoth"),
            () => Complete(FileConflictChoice.KeepBoth),
            isDefault: true);
        buttons.Children.Add(keepBoth);
        // Merge only makes sense for a folder — combine the two trees, resolving nested conflicts.
        if (conflict.IsDirectory)
            buttons.Children.Add(CreateButton(UiStrings.Get("Merge"), () => Complete(FileConflictChoice.Merge)));
        // Replace stays off the accent style so the destructive choice is not the one that looks primary.
        buttons.Children.Add(CreateButton(UiStrings.Get("Replace"), () => Complete(FileConflictChoice.Replace), destructive: true));

        var message = conflict.IsDirectory
            ? UiStrings.Format("AFolderNamedAlreadyExistsAtTheDestination", destName)
            : UiStrings.Format("AFileOrFolderNamedAlreadyExistsAt", destName);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = FormatConflictSide(UiStrings.Get("Source"), conflict.SourcePath),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.7
                },
                new TextBlock
                {
                    Text = FormatConflictSide(UiStrings.Get("Destination2"), conflict.DestinationPath),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.7
                },
                applyToAll,
                buttons
            }
        };

        dialog.Opened += (_, _) => keepBoth.Focus();
        dialog.Closed += (_, _) => result.TrySetResult(null);
        return dialog;

        void Complete(FileConflictChoice choice)
        {
            result.TrySetResult(new FileConflictResolution(choice, applyToAll.IsChecked == true));
            dialog.Close();
        }
    }

    /// <summary>
    /// Size and last-write time for one side of a conflict. Directories have no single length;
    /// <see cref="FileInfo.Exists"/> is false for them, but <see cref="FileSystemInfo.LastWriteTime"/>
    /// still reads the directory timestamp without walking the tree.
    /// </summary>
    internal static string FormatConflictSide(string heading, string path)
    {
        var name = FileNameOf(path);
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                var size = FileSizeFormatter.FormatBinary(info.Length);
                return UiStrings.Format("Modified", heading, name, Environment.NewLine, size, Environment.NewLine, info.LastWriteTime);
            }

            if (Directory.Exists(path))
            {
                return UiStrings.Format("FolderModified", heading, name, Environment.NewLine, Environment.NewLine, info.LastWriteTime);
            }
        }
        catch (IOException)
        {
            // A locked path must not take down the conflict dialog.
        }
        catch (UnauthorizedAccessException)
        {
            // An unreadable path must not take down the conflict dialog.
        }

        return UiStrings.Format("SizeAndModifiedTimeAreUnavailable", heading, name, Environment.NewLine);
    }

    private static string FileNameOf(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private async Task<string?> ShowPickFolderIconAsync(CancellationToken cancellationToken)
    {
        var owner = GetOwnerWindow();
        if (owner is null)
            return null;

        var storage = owner.StorageProvider;
        if (storage is null)
            return null;

        var options = new FilePickerOpenOptions
        {
            Title = UiStrings.Get("ChooseAFolderIcon"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(UiStrings.Get("Images"))
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.ico", "*.webp"],
                    AppleUniformTypeIdentifiers = ["public.image"],
                    MimeTypes = ["image/*"]
                }
            ]
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (files.Count == 0)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        return files[0].TryGetLocalPath();
    }

    private async Task<string?> ShowPickFolderAsync(string title, string? initialPath, CancellationToken cancellationToken)
    {
        var owner = GetOwnerWindow();
        if (owner is null)
            return null;

        var storage = owner.StorageProvider;
        if (storage is null)
            return null;

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            startFolder = await storage.TryGetFolderFromPathAsync(initialPath).ConfigureAwait(true);

        var options = new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
        };

        var folders = await storage.OpenFolderPickerAsync(options).ConfigureAwait(true);
        if (folders.Count == 0)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        return folders[0].TryGetLocalPath();
    }

    private async Task<string?> ShowPromptTextAsync(
        string title,
        string message,
        string? initialValue,
        string? placeholder,
        string? confirmLabel)
    {
        var owner = GetOwnerWindow();
        if (owner is null)
            return null;

        var dialog = BuildDialog(owner, title, 440);
        var input = new TextBox
        {
            Text = initialValue ?? string.Empty,
            PlaceholderText = placeholder,
        };

        var confirm = CreateButton(
            confirmLabel ?? UiStrings.Get("Save"),
            () => dialog.Close(input.Text?.Trim()),
            primary: true,
            isDefault: true);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                input,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children =
                    {
                        CreateButton(UiStrings.Get("Cancel"), () => dialog.Close(null), isCancel: true),
                        confirm,
                    }
                }
            }
        };

        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        using var _ = attention?.BeginIntervention(title);
        return await dialog.ShowDialog<string?>(owner).ConfigureAwait(true);
    }

    private async Task<string?> ShowPromptPasswordAsync(
        string title,
        string message,
        string? confirmLabel,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return null;

        var owner = GetOwnerWindow();
        if (owner is null)
            return null;

        var dialog = BuildDialog(owner, title, 440);
        var input = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = UiStrings.Get("Password")
        };

        void Confirm()
        {
            var value = input.Text;
            input.Text = string.Empty;
            if (!string.IsNullOrEmpty(value))
                dialog.Close(value);
        }

        void Cancel()
        {
            input.Text = string.Empty;
            dialog.Close(null);
        }

        var okButton = CreateButton(confirmLabel ?? "Unlock", Confirm, primary: true, isDefault: true);
        var cancelButton = CreateButton("Cancel", Cancel, isCancel: true);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap
                },
                input,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelButton, okButton }
                }
            }
        };

        dialog.Opened += (_, _) => input.Focus();
        using var cancelRegistration = cancellationToken.Register(() =>
            Dispatcher.UIThread.Post(Cancel));
        using var _ = attention?.BeginIntervention(title);
        try
        {
            return await dialog.ShowDialog<string?>(owner).ConfigureAwait(true);
        }
        finally
        {
            input.Text = string.Empty;
        }
    }

    private static Window BuildDialog(Window? owner, string title, double width)
    {
        return new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };
    }

    private static Button CreateButton(
        string text,
        Action onClick,
        bool primary = false,
        bool isDefault = false,
        bool isCancel = false,
        bool destructive = false)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 80,
            IsDefault = isDefault,
            IsCancel = isCancel
        };

        button.Classes.Add("action");
        if (primary)
            button.Classes.Add("primary");
        if (destructive)
            button.Classes.Add("danger");

        button.Click += (_, _) => onClick();
        return button;
    }

    private Window? GetOwnerWindow()
        => ownerContext.OwnerWindow ?? GetFallbackMainWindow();

    private static Window? GetFallbackMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;

        return null;
    }
}
