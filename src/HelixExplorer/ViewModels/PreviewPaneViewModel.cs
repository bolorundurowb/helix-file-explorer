using HelixExplorer.Localization;
using HelixExplorer.Core.FileSystem;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Storage;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;

namespace HelixExplorer.ViewModels;

public sealed partial class PreviewPaneViewModel : ObservableObject, IDisposable
{
    public const double DefaultWidth = 300;
    public const double MinWidth = 200;
    public const double MaxWidth = 560;

    public const double DefaultHeight = 220;
    public const double MinHeight = 140;
    public const double MaxHeight = 420;

    private readonly AvaloniaFilePreviewProvider _previewProvider;
    private readonly IUiThreadDispatcher _uiDispatcher;
    private readonly Action<string> _openFile;
    private readonly Action<Action<AppSettings>> _scheduleSave;
    private readonly IStorageEntrySource _storageEntries;
    private readonly Action<string> _analyzeStorage;
    private readonly CancellationTokenScope _loadScope = new();

    private FilePreview? _currentPreview;
    private int _loadGeneration;
    private string? _loadedPath;
    private PaneViewModel? _lastPane;
    private SizeDisplayMode _sizeDisplay = SizeDisplayMode.Binary;
    private bool _suppressPersistence;
    private bool _disposed;

    internal Task PendingLoad { get; private set; } = Task.CompletedTask;

    public PreviewPaneViewModel(
        AvaloniaFilePreviewProvider previewProvider,
        IUiThreadDispatcher uiDispatcher,
        Action<string> openFile,
        Action<Action<AppSettings>> scheduleSave,
        AppSettings settings,
        IStorageEntrySource storageEntries,
        Action<string> analyzeStorage)
    {
        _previewProvider = previewProvider;
        _uiDispatcher = uiDispatcher;
        _openFile = openFile;
        _scheduleSave = scheduleSave;
        _storageEntries = storageEntries;
        _analyzeStorage = analyzeStorage;

        _suppressPersistence = true;
        _isOpen = settings.IsPreviewPaneOpen;
        _placement = settings.PreviewPanePlacement;
        _paneWidth = Math.Clamp(settings.PreviewPaneWidth, MinWidth, MaxWidth);
        _paneHeight = Math.Clamp(settings.PreviewPaneHeight, MinHeight, MaxHeight);
        _suppressPersistence = false;
    }

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightPlacement))]
    [NotifyPropertyChangedFor(nameof(IsBottomPlacement))]
    private PreviewPanePlacement _placement = PreviewPanePlacement.Right;

    [ObservableProperty]
    private double _paneWidth = DefaultWidth;

    [ObservableProperty]
    private double _paneHeight = DefaultHeight;

    [ObservableProperty]
    private bool _isEmptyState = true;

    [ObservableProperty]
    private bool _isMultipleState;

    [ObservableProperty]
    private bool _isSingleState;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasMedia;

    [ObservableProperty]
    private MediaPreviewViewModel? _mediaPreview;

    [ObservableProperty]
    private bool _hasImage;

    [ObservableProperty]
    private bool _hasText;

    [ObservableProperty]
    private bool _hasRichDocument;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewCardHeight))]
    private bool _hasArchive;

    [ObservableProperty]
    private ArchivePreviewViewModel? _archivePreview;

    public double PreviewCardHeight => HasArchive ? 420 : 240;

    [ObservableProperty]
    private bool _hasPdf;

    [ObservableProperty]
    private PdfPreviewViewModel? _pdf;

    [ObservableProperty]
    private bool _isUnavailable;

    [RelayCommand]
    private void OpenFile()
    {
        if (_loadedPath is { } path && IsUnavailable)
            _openFile(path);
    }

    [ObservableProperty]
    private bool _hasImageMetadata;

    [ObservableProperty]
    private bool _hasFontMetadata;

    [ObservableProperty]
    private string _heading = UiStrings.Get("NoItemSelected");

    [ObservableProperty]
    private string _subheading = string.Empty;

    [ObservableProperty]
    private string _summaryDetail = UiStrings.Get("SelectAFileOrFolderToInspectIts2");

    [ObservableProperty]
    private string _itemType = string.Empty;

    [ObservableProperty]
    private string _itemSize = string.Empty;

    /// <summary>The size calculation for a selected folder. Null for files and folders that cannot be scanned.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderSize))]
    private StorageScanViewModel? _folderSize;

    public bool HasFolderSize => FolderSize is not null;

    [RelayCommand]
    private void AnalyzeStorage()
    {
        if (FolderSize is { } folderSize)
            _analyzeStorage(folderSize.Path);
    }

    [ObservableProperty]
    private string _itemModified = string.Empty;

    [ObservableProperty]
    private string _itemLocation = string.Empty;

    [ObservableProperty]
    private string _imageDimensions = string.Empty;

    [ObservableProperty]
    private string _imageFormat = string.Empty;

    [ObservableProperty]
    private string _fontSummary = string.Empty;

    [ObservableProperty]
    private string _statusNote = string.Empty;

    [ObservableProperty]
    private Bitmap? _previewImage;

    [ObservableProperty]
    private string? _previewText;

    [ObservableProperty]
    private StructuredPreviewDocument? _previewDocument;

    public bool IsRightPlacement => Placement == PreviewPanePlacement.Right;

    public bool IsBottomPlacement => Placement == PreviewPanePlacement.Bottom;

    partial void OnIsOpenChanged(bool value)
    {
        if (!_suppressPersistence)
            _scheduleSave(s => s.IsPreviewPaneOpen = value);

        if (!value)
        {
            CancelAndClearPreview();
            return;
        }

        RefreshFromLastPane();
    }

    partial void OnPlacementChanged(PreviewPanePlacement value)
    {
        if (!_suppressPersistence)
            _scheduleSave(s => s.PreviewPanePlacement = value);
    }

    partial void OnPaneWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, MinWidth, MaxWidth);
        if (Math.Abs(clamped - value) > 0.01)
        {
            PaneWidth = clamped;
            return;
        }

        if (!_suppressPersistence)
            _scheduleSave(s => s.PreviewPaneWidth = clamped);
    }

    partial void OnPaneHeightChanged(double value)
    {
        var clamped = Math.Clamp(value, MinHeight, MaxHeight);
        if (Math.Abs(clamped - value) > 0.01)
        {
            PaneHeight = clamped;
            return;
        }

        if (!_suppressPersistence)
            _scheduleSave(s => s.PreviewPaneHeight = clamped);
    }

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void SetPlacement(PreviewPanePlacement placement) => Placement = placement;

    [RelayCommand]
    private void TogglePlacement()
        => Placement = Placement == PreviewPanePlacement.Right
            ? PreviewPanePlacement.Bottom
            : PreviewPanePlacement.Right;

    public void UpdateFromPane(PaneViewModel? pane, SizeDisplayMode sizeDisplay)
    {
        if (_disposed)
            return;

        _lastPane = pane;
        _sizeDisplay = sizeDisplay;

        if (!IsOpen)
        {
            CancelAndClearPreview();
            return;
        }

        RefreshFromLastPane();
    }

    public void Detach()
    {
        CancelAndClearPreview();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelAndClearPreview();
        _loadScope.Dispose();
    }

    private void RefreshFromLastPane()
    {
        var pane = _lastPane;
        if (pane is null || pane.IsHome)
        {
            ApplyEmptyState(pane);
            return;
        }

        var selected = pane.SelectedEntries;
        if (selected.Count == 0)
        {
            ApplyEmptyState(pane);
            return;
        }

        if (selected.Count > 1)
        {
            ApplyMultipleState(pane, selected);
            return;
        }

        ApplySingleState(pane, selected[0]);
    }

    private void ApplyEmptyState(PaneViewModel? pane)
    {
        CancelAndClearPreview();

        IsEmptyState = true;
        IsMultipleState = false;
        IsSingleState = false;
        IsLoading = false;
        IsUnavailable = false;

        if (pane is null || pane.IsHome)
        {
            Heading = UiStrings.Get("NoItemSelected");
            Subheading = UiStrings.Get("PreviewPane");
            SummaryDetail = UiStrings.Get("OpenAFolderAndSelectAFileOr");
            ItemLocation = string.Empty;
            return;
        }

        var folderName = Path.GetFileName(pane.CurrentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(folderName))
            folderName = pane.CurrentPath;

        var total = pane.Entries.Count;
        Heading = folderName;
        Subheading = total == 1 ? UiStrings.Get("1ItemInFolder") : UiStrings.Format("ItemsInFolder", total);
        SummaryDetail = UiStrings.Get("SelectAFileOrFolderToInspectIts");
        ItemLocation = pane.CurrentPath;
    }

    private void ApplyMultipleState(PaneViewModel pane, IReadOnlyList<EntryItemViewModel> selected)
    {
        CancelAndClearPreview();

        IsEmptyState = false;
        IsMultipleState = true;
        IsSingleState = false;
        IsLoading = false;
        IsUnavailable = false;

        var folderCount = 0;
        var fileCount = 0;
        long totalBytes = 0;
        foreach (var item in selected)
        {
            if (item.IsDirectory)
                folderCount++;
            else
            {
                fileCount++;
                totalBytes += Math.Max(0, item.SizeBytes);
            }
        }

        Heading = UiStrings.Format("ItemsSelected", selected.Count);

        var parts = new List<string>(3);
        if (fileCount > 0)
            parts.Add(fileCount == 1 ? UiStrings.Get("1File") : UiStrings.Format("Files", fileCount));
        if (folderCount > 0)
            parts.Add(folderCount == 1 ? UiStrings.Get("1Folder") : UiStrings.Format("Folders", folderCount));
        if (fileCount > 0)
            parts.Add(FileSizeFormatter.Format(totalBytes, _sizeDisplay, isDirectory: false));

        Subheading = string.Join(" · ", parts);
        SummaryDetail = UiStrings.Get("SelectASingleFileToViewItsContent");
        ItemLocation = pane.CurrentPath;
    }

    private void ApplySingleState(PaneViewModel pane, EntryItemViewModel item)
    {
        IsEmptyState = false;
        IsMultipleState = false;
        IsSingleState = true;

        Heading = item.DisplayName;
        ItemType = string.IsNullOrWhiteSpace(item.TypeLabel)
            ? (item.IsDirectory ? UiStrings.Get("Folder") : UiStrings.Get("File"))
            : item.TypeLabel;
        ItemSize = item.IsDirectory
            ? "—"
            : FileSizeFormatter.Format(item.SizeBytes, _sizeDisplay, isDirectory: false);
        var modified = PanePresentation.FormatModifiedTooltip(
            item.ModifiedUtc, TimeZoneInfo.Local, CultureInfo.CurrentCulture);
        ItemModified = string.IsNullOrEmpty(modified) ? "—" : modified;
        ItemLocation = Path.GetDirectoryName(item.FullPath) ?? pane.CurrentPath;
        Subheading = item.IsDirectory ? ItemType : $"{ItemType} · {ItemSize}";
        UpdateFolderSize(pane.StorageTarget is { } target && PathUtilities.PathsEqual(target, item.FullPath) ? target : null);

        if (PathUtilities.PathsEqual(_loadedPath, item.FullPath)
            && (HasImage || HasMedia || HasArchive || HasPdf || HasText || IsLoading || IsUnavailable))
        {
            return;
        }

        BeginLoadPreview(item.FullPath, item.IsDirectory);
    }

    // Selecting a folder only offers the calculation. A listing refresh keeps a result that is already shown.
    private void UpdateFolderSize(string? path)
    {
        if (FolderSize is { } current && PathUtilities.PathsEqual(current.Path, path))
        {
            current.SizeDisplay = _sizeDisplay;
            return;
        }

        FolderSize?.Dispose();
        FolderSize = path is null ? null : new StorageScanViewModel(_storageEntries, path, _sizeDisplay);
    }

    private void BeginLoadPreview(string path, bool isDirectory)
    {
        var token = _loadScope.Renew();
        var generation = ++_loadGeneration;
        _loadedPath = path;

        DisposeCurrentPreview();
        IsLoading = true;
        HasMedia = false;
        HasImage = false;
        HasText = false;
        HasRichDocument = false;
        HasPdf = false;
        IsUnavailable = false;
        HasImageMetadata = false;
        HasFontMetadata = false;
        ImageDimensions = string.Empty;
        ImageFormat = string.Empty;
        FontSummary = string.Empty;
        StatusNote = UiStrings.Get("LoadingPreview");

        var task = LoadAndPublishAsync(path, generation, token, isDirectory);
        PendingLoad = task;
        _previewProvider.Run(task);
    }

    private async Task LoadAndPublishAsync(string path, int generation, CancellationToken cancellationToken, bool isDirectory)
    {
        FilePreview? preview = null;
        try
        {
            preview = await _previewProvider.LoadAsync(path, cancellationToken, isDirectory).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed || !IsOpen || generation != _loadGeneration || cancellationToken.IsCancellationRequested)
            {
                preview?.Dispose();
                return;
            }

            IsLoading = false;

            if (preview is null)
            {
                IsUnavailable = true;
                StatusNote = isDirectory ? UiStrings.Get("FolderSelected") : UiStrings.Get("PreviewIsNotAvailableForThisFile");
                return;
            }

            PublishPreview(path, preview);
        }).ConfigureAwait(false);
    }

    private void PublishPreview(string path, FilePreview preview)
    {
        _currentPreview = preview;
        if (preview.Archive is { } archive)
        {
            archive.SetOpenArchiveAction(() => _openFile(path));
            ArchivePreview = archive;
            HasArchive = true;
        }
        else if (preview.UnavailableReason is { } unavailable)
        {
            IsUnavailable = true;
            StatusNote = unavailable;
        }
        else if (preview.Pdf is { } pdf)
        {
            Pdf = pdf;
            HasPdf = true;
        }
        else if (preview.Media is { } media)
        {
            media.SetOpenFile(() => _openFile(path));
            MediaPreview = media;
            HasMedia = true;
        }
        else if (preview.Image is not null)
        {
            PublishImage(preview);
        }
        else
        {
            PublishText(preview);
        }
    }

    private void PublishText(FilePreview preview)
    {
        PreviewDocument = preview.Document;
        PreviewText = preview.Text;
        HasRichDocument = preview.Document is not null;
        HasText = HasRichDocument || preview.Text is not null;
        if (!HasText)
        {
            IsUnavailable = true;
            StatusNote = UiStrings.Get("PreviewIsNotAvailableForThisFile");
        }
    }

    private void PublishImage(FilePreview preview)
    {
        PreviewImage = preview.Image;
        HasImage = true;
        if (preview.ImageWidth is > 0 && preview.ImageHeight is > 0)
        {
            ImageDimensions = UiStrings.Format("Px2", preview.ImageWidth.Value, preview.ImageHeight.Value);
            ImageFormat = preview.ImageFormat ?? string.Empty;
            HasImageMetadata = true;
        }
        else if (!string.IsNullOrWhiteSpace(preview.FontSummary))
        {
            FontSummary = preview.FontSummary;
            HasFontMetadata = true;
        }
    }

    private void CancelAndClearPreview()
    {
        _loadScope.Cancel();
        _loadGeneration++;
        _loadedPath = null;
        UpdateFolderSize(null);
        DisposeCurrentPreview();
        IsLoading = false;
        HasMedia = false;
        HasImage = false;
        HasText = false;
        HasRichDocument = false;
        HasPdf = false;
        IsUnavailable = false;
        HasImageMetadata = false;
        HasFontMetadata = false;
        ImageDimensions = string.Empty;
        ImageFormat = string.Empty;
        FontSummary = string.Empty;
        StatusNote = string.Empty;
    }

    private void DisposeCurrentPreview()
    {
        ArchivePreview = null;
        HasArchive = false;
        MediaPreview = null;
        PreviewImage = null;
        PreviewText = null;
        PreviewDocument = null;
        Pdf = null;
        _currentPreview?.Dispose();
        _currentPreview = null;
    }
}
