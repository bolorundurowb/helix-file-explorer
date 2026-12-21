using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Preview;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinMediaPreviewProvider(IStaTaskScheduler sta, ILogger<WinMediaPreviewProvider> logger) : IMediaPreviewProvider
{
    private const FileAttributes UnsafeAttributes = FileAttributes.Offline | (FileAttributes)0x00440000 |
        FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint;

    public Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken)
        => sta.Run<IMediaPreviewSession?>(() =>
        {
            if (!Path.IsPathFullyQualified(path) || path.Contains('"') || (File.GetAttributes(path) & UnsafeAttributes) != 0)
                return null;

            var alias = $"helix{Guid.NewGuid():N}";
            if (!Command($"open \"{path}\" alias {alias}"))
                return null;

            var owned = false;
            try
            {
                if (!Command($"set {alias} time format milliseconds") ||
                    !TryReadMilliseconds($"status {alias} length", out var length) || length <= 0)
                    return null;

                // The preview card shows a bounded local poster; prevent MCI from opening a separate video window.
                if (MediaPreviewRules.IsVideo(path))
                {
                    Command($"window {alias} state hide");
                    Command($"set {alias} video off");
                }

                cancellationToken.ThrowIfCancellationRequested();
                var session = new Session(sta, logger, alias, TimeSpan.FromMilliseconds(length));
                owned = true;
                return session;
            }
            finally
            {
                if (!owned)
                    Command($"close {alias}");
            }
        }, cancellationToken);

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
    private static extern uint SendCommand(string command, StringBuilder? buffer, int capacity, nint callback);

    private static bool Command(string command) => SendCommand(command, null, 0, 0) == 0;

    private static string? Query(string command)
    {
        var buffer = new StringBuilder(128);
        return SendCommand(command, buffer, buffer.Capacity, 0) == 0 ? buffer.ToString() : null;
    }

    private static bool TryReadMilliseconds(string command, out long result)
        => long.TryParse(Query(command), CultureInfo.InvariantCulture, out result);

    private sealed class Session(IStaTaskScheduler sta, ILogger logger, string alias, TimeSpan duration) : IMediaPreviewSession
    {
        private int _disposed;

        public TimeSpan Duration { get; } = duration;

        public Task<MediaPlaybackState> GetStateAsync() => InvokeAsync(() =>
        {
            var mode = Query($"status {alias} mode");
            long position = 0;
            var available = mode is not null && TryReadMilliseconds($"status {alias} position", out position);
            return available
                ? new MediaPlaybackState(TimeSpan.FromMilliseconds(Math.Clamp(position, 0, Duration.TotalMilliseconds)),
                    string.Equals(mode, "playing", StringComparison.OrdinalIgnoreCase))
                : new MediaPlaybackState(TimeSpan.Zero, false, true);
        }, new MediaPlaybackState(TimeSpan.Zero, false, true));

        public Task<bool> PlayAsync() => InvokeAsync(() =>
        {
            if (TryReadMilliseconds($"status {alias} position", out var position) && position >= Duration.TotalMilliseconds)
                Command($"seek {alias} to start");
            return Command($"play {alias}");
        }, false);

        public Task<bool> PauseAsync() => InvokeAsync(() => Command($"pause {alias}"), false);

        public Task<bool> SeekAsync(TimeSpan position) => InvokeAsync(() =>
        {
            var playing = string.Equals(Query($"status {alias} mode"), "playing", StringComparison.OrdinalIgnoreCase);
            var milliseconds = (long)Math.Clamp(position.TotalMilliseconds, 0, Duration.TotalMilliseconds);
            return Command($"seek {alias} to {milliseconds.ToString(CultureInfo.InvariantCulture)}") &&
                (!playing || Command($"play {alias}"));
        }, false);

        private Task<T> InvokeAsync<T>(Func<T> action, T disposedValue)
            => sta.Run(() => Volatile.Read(ref _disposed) == 0 ? action() : disposedValue);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            FireAndForgetSafe.Run(sta.Run(() =>
            {
                Command($"stop {alias}");
                Command($"close {alias}");
            }), logger);
        }
    }
}
