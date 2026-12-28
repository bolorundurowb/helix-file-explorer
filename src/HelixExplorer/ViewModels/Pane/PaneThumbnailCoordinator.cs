using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Pane;

public interface IPaneThumbnailHost
{
    bool IsDisposed { get; }
    bool IsGridView { get; }
    double ThumbnailSize { get; }
    IReadOnlyList<EntryItemViewModel> Entries { get; }
}

public sealed class PaneThumbnailCoordinator : IDisposable
{
    private const int MaxConcurrentVisuals = 4;
    private const int InitialVisuals = 32;

    private readonly FileVisualService? _visuals;
    private readonly IUiThreadDispatcher? _dispatcher;
    private readonly ILogger<PaneThumbnailCoordinator> _logger;
    private readonly BoundedVisualLoader _visualLoader = new(MaxConcurrentVisuals);
    private readonly CancellationTokenScope _visualScope = new();
    private CancellationTokenSource? _reloadCancellation;
    private IPaneThumbnailHost? _host;
    private IReadOnlyList<EntryItemViewModel>? _visibleEntries;
    private bool _disposed;

    public PaneThumbnailCoordinator(
        FileVisualService visuals,
        IUiThreadDispatcher dispatcher,
        ILogger<PaneThumbnailCoordinator> logger)
    {
        _visuals = visuals;
        _dispatcher = dispatcher;
        _logger = logger;
        visuals.AssociationsChanged += OnAssociationsChanged;
    }

    public PaneThumbnailCoordinator(ILogger<PaneThumbnailCoordinator> logger)
    {
        _logger = logger;
    }

    public double ApplySizeChange(PaneThumbnailSizeChange change)
    {
        var clamped = Math.Clamp(
            change.Value,
            PaneViewModel.MinThumbnailSize,
            PaneViewModel.MaxThumbnailSize);

        if (Math.Abs(clamped - change.Value) > double.Epsilon)
            return clamped;

        if (change.IsGridView)
            ScheduleReload(change.RequestEntryVisuals);

        change.OnLayoutChanged();
        change.PersistPreferences();
        return clamped;
    }

    public void ApplyViewModeChange(PaneThumbnailViewModeChange change)
    {
        _visibleEntries = null;
        if (change.IsGridView)
            ScheduleReload(change.RequestEntryVisuals);
        else
            change.RequestEntryVisuals();

        change.RebuildGridItems();
        change.NotifyGroupProperties();
        change.OnLayoutChanged();
        change.PersistPreferences();
    }

    public void RequestEntryVisuals(
        IPaneThumbnailHost host,
        IReadOnlyList<EntryItemViewModel>? targets = null,
        bool reloadExisting = false)
    {
        if (_disposed || host.IsDisposed || _visuals is null)
            return;

        // Association changes have no navigation, so the last host is what gets asked again.
        _host = host;

        // Empty visual targets mean the publish reused existing entries; preserve their in-flight loads.
        if (targets is { Count: 0 })
            return;

        var isGrid = host.IsGridView;
        var entries = SelectVisualTargets(host, targets, reloadExisting);
        if (entries.Count == 0)
            return;

        var cancellationToken = _visualScope.Renew();
        var size = isGrid ? (int)host.ThumbnailSize : 20;

        FireAndForgetSafe.Run(_visualLoader.RunAsync(
            entries,
            (entry, token) => entry.RefreshVisualAsync(_visuals, _dispatcher!, size, isGrid, token),
            cancellationToken), _logger);
    }

    public void UpdateVisibleViewport(IPaneThumbnailHost host, IReadOnlyList<EntryItemViewModel> visibleEntries)
    {
        if (_disposed || host.IsDisposed ||
            (_visibleEntries is not null && _visibleEntries.SequenceEqual(visibleEntries)))
            return;

        _visibleEntries = visibleEntries;
        if (visibleEntries.Count == 0)
            CancelVisuals();
        else
            RequestEntryVisuals(host);
    }

    private List<EntryItemViewModel> SelectVisualTargets(
        IPaneThumbnailHost host,
        IReadOnlyList<EntryItemViewModel>? targets,
        bool reloadExisting)
    {
        IReadOnlyList<EntryItemViewModel> source;
        if (_visibleEntries is { Count: > 0 })
            source = _visibleEntries;
        else
            source = (targets ?? host.Entries).Take(InitialVisuals).ToList();

        if (reloadExisting)
            return source as List<EntryItemViewModel> ?? [.. source];

        var pending = new List<EntryItemViewModel>(source.Count);
        foreach (var entry in source)
        {
            if (entry.EntryImage is null)
                pending.Add(entry);
        }

        return pending;
    }

    private void ScheduleReload(Action requestEntryVisuals)
    {
        if (_disposed)
            return;

        try { _reloadCancellation?.Cancel(); } catch (ObjectDisposedException) { }
        _reloadCancellation?.Dispose();
        var cts = new CancellationTokenSource();
        _reloadCancellation = cts;
        FireAndForgetSafe.Run(ReloadAfterDelayAsync(cts, requestEntryVisuals), _logger);
    }

    private async Task ReloadAfterDelayAsync(
        CancellationTokenSource cts,
        Action requestEntryVisuals)
    {
        try
        {
            await Task.Delay(175, cts.Token).ConfigureAwait(true);
            if (_disposed || !ReferenceEquals(_reloadCancellation, cts))
                return;

            requestEntryVisuals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(cts, Interlocked.CompareExchange(ref _reloadCancellation, null, cts)))
                cts.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_visuals is not null)
            _visuals.AssociationsChanged -= OnAssociationsChanged;
        try { _reloadCancellation?.Cancel(); } catch (ObjectDisposedException) { }
        _reloadCancellation?.Dispose();
        _reloadCancellation = null;
        CancelVisuals();
        _visualScope.Dispose();
    }

    public int ReleaseVisuals(IPaneThumbnailHost host)
    {
        if (_disposed)
            return 0;

        CancelVisuals();
        _visibleEntries = null;
        var released = 0;
        foreach (var entry in host.Entries)
        {
            if (entry.EntryImage is not null)
            {
                entry.EntryImage = null;
                entry.HasFolderThumbnail = false;
                released++;
            }
        }

        return released;
    }

    private void OnAssociationsChanged(object? sender, EventArgs e)
    {
        var host = _host;
        if (_disposed || host is null || host.IsDisposed)
            return;

        RequestEntryVisuals(host, reloadExisting: true);
    }

    private void CancelVisuals()
        => _visualScope.Cancel();
}

public sealed record PaneThumbnailSizeChange(
    double Value,
    bool IsGridView,
    Action RequestEntryVisuals,
    Action OnLayoutChanged,
    Action PersistPreferences);

public sealed record PaneThumbnailViewModeChange(
    bool IsGridView,
    Action RequestEntryVisuals,
    Action RebuildGridItems,
    Action NotifyGroupProperties,
    Action OnLayoutChanged,
    Action PersistPreferences);
