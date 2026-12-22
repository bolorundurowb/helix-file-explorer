using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Preview;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinMediaPreviewProvider : IMediaPreviewProvider
{
    private const FileAttributes UnsafeAttributes = FileAttributes.Offline | (FileAttributes)0x00440000 |
        FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint;

    private readonly IStaTaskScheduler _sta;
    private readonly ILogger<WinMediaPreviewProvider> _logger;
    private readonly IWinMediaCommands _commands;

    public WinMediaPreviewProvider(IStaTaskScheduler sta, ILogger<WinMediaPreviewProvider> logger)
        : this(sta, logger, new MciCommands()) { }

    internal WinMediaPreviewProvider(IStaTaskScheduler sta, ILogger<WinMediaPreviewProvider> logger,
        IWinMediaCommands commands)
    {
        _sta = sta;
        _logger = logger;
        _commands = commands;
    }

    public Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken)
        => _sta.Run<IMediaPreviewSession?>(() =>
        {
            if (!Path.IsPathFullyQualified(path) || path.Contains('"') || (File.GetAttributes(path) & UnsafeAttributes) != 0)
                return null;

            var alias = $"helix{Guid.NewGuid():N}";
            if (!_commands.Execute($"open \"{path}\" alias {alias}"))
                return null;

            var owned = false;
            try
            {
                if (!_commands.Execute($"set {alias} time format milliseconds") ||
                    !TryReadMilliseconds(_commands, $"status {alias} length", out var length) || length <= 0)
                    return null;

                // The preview card shows a bounded local poster; prevent MCI from opening a separate video window.
                if (MediaPreviewRules.IsVideo(path))
                {
                    _commands.Execute($"window {alias} state hide");
                    _commands.Execute($"set {alias} video off");
                }

                cancellationToken.ThrowIfCancellationRequested();
                var session = new Session(_sta, _logger, _commands, alias, TimeSpan.FromMilliseconds(length));
                owned = true;
                return session;
            }
            finally
            {
                if (!owned)
                    _commands.Execute($"close {alias}");
            }
        }, cancellationToken);

    private static bool TryReadMilliseconds(IWinMediaCommands commands, string command, out long result)
        => long.TryParse(commands.Query(command), CultureInfo.InvariantCulture, out result);

    private sealed class MciCommands : IWinMediaCommands
    {
        [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
        private static extern uint SendCommand(string command, StringBuilder? buffer, int capacity, nint callback);

        public bool Execute(string command) => SendCommand(command, null, 0, 0) == 0;

        public string? Query(string command)
        {
            var buffer = new StringBuilder(128);
            return SendCommand(command, buffer, buffer.Capacity, 0) == 0 ? buffer.ToString() : null;
        }
    }

    private sealed class Session(IStaTaskScheduler sta, ILogger logger, IWinMediaCommands commands, string alias, TimeSpan duration) : IMediaPreviewSession
    {
        private int _disposed;

        public TimeSpan Duration { get; } = duration;

        public Task<MediaPlaybackState> GetStateAsync() => InvokeAsync(() =>
        {
            var mode = commands.Query($"status {alias} mode");
            long position = 0;
            var available = mode is not null && TryReadMilliseconds(commands, $"status {alias} position", out position);
            return available
                ? new MediaPlaybackState(TimeSpan.FromMilliseconds(Math.Clamp(position, 0, Duration.TotalMilliseconds)),
                    string.Equals(mode, "playing", StringComparison.OrdinalIgnoreCase))
                : new MediaPlaybackState(TimeSpan.Zero, false, true);
        }, new MediaPlaybackState(TimeSpan.Zero, false, true));

        public Task<bool> PlayAsync() => InvokeAsync(() =>
        {
            if (TryReadMilliseconds(commands, $"status {alias} position", out var position) && position >= Duration.TotalMilliseconds)
                commands.Execute($"seek {alias} to start");
            return commands.Execute($"play {alias}");
        }, false);

        public Task<bool> PauseAsync() => InvokeAsync(() => commands.Execute($"pause {alias}"), false);

        public Task<bool> SeekAsync(TimeSpan position) => InvokeAsync(() =>
        {
            var playing = string.Equals(commands.Query($"status {alias} mode"), "playing", StringComparison.OrdinalIgnoreCase);
            var milliseconds = (long)Math.Clamp(position.TotalMilliseconds, 0, Duration.TotalMilliseconds);
            return commands.Execute($"seek {alias} to {milliseconds.ToString(CultureInfo.InvariantCulture)}") &&
                (!playing || commands.Execute($"play {alias}"));
        }, false);

        private Task<T> InvokeAsync<T>(Func<T> action, T disposedValue)
            => sta.Run(() => Volatile.Read(ref _disposed) == 0 ? action() : disposedValue);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            FireAndForgetSafe.Run(sta.Run(() =>
            {
                commands.Execute($"stop {alias}");
                commands.Execute($"close {alias}");
            }), logger);
        }
    }
}

internal interface IWinMediaCommands
{
    bool Execute(string command);
    string? Query(string command);
}
