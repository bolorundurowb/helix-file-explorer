using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed record ArchiveFormatChoice(ArchiveFormatInfo Info)
{
    public string Label => Info.DisplayName;

    public bool IsAvailable => Info.CanCreate;

    public string? Limitation => Info.CreationLimitation;
}

public sealed record ArchiveLevelChoice(ArchiveCompressionLevel Level)
{
    public string Label => Level switch
    {
        ArchiveCompressionLevel.Store => UiStrings.ArchiveCompressionNone,
        ArchiveCompressionLevel.Fastest => UiStrings.ArchiveCompressionFastest,
        ArchiveCompressionLevel.Smallest => UiStrings.ArchiveCompressionSmallest,
        _ => UiStrings.ArchiveCompressionBalanced,
    };
}

/// <summary>
/// Collects the options for a new archive, then creates it through Status Centre so browsing can continue.
/// </summary>
public sealed partial class ArchiveCreationViewModel : ObservableObject
{
    private readonly IArchiveProvider _archives;
    private readonly IFileSystemProvider _fileSystem;
    private readonly IUserDialogService _dialogs;
    private readonly FileOperationReporter _reporter;
    private readonly IFileOperationHistory _history;
    private readonly ILogger _logger;
    private readonly Action _closeRequested;

    private ArchiveCompressionLevel _preferredLevel = ArchiveCompressionLevel.Balanced;
    private IReadOnlyList<string> _sources = [];
    private Func<Task> _refreshAsync = () => Task.CompletedTask;

    public ArchiveCreationViewModel(
        IArchiveProvider archives,
        IFileSystemProvider fileSystem,
        IUserDialogService dialogs,
        FileOperationReporter reporter,
        IFileOperationHistory history,
        ILogger logger,
        Action closeRequested)
    {
        _archives = archives;
        _fileSystem = fileSystem;
        _dialogs = dialogs;
        _reporter = reporter;
        _history = history;
        _logger = logger;
        _closeRequested = closeRequested;
        Formats = [.. archives.Formats.Select(format => new ArchiveFormatChoice(format))];
        SelectDefaults();
    }

    internal Task PendingCreation { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<ArchiveFormatChoice> Formats { get; }

    [ObservableProperty]
    private string _sourceSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _directory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    [NotifyPropertyChangedFor(nameof(Extension))]
    [NotifyPropertyChangedFor(nameof(CanChooseLevel))]
    [NotifyPropertyChangedFor(nameof(LevelLimitation))]
    [NotifyPropertyChangedFor(nameof(CanVerify))]
    [NotifyPropertyChangedFor(nameof(VerificationLimitation))]
    [NotifyPropertyChangedFor(nameof(ShouldVerify))]
    private ArchiveFormatChoice? _selectedFormat;

    [ObservableProperty]
    private IReadOnlyList<ArchiveLevelChoice> _levels = [];

    [ObservableProperty]
    private ArchiveLevelChoice? _selectedLevel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldVerify))]
    private bool _verifyAfterCreation = true;

    [ObservableProperty]
    private string _error = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplaceTitle))]
    private bool _isConfirmingReplacement;

    public string Extension => SelectedFormat?.Info.Extension ?? string.Empty;

    public string FileName => TrimExtension(Name) + Extension;

    public bool CanChooseLevel => SelectedFormat?.Info.CanChooseLevel == true;

    public string? LevelLimitation => SelectedFormat?.Info.LevelLimitation;

    public bool CanVerify => SelectedFormat?.Info.CanVerify == true;

    public string? VerificationLimitation => SelectedFormat?.Info.VerificationLimitation;

    /// <summary>
    /// The visible tick. It clears for formats without checksums but keeps the user's choice for the others.
    /// </summary>
    public bool ShouldVerify
    {
        get => VerifyAfterCreation && CanVerify;
        set => VerifyAfterCreation = value;
    }

    public string ReplaceTitle => UiStrings.ArchiveReplaceTitle(FileName);

    partial void OnNameChanged(string value) => ResetFeedback();

    partial void OnDirectoryChanged(string value) => ResetFeedback();

    partial void OnSelectedFormatChanged(ArchiveFormatChoice? value)
    {
        ResetFeedback();
        // A bound list can select one of the new levels by itself while they are being replaced.
        var preferred = _preferredLevel;
        Levels = value is null ? [] : [.. value.Info.Levels.Select(item => new ArchiveLevelChoice(item))];
        SelectedLevel = Levels.FirstOrDefault(item => item.Level == preferred)
            ?? Levels.FirstOrDefault(item => item.Level == ArchiveCompressionLevel.Balanced)
            ?? Levels.FirstOrDefault();
    }

    // A format with one fixed level says nothing about what the user wants from the others.
    partial void OnSelectedLevelChanged(ArchiveLevelChoice? value)
    {
        if (value is not null && CanChooseLevel)
            _preferredLevel = value.Level;
    }

    public async Task PrepareAsync(IReadOnlyList<string> sources, string directory, Func<Task> refreshAsync)
    {
        _sources = sources;
        _refreshAsync = refreshAsync;
        SelectDefaults();
        Directory = directory;
        SourceSummary = sources.Count == 1
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0]))
            : UiStrings.Format("Items", sources.Count);
        Name = await Task.Run(() => SuggestName(sources, directory, Extension)).ConfigureAwait(true);
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (IsConfirmingReplacement)
            IsConfirmingReplacement = false;
        else
            _closeRequested();
    }

    [RelayCommand]
    private async Task ChooseDirectoryAsync()
    {
        if (await _dialogs.PickFolderAsync(UiStrings.ArchiveChooseDestination, Directory).ConfigureAwait(true) is { Length: > 0 } folder)
            Directory = folder;
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (await BuildRequestAsync().ConfigureAwait(true) is not { } request)
            return;

        _closeRequested();
        PendingCreation = RunAsync(request, SourceSummary, _refreshAsync);
        FireAndForgetSafe.Run(PendingCreation, _logger, "create archive");
    }

    private async Task<ArchiveCreationRequest?> BuildRequestAsync()
    {
        var name = TrimExtension(Name).Trim();
        var fileName = name + Extension;
        var destination = Path.Combine(Directory, fileName);
        Error = Validate(name, fileName, destination);
        if (Error.Length > 0 || SelectedFormat is not { IsAvailable: true } format || SelectedLevel is not { } level)
            return null;

        if (!IsConfirmingReplacement)
        {
            var (isFolder, isFile) = await Task.Run(() => (System.IO.Directory.Exists(destination), File.Exists(destination))).ConfigureAwait(true);
            if (isFolder)
                Error = UiStrings.ArchiveNameIsFolder;
            IsConfirmingReplacement = isFile;
            if (isFolder || isFile)
                return null;
        }

        return new ArchiveCreationRequest(_sources, destination, format.Info.Format, level.Level, ShouldVerify, IsConfirmingReplacement);
    }

    private string Validate(string name, string fileName, string destination)
    {
        if (name.Length == 0)
            return UiStrings.ArchiveNameRequired;
        if (!_fileSystem.IsValidFileName(fileName))
            return UiStrings.ArchiveNameInvalid;
        if (_reporter.HasActive)
            return UiStrings.ArchiveOperationBusy;
        return _sources.Any(source => PathUtilities.PathsEqual(source, destination)) ? UiStrings.ArchiveNameIsSource : string.Empty;
    }

    private async Task RunAsync(ArchiveCreationRequest request, string sourceSummary, Func<Task> refreshAsync)
    {
        var fileName = Path.GetFileName(request.DestinationPath);
        _reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.CreatingNamedArchive(fileName), sourceSummary, request.DestinationPath);
        var progress = new Progress<ArchiveOperationProgress>(value => ReportProgress(value, fileName));
        try
        {
            var result = await _archives.CreateArchiveAsync(request, progress, _reporter, _reporter.CancellationToken).ConfigureAwait(true);

            // Undo removes the new archive. That would not bring back one it replaced, so it is not offered.
            if (!result.ReplacedExisting)
            {
                _history.Push(new FileOperationBatch(
                    UndoableOperationKind.Compress,
                    UiStrings.UndoCompressDescription(fileName),
                    [new FileOperationChange(Path.GetDirectoryName(request.DestinationPath)!, request.DestinationPath)])
                {
                    Sources = request.SourcePaths,
                    Archive = request,
                });
            }

            _reporter.Complete(
                FileOperationKind.Copy,
                result.FileCount,
                UiStrings.CreatedNamedArchive(fileName, result.FileCount, FileSizeFormatter.FormatBinary(result.ArchiveBytes), result.Integrity is not null),
                request.DestinationPath,
                canUndo: !result.ReplacedExisting);
        }
        catch (OperationCanceledException)
        {
            _reporter.Cancelled(UiStrings.CreateNamedArchiveCancelled(fileName));
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not create the archive");
            List<string> details = [ex is ArchiveVerificationException ? UiStrings.ArchiveFailedVerification : FileSystemErrorMessages.DescribeFileOperation(ex)];
            if (request.ReplaceExisting)
                details.Add(UiStrings.ExistingArchiveUnchanged);
            _reporter.Fail(UiStrings.CreateNamedArchiveFailed(fileName), details, request.DestinationPath);
            return;
        }

        await refreshAsync().ConfigureAwait(true);
    }

    private void ReportProgress(ArchiveOperationProgress value, string fileName)
    {
        if (!_reporter.HasActive || _reporter.IsCancelling)
            return;

        // Verification reads the archive again from the start. Byte counts for it would move the bar
        // backwards, so the second pass is shown without a percentage.
        var isVerifying = value.Phase == ArchiveOperationPhase.Verifying;
        if (isVerifying)
            _reporter.ActiveTitle = UiStrings.VerifyingNamedArchive(fileName);
        _reporter.Report(new FileOperationProgress(0, 0, value.CurrentPath, FileOperationKind.Copy,
            isVerifying ? -1 : value.ProcessedBytes,
            isVerifying ? -1 : value.TotalBytes));
    }

    private void SelectDefaults()
    {
        SelectedFormat = null;
        _preferredLevel = ArchiveCompressionLevel.Balanced;
        SelectedFormat = Formats.FirstOrDefault(format => format.IsAvailable);
        VerifyAfterCreation = true;
        ResetFeedback();
    }

    private void ResetFeedback()
    {
        Error = string.Empty;
        IsConfirmingReplacement = false;
    }

    private string TrimExtension(string name)
        => Extension.Length > 0 && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : name;

    private static string SuggestName(IReadOnlyList<string> sources, string directory, string extension)
    {
        var name = UiStrings.ArchiveDefaultName;
        if (sources.Count == 1)
        {
            var source = Path.TrimEndingDirectorySeparator(sources[0]);
            name = File.Exists(source) ? Path.GetFileNameWithoutExtension(source) : Path.GetFileName(source);
        }

        var unique = PaneFileOperationCoordinator.GetUniquePath(Path.Combine(directory, name + extension));
        return Path.GetFileName(unique)[..^extension.Length];
    }
}