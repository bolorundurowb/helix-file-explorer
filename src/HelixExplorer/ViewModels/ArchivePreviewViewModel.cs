using HelixExplorer.Localization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Preview;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels;

public sealed partial class ArchivePreviewViewModel : ObservableObject, IDisposable
{
    private readonly AvaloniaFilePreviewProvider _provider;
    private readonly IUiThreadDispatcher _dispatcher;
    private byte[]? _archiveBytes;
    private readonly string _archivePath;
    private readonly CancellationTokenScope _loads = new();
    private FilePreview? _memberPreview;
    private Action? _openArchive;
    private bool _disposed;

    internal ArchivePreviewViewModel(AvaloniaFilePreviewProvider provider, IUiThreadDispatcher dispatcher,
        ArchivePreviewListing listing, byte[] archiveBytes, string archivePath)
    {
        _provider = provider;
        _dispatcher = dispatcher;
        _archiveBytes = archiveBytes;
        _archivePath = archivePath;
        Entries = listing.Entries;
        Summary = UiStrings.Format(listing.EntryCount == 1 ? "EntriesExpandedOne" : "EntriesExpandedOther", listing.EntryCount, FileSizeFormatter.FormatBinary(listing.ExpandedBytes));
        StatusNote = listing.Entries.Count == 0 ? UiStrings.Get("ThisArchiveIsEmpty") : UiStrings.Get("SelectAFileToPreviewItsContents");
    }

    public IReadOnlyList<ArchivePreviewNode> Entries { get; }
    public bool CanOpenArchive => _openArchive is not null;

    internal void SetOpenArchiveAction(Action? action)
    {
        _openArchive = action;
        OnPropertyChanged(nameof(CanOpenArchive));
    }

    [RelayCommand]
    private void OpenArchive() => _openArchive?.Invoke();
    public string Summary { get; }
    internal Task PendingLoad { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MemberHeading))]
    private ArchivePreviewNode? _selectedMember;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusNote = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument))]
    private StructuredPreviewDocument? _document;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImage))]
    private Bitmap? _image;

    public string MemberHeading => SelectedMember is { IsDirectory: false } entry ? entry.Name : UiStrings.Get("MemberPreview");
    public bool HasStatus => !string.IsNullOrEmpty(StatusNote);
    public bool HasDocument => Document is not null;
    public bool HasImage => Image is not null;

    partial void OnSelectedMemberChanged(ArchivePreviewNode? value)
    {
        if (_disposed || _archiveBytes is not { } bytes)
            return;
        var token = _loads.Renew();
        PendingLoad = Task.CompletedTask;
        ClearContent();
        if (value is null or { IsDirectory: true })
        {
            StatusNote = UiStrings.Get("SelectAFileToPreviewItsContents");
            return;
        }

        if (value.IsEncrypted)
        {
            StatusNote = UiStrings.Get("ThisMemberIsPasswordProtectedUseAnArchive");
            return;
        }

        IsLoading = true;
        StatusNote = UiStrings.Get("LoadingMember");
        PendingLoad = LoadAsync(value, bytes, token);
        _provider.Run(PendingLoad);
    }

    private async Task LoadAsync(ArchivePreviewNode node, byte[] bytes, CancellationToken token)
    {
        FilePreview? content = null;
        string? notice;
        try
        {
            (content, notice) = await _provider.LoadArchiveMemberAsync(bytes, _archivePath, node, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || token.IsCancellationRequested)
            {
                content?.Dispose();
                return;
            }

            IsLoading = false;
            _memberPreview = content;
            Document = content?.Document;
            Image = content?.Image;
            StatusNote = content is null ? notice ?? UiStrings.Get("MemberPreviewUnavailable") : string.Empty;
        }).ConfigureAwait(false);
    }

    private void ClearContent()
    {
        Document = null;
        Image = null;
        IsLoading = false;
        _memberPreview?.Dispose();
        _memberPreview = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _loads.Dispose();
        _archiveBytes = null;
        _openArchive = null;
        ClearContent();
    }
}
