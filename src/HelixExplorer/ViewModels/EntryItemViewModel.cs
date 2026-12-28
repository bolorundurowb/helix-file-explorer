using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;
using Avalonia.Media.Imaging;

namespace HelixExplorer.ViewModels;

public sealed partial class EntryItemViewModel : ObservableObject
{
    private FileSystemEntry _entry;
    private bool _showFileExtensions = true;

    public EntryItemViewModel(
        FileSystemEntry entry,
        bool showFileExtensions = true,
        GitFileStatus gitStatus = GitFileStatus.None)
    {
        _entry = entry;
        _showFileExtensions = showFileExtensions;
        GitStatus = gitStatus;
    }

    public FileSystemEntry Entry => _entry;

    public string FullPath => _entry.FullPath;

    public EntryItemViewModel IconAppearance => this;

    internal void NotifyFolderColorChanged()
    {
        OnPropertyChanged(nameof(FullPath));
        OnPropertyChanged(nameof(IconAppearance));
    }

    public string Name => _entry.Name;
    public string DisplayName => EntryDisplayName.Format(_entry, _showFileExtensions);

    public string DisplayStem
    {
        get
        {
            var display = DisplayName;
            var ext = DisplayExtension;
            return ext.Length > 0 ? display[..^ext.Length] : display;
        }
    }

    public string DisplayExtension
    {
        get
        {
            if (_entry.IsDirectory || !_showFileExtensions || string.IsNullOrEmpty(_entry.Extension))
                return string.Empty;

            var display = DisplayName;
            return display.Length > _entry.Extension.Length &&
                   display.EndsWith(_entry.Extension, StringComparison.OrdinalIgnoreCase)
                ? display[^_entry.Extension.Length..]
                : string.Empty;
        }
    }
    public string HoverText
    {
        get
        {
            var text = DisplayName;
            var size = FileSizeFormatter.Format(SizeBytes, SizeDisplayMode.Binary, IsDirectory);
            if (size.Length > 0)
                text += $"\n{UiStrings.FileHoverSize(size)}";

            var modified = PanePresentation.FormatModifiedTooltip(
                ModifiedUtc, TimeZoneInfo.Local, CultureInfo.CurrentCulture);
            if (modified.Length > 0)
                text += $"\n{UiStrings.FileHoverModified(modified)}";

            return text;
        }
    }
    public bool IsDirectory => _entry.IsDirectory;
    public long SizeBytes => _entry.SizeBytes;
    public DateTime ModifiedUtc => _entry.ModifiedUtc;
    public string Extension => _entry.Extension;
    public string TypeLabel => _entry.TypeLabel;
    public string? OriginalPath => _entry.OriginalPath;
    public DateTime? DeletedAtUtc => _entry.DeletedAtUtc;

    internal void UpdateEntry(FileSystemEntry entry, bool showFileExtensions, GitFileStatus gitStatus)
    {
        var entryChanged = !_entry.Equals(entry);
        _entry = entry;

        if (_showFileExtensions != showFileExtensions)
            SetShowFileExtensions(showFileExtensions);

        if (GitStatus != gitStatus)
            GitStatus = gitStatus;

        if (!entryChanged)
            return;

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DisplayStem));
        OnPropertyChanged(nameof(DisplayExtension));
        OnPropertyChanged(nameof(HoverText));
        OnPropertyChanged(nameof(IsDirectory));
        OnPropertyChanged(nameof(SizeBytes));
        OnPropertyChanged(nameof(ModifiedUtc));
        OnPropertyChanged(nameof(Extension));
        OnPropertyChanged(nameof(TypeLabel));
        OnPropertyChanged(nameof(OriginalPath));
        OnPropertyChanged(nameof(DeletedAtUtc));
        OnPropertyChanged(nameof(FullPath));
        OnPropertyChanged(nameof(IconAppearance));
    }

    internal void SetShowFileExtensions(bool showFileExtensions)
    {
        if (_showFileExtensions == showFileExtensions)
            return;

        _showFileExtensions = showFileExtensions;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DisplayStem));
        OnPropertyChanged(nameof(DisplayExtension));
        OnPropertyChanged(nameof(HoverText));
    }

    [ObservableProperty]
    private GitFileStatus _gitStatus;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isCut;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparisonStatus))]
    [NotifyPropertyChangedFor(nameof(ComparisonBadgeLabel))]
    [NotifyPropertyChangedFor(nameof(ComparisonBadgeToolTip))]
    private FolderComparisonStatus _comparisonStatus;

    public bool HasComparisonStatus => ComparisonStatus != FolderComparisonStatus.None;

    public string ComparisonBadgeLabel => FolderMetadataComparer.FormatLabel(ComparisonStatus);

    public string ComparisonBadgeToolTip => FolderMetadataComparer.FormatTooltip(ComparisonStatus);

    private SearchMatchContext? _searchContext;

    public string MatchHighlightBefore { get; private set; } = string.Empty;

    public string MatchHighlightText { get; private set; } = string.Empty;

    public string MatchHighlightAfter { get; private set; } = string.Empty;

    public bool HasNameHighlight => !string.IsNullOrEmpty(MatchHighlightText);

    public string MatchSnippet => _searchContext?.FormattedSnippet ?? string.Empty;

    public bool HasMatchSnippet => !string.IsNullOrEmpty(MatchSnippet);

    public string ContainingFolderDisplay => _searchContext?.ParentDirectory ?? string.Empty;

    public bool HasContainingFolderDisplay => !string.IsNullOrEmpty(ContainingFolderDisplay);

    public void ApplySearchContext(SearchMatchContext? context)
    {
        if (Equals(_searchContext, context))
            return;

        _searchContext = context;
        if (context is { NameHighlights.Count: > 0 })
        {
            var (before, match, after) = SearchMatchHighlighter.SplitFirstHighlight(DisplayName, context.NameHighlights);
            MatchHighlightBefore = before;
            MatchHighlightText = match;
            MatchHighlightAfter = after;
        }
        else
        {
            MatchHighlightBefore = string.Empty;
            MatchHighlightText = string.Empty;
            MatchHighlightAfter = string.Empty;
        }

        OnPropertyChanged(nameof(MatchHighlightBefore));
        OnPropertyChanged(nameof(MatchHighlightText));
        OnPropertyChanged(nameof(MatchHighlightAfter));
        OnPropertyChanged(nameof(HasNameHighlight));
        OnPropertyChanged(nameof(MatchSnippet));
        OnPropertyChanged(nameof(HasMatchSnippet));
        OnPropertyChanged(nameof(ContainingFolderDisplay));
        OnPropertyChanged(nameof(HasContainingFolderDisplay));
    }

    public bool IsNotRenaming => !IsRenaming;

    /// <summary>Raise the tile above neighbors while renaming so a vertically growing editor stays readable.</summary>
    public int TileZIndex => IsRenaming ? 100 : 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRenaming))]
    [NotifyPropertyChangedFor(nameof(TileZIndex))]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameText = string.Empty;

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isSpringLoading;

    [ObservableProperty]
    private Bitmap? _entryImage;

    [ObservableProperty]
    private bool _hasFolderThumbnail;

    private int _visualGeneration;

    public async Task RefreshVisualAsync(
        FileVisualService visuals,
        IUiThreadDispatcher dispatcher,
        int size,
        bool gridView,
        CancellationToken cancellationToken)
    {
        var generation = Interlocked.Increment(ref _visualGeneration);
        var path = FullPath;
        var preferThumbnail = FileVisualRules.PreferThumbnail(path, IsDirectory, gridView);

        var image = await visuals.GetBitmapAsync(
            path,
            IsDirectory,
            size,
            preferThumbnail,
            cancellationToken).ConfigureAwait(true);

        var hasFolderThumbnail = IsDirectory && preferThumbnail && image is not null && !visuals.HasCustomFolderIcon(path);
        if (image is null && preferThumbnail && !cancellationToken.IsCancellationRequested)
            image = await visuals.GetBitmapAsync(path, IsDirectory, size, false, cancellationToken).ConfigureAwait(true);

        await dispatcher.InvokeAsync(() =>
        {
            if (generation != Volatile.Read(ref _visualGeneration) || cancellationToken.IsCancellationRequested)
                return;
            // The pooled view model must still represent the path this load started for.
            if (!PathUtilities.PathsEqual(path, FullPath))
                return;

            EntryImage = image;
            HasFolderThumbnail = hasFolderThumbnail;
        }).ConfigureAwait(false);
    }
}
