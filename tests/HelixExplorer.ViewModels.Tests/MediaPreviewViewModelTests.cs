using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Preview;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class MediaPreviewViewModelTests
{
    [Fact]
    public async Task TogglePlayback_shouldPauseTheCurrentSession()
    {
        var session = new Player();
        using var media = CreateMedia(session);
        await media.TogglePlaybackCommand.ExecuteAsync(null);

        await media.TogglePlaybackCommand.ExecuteAsync(null);

        media.IsPlaying.Must().BeFalse();
        session.PauseCalls.Must().Be(1);
        media.Status.Must().Be("Paused");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TogglePlayback_shouldReleaseTheSession_whenPlayFails(bool throws)
    {
        var session = new Player { Play = () => Fail(throws) };
        using var media = CreateMedia(session);
        media.SetOpenFile(() => { });

        await media.TogglePlaybackCommand.ExecuteAsync(null);

        media.CanPlay.Must().BeFalse();
        media.ShowOpenFile.Must().BeTrue();
        session.Disposed.Must().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TogglePlayback_shouldReleaseTheSession_whenPauseFails(bool throws)
    {
        var session = new Player { Pause = () => Fail(throws) };
        using var media = CreateMedia(session);
        await media.TogglePlaybackCommand.ExecuteAsync(null);

        await media.TogglePlaybackCommand.ExecuteAsync(null);

        media.CanPlay.Must().BeFalse();
        media.IsPlaying.Must().BeFalse();
        session.Disposed.Must().BeTrue();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OpenFile_shouldStopPreviewPlaybackAndOpenExternalFile(bool pauseFails, bool throws)
    {
        var session = new Player { Pause = () => pauseFails ? Fail(throws) : Task.FromResult(true) };
        using var media = CreateMedia(session, isVideo: true);
        var opens = 0;
        media.SetOpenFile(() => opens++);
        await media.TogglePlaybackCommand.ExecuteAsync(null);

        await media.OpenFileCommand.ExecuteAsync(null);

        media.IsPlaying.Must().BeFalse();
        session.PauseCalls.Must().Be(1);
        opens.Must().Be(1);
        media.CanPlay.Must().Be(!pauseFails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PositionSeconds_shouldPublishFallback_whenSeekFails(bool throws)
    {
        var session = new Player { Seek = _ => Fail(throws) };
        using var media = CreateMedia(session);
        var changed = WaitForAsync(media, () => !media.CanPlay);

        media.PositionSeconds = 2;
        await changed;

        session.Disposed.Must().BeTrue();
        media.CanPlay.Must().BeFalse();
    }

    [Fact]
    public async Task Playback_shouldUpdatePositionAndFinishAtTheEnd()
    {
        var duration = TimeSpan.FromSeconds(10);
        var session = new Player
        {
            Duration = duration,
            ReadState = () => Task.FromResult(new MediaPlaybackState(duration, false))
        };
        using var media = CreateMedia(session);
        var finished = WaitForAsync(media, () => media.Status == "Finished");

        await media.TogglePlaybackCommand.ExecuteAsync(null);
        await finished;

        media.IsPlaying.Must().BeFalse();
        media.PositionSeconds.Must().Be(10);
        media.PositionText.Must().Be("0:10");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Playback_shouldReleaseTheSession_whenNativeStateBecomesUnavailable(bool throws)
    {
        var session = new Player
        {
            ReadState = () => throws
                ? Task.FromException<MediaPlaybackState>(new IOException("Decoder stopped"))
                : Task.FromResult(new MediaPlaybackState(TimeSpan.Zero, false, true))
        };
        using var media = CreateMedia(session);
        var unavailable = WaitForAsync(media, () => !media.CanPlay);

        await media.TogglePlaybackCommand.ExecuteAsync(null);
        await unavailable;

        media.IsPlaying.Must().BeFalse();
        session.Disposed.Must().BeTrue();
    }

    [Fact]
    public void DurationText_shouldDisplayHoursForLongRecordings()
    {
        using var media = CreateMedia(new Player { Duration = TimeSpan.FromSeconds(3704) });

        media.DurationText.Must().Be("1:01:44");
    }

    [Fact]
    public async Task Dispose_shouldPreventSubsequentCommandsFromReopeningTheSession()
    {
        var session = new Player();
        using var media = CreateMedia(session);
        var opens = 0;
        media.SetOpenFile(() => opens++);

        media.Dispose();
        await media.TogglePlaybackCommand.ExecuteAsync(null);
        await media.OpenFileCommand.ExecuteAsync(null);

        session.PlayCalls.Must().Be(0);
        session.Disposed.Must().BeTrue();
        opens.Must().Be(0);
    }

    private static MediaPreviewViewModel CreateMedia(Player player, bool isVideo = false)
        => new(player, null, isVideo, new ImmediateDispatcher(), NullLogger.Instance);

    private static Task<bool> Fail(bool throws)
        => throws ? Task.FromException<bool>(new IOException("Decoder failed")) : Task.FromResult(false);

    private static async Task WaitForAsync(MediaPreviewViewModel media, Func<bool> condition)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (condition())
                completion.TrySetResult();
        }
        media.PropertyChanged += OnChanged;
        try
        {
            if (condition())
                completion.TrySetResult();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { media.PropertyChanged -= OnChanged; }
    }

    private sealed class Player : IMediaPreviewSession
    {
        public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(10);
        public Func<Task<bool>> Play { get; init; } = () => Task.FromResult(true);
        public Func<Task<bool>> Pause { get; init; } = () => Task.FromResult(true);
        public Func<TimeSpan, Task<bool>> Seek { get; init; } = _ => Task.FromResult(true);
        public Func<Task<MediaPlaybackState>> ReadState { get; init; }
            = () => Task.FromResult(new MediaPlaybackState(TimeSpan.Zero, true));

        public int PlayCalls { get; private set; }
        public int PauseCalls { get; private set; }
        public bool Disposed { get; private set; }
        public Task<MediaPlaybackState> GetStateAsync() => ReadState();
        public Task<bool> PlayAsync() { PlayCalls++; return Play(); }
        public Task<bool> PauseAsync() { PauseCalls++; return Pause(); }
        public Task<bool> SeekAsync(TimeSpan position) => Seek(position);
        public void Dispose() => Disposed = true;
    }

    private sealed class ImmediateDispatcher : IUiThreadDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> action) => Task.FromResult(action());
    }
}
