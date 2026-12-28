using HelixExplorer.Localization;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Preview;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed partial class MediaPreviewViewModel : ObservableObject, IDisposable
{
    private readonly IMediaPreviewSession? _session;
    private readonly IUiThreadDispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly CancellationTokenScope _polling = new();
    private readonly CancellationTokenScope _seeking = new();
    private Action? _openFile;
    private bool _updatingPosition;
    private bool _seekPending;
    private bool _disposed;

    internal MediaPreviewViewModel(IMediaPreviewSession? session, Bitmap? poster, bool isVideo,
        IUiThreadDispatcher dispatcher, ILogger logger)
    {
        _session = session;
        _dispatcher = dispatcher;
        _logger = logger;
        IsVideo = isVideo;
        Poster = poster;
        DurationSeconds = session?.Duration.TotalSeconds ?? 0;
        CanPlay = session is not null;
        Status = CanPlay
            ? IsVideo ? UiStrings.Get("SoundtrackReady") : UiStrings.Get("ReadyToPlay")
            : UiStrings.Get("PlaybackIsUnavailableTryOpeningTheFileIn");
    }

    public Bitmap? Poster { get; }
    public bool HasPoster => Poster is not null;
    public bool IsVideo { get; }
    public string MediaLabel => IsVideo ? UiStrings.Get("Video") : UiStrings.Get("AudioRecording");
    public double DurationSeconds { get; }
    public string DurationText => DurationSeconds > 0 ? FormatTime(DurationSeconds) : "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenFile))]
    private bool _canPlay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    private bool _isPlaying;

    [ObservableProperty]
    private string _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private double _positionSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenFile))]
    private bool _canOpenFile;

    public bool ShowOpenFile => CanOpenFile && (!CanPlay || IsVideo);

    public string PositionText => FormatTime(PositionSeconds);
    public string PlayLabel => IsPlaying ? UiStrings.Get("Pause") : IsVideo ? UiStrings.Get("PlaySoundtrack") : UiStrings.Get("Play");
    public string OpenLabel => IsVideo ? UiStrings.Get("OpenVideo") : UiStrings.Get("OpenFile");

    internal void SetOpenFile(Action? openFile)
    {
        _openFile = openFile;
        CanOpenFile = openFile is not null;
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (_disposed)
            return;
        if (IsPlaying && _session is not null)
        {
            _polling.Cancel();
            try
            {
                if (!await _session.PauseAsync())
                    FailPlayback();
                else if (!_disposed)
                {
                    IsPlaying = false;
                    Status = UiStrings.Get("Paused");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Media playback could not be paused");
                FailPlayback();
            }
        }

        if (!_disposed)
            _openFile?.Invoke();
    }

    [RelayCommand]
    private async Task TogglePlaybackAsync()
    {
        if (!CanPlay || _session is null || _disposed)
            return;

        try
        {
            if (IsPlaying)
            {
                _polling.Cancel();
                if (!await _session.PauseAsync())
                    FailPlayback();
                else if (!_disposed)
                {
                    IsPlaying = false;
                    Status = UiStrings.Get("Paused");
                }
            }
            else if (!await _session.PlayAsync())
            {
                FailPlayback();
            }
            else if (!_disposed)
            {
                IsPlaying = true;
                Status = IsVideo ? UiStrings.Get("PlayingAudio") : UiStrings.Get("Playing");
                FireAndForgetSafe.Run(PollAsync(_polling.Renew()), _logger);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Media playback failed");
            FailPlayback();
        }
    }

    partial void OnPositionSecondsChanged(double value)
    {
        if (!_updatingPosition && CanPlay && !_disposed)
        {
            _seekPending = true;
            FireAndForgetSafe.Run(SeekAsync(value, _seeking.Renew()), _logger);
        }
    }

    private async Task SeekAsync(double seconds, CancellationToken cancellationToken)
    {
        try
        {
            // Dragging the slider can generate dozens of events; seek only to the settled position.
            await Task.Delay(80, cancellationToken).ConfigureAwait(false);
            if (!await _session!.SeekAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false))
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                        FailPlayback();
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Media seek failed");
            await _dispatcher.InvokeAsync(FailPlayback).ConfigureAwait(false);
        }
        finally
        {
            await _dispatcher.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                    _seekPending = false;
            }).ConfigureAwait(false);
        }
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var state = await _session!.GetStateAsync().ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || cancellationToken.IsCancellationRequested)
                        return;

                    if (state.IsUnavailable)
                        FailPlayback();
                    else
                    {
                        var finished = !state.IsPlaying && (state.Position.TotalSeconds >= DurationSeconds - 0.5 ||
                            PositionSeconds >= DurationSeconds - 0.5);
                        if (!_seekPending)
                        {
                            _updatingPosition = true;
                            PositionSeconds = finished ? DurationSeconds : Math.Clamp(state.Position.TotalSeconds, 0, DurationSeconds);
                            _updatingPosition = false;
                        }
                        if (!state.IsPlaying)
                        {
                            IsPlaying = false;
                            Status = finished ? UiStrings.Get("Finished") : UiStrings.Get("Paused");
                            _polling.Cancel();
                        }
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Media status could not be read");
            await _dispatcher.InvokeAsync(FailPlayback).ConfigureAwait(false);
        }
    }

    private void FailPlayback()
    {
        if (_disposed)
            return;

        _polling.Cancel();
        _seeking.Cancel();
        _session?.Dispose();
        CanPlay = IsPlaying = false;
        Status = UiStrings.Get("PlaybackUnavailableOpenTheFileInYourMedia");
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _polling.Dispose();
        _seeking.Dispose();
        _session?.Dispose();
        _openFile = null;
    }
}
