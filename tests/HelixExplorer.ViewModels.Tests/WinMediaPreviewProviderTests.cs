using System.Globalization;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Windows.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class WinMediaPreviewProviderTests
{
    [Fact]
    public async Task OpenAsync_shouldCreatePausedSessionWithDurationAndReleaseNativeAlias()
    {
        using var fixture = new Fixture(".wav");
        var commands = new Driver();
        var provider = CreateProvider(commands);

        using var session = await provider.OpenAsync(fixture.Path, CancellationToken.None);
        session.Must().NotBeNull();
        var state = await session!.GetStateAsync();
        var duration = session.Duration;
        session.Dispose();
        var disposedState = await session.GetStateAsync();

        duration.Must().Be(TimeSpan.FromSeconds(3));
        state.IsPlaying.Must().BeFalse();
        state.Position.Must().Be(TimeSpan.Zero);
        commands.Executed.Any(command => command.StartsWith("play ", StringComparison.Ordinal)).Must().BeFalse();
        commands.Executed.Any(command => command.StartsWith("close ", StringComparison.Ordinal)).Must().BeTrue();
        disposedState.IsUnavailable.Must().BeTrue();
        (await session.PlayAsync()).Must().BeFalse();
    }

    [Fact]
    public async Task SeekAsync_shouldResumePlaybackFromRequestedPosition_whenPlaying()
    {
        using var fixture = new Fixture(".wav");
        var commands = new Driver();
        using var session = await CreateProvider(commands).OpenAsync(fixture.Path, CancellationToken.None);
        await session!.PlayAsync();

        var sought = await session.SeekAsync(TimeSpan.FromMilliseconds(1500));
        var state = await session.GetStateAsync();
        var paused = await session.PauseAsync();
        var pausedState = await session.GetStateAsync();

        sought.Must().BeTrue();
        state.Position.Must().Be(TimeSpan.FromMilliseconds(1500));
        state.IsPlaying.Must().BeTrue();
        paused.Must().BeTrue();
        pausedState.IsPlaying.Must().BeFalse();
    }

    [Fact]
    public async Task PlayAsync_shouldRestartAtBeginning_whenAtTheEnd()
    {
        using var fixture = new Fixture(".wav");
        var commands = new Driver { Position = 3000 };
        using var session = await CreateProvider(commands).OpenAsync(fixture.Path, CancellationToken.None);

        var played = await session!.PlayAsync();
        var state = await session.GetStateAsync();

        played.Must().BeTrue();
        state.Position.Must().Be(TimeSpan.Zero);
        state.IsPlaying.Must().BeTrue();
    }

    [Theory]
    [InlineData("bad-metadata")]
    [InlineData("0")]
    public async Task OpenAsync_shouldCloseNativeAlias_whenDurationIsInvalid(string length)
    {
        using var fixture = new Fixture(".wav");
        var commands = new Driver { Length = length };
        var provider = CreateProvider(commands);

        using var session = await provider.OpenAsync(fixture.Path, CancellationToken.None);

        session.Must().BeNull();
        commands.Executed.Any(command => command.StartsWith("close ", StringComparison.Ordinal)).Must().BeTrue();
    }

    [Fact]
    public async Task OpenAsync_shouldSuppressNativeVideoWindowForSoundtrackPreview()
    {
        using var fixture = new Fixture(".mp4");
        var commands = new Driver();
        var provider = CreateProvider(commands);

        using var session = await provider.OpenAsync(fixture.Path, CancellationToken.None);

        session.Must().NotBeNull();
        commands.Executed.Any(command => command.EndsWith(" state hide", StringComparison.Ordinal)).Must().BeTrue();
        commands.Executed.Any(command => command.EndsWith(" video off", StringComparison.Ordinal)).Must().BeTrue();
    }

    [Fact]
    public async Task GetStateAsync_shouldReportUnavailable_whenDecoderStopsResponding()
    {
        using var fixture = new Fixture(".wav");
        var commands = new Driver { Mode = null };
        using var session = await CreateProvider(commands).OpenAsync(fixture.Path, CancellationToken.None);

        var state = await session!.GetStateAsync();

        state.IsUnavailable.Must().BeTrue();
        state.IsPlaying.Must().BeFalse();
    }

    private static WinMediaPreviewProvider CreateProvider(Driver commands)
        => new(new InlineSta(), NullLogger<WinMediaPreviewProvider>.Instance, commands);

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("helix-mci-");

        public Fixture(string extension)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "local recording" + extension);
            File.WriteAllBytes(Path, [0]);
        }

        public string Path { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class Driver : IWinMediaCommands
    {
        public List<string> Executed { get; } = [];
        public string Length { get; init; } = "3000";
        public string? Mode { get; set; } = "stopped";
        public long Position { get; set; }

        public bool Execute(string command)
        {
            Executed.Add(command);
            if (command.StartsWith("play ", StringComparison.Ordinal))
                Mode = "playing";
            else if (command.StartsWith("pause ", StringComparison.Ordinal))
                Mode = "paused";
            else if (command.StartsWith("seek ", StringComparison.Ordinal))
            {
                Mode = "stopped";
                var argument = command.Split(' ')[^1];
                Position = argument == "start" ? 0 : long.Parse(argument, CultureInfo.InvariantCulture);
            }

            return true;
        }

        public string? Query(string command)
        {
            if (command.EndsWith(" length", StringComparison.Ordinal))
                return Length;
            if (command.EndsWith(" mode", StringComparison.Ordinal))
                return Mode;
            return Position.ToString(CultureInfo.InvariantCulture);
        }
    }

    private sealed class InlineSta : IStaTaskScheduler
    {
        public Task Run(Action action, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }

        public Task<T> Run<T>(Func<T> func, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(func());
        }
    }
}
