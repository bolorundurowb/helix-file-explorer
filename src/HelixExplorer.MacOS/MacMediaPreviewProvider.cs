using System.Runtime.InteropServices;
using HelixExplorer.Core.Preview;

namespace HelixExplorer.MacOS;

internal sealed class MacMediaPreviewProvider : IMediaPreviewProvider
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly nint AVFoundation = NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");

    public Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            if (!Path.IsPathFullyQualified(path) || MacNative.LStat(path, out var stat) != 0 ||
                !stat.IsRegular || stat.IsDataless)
                return null;

            return MacObjectiveC.WithPool<IMediaPreviewSession?>(() =>
            {
                GC.KeepAlive(AVFoundation);
                var url = MacObjectiveC.Send(MacObjectiveC.GetClass("NSURL"), "fileURLWithPath:", MacObjectiveC.String(path));
                if (MediaPreviewRules.IsAudio(path))
                {
                    var audio = MacObjectiveC.Send(MacObjectiveC.GetClass("AVAudioPlayer"), "alloc");
                    audio = InitialiseAudio(audio, Selector("initWithContentsOfURL:error:"), url, out _);
                    if (audio == 0)
                        return null;

                    var duration = MacObjectiveC.Double(audio, "duration");
                    if (!IsFiniteDuration(duration) || GetBool(audio, Selector("prepareToPlay")) == 0 ||
                        cancellationToken.IsCancellationRequested)
                    {
                        MacObjectiveC.Send(audio, "release");
                        cancellationToken.ThrowIfCancellationRequested();
                        return null;
                    }

                    return new Session(audio, TimeSpan.FromSeconds(duration), audio: true);
                }

                var asset = MacObjectiveC.Send(MacObjectiveC.GetClass("AVURLAsset"), "assetWithURL:", url);
                if (asset == 0 || GetBool(asset, Selector("isPlayable")) == 0)
                    return null;

                var seconds = Seconds(asset, "duration");
                if (!IsFiniteDuration(seconds))
                    return null;

                cancellationToken.ThrowIfCancellationRequested();
                var player = MacObjectiveC.Send(MacObjectiveC.GetClass("AVPlayer"), "playerWithURL:", url);
                if (player == 0)
                    return null;

                MacObjectiveC.Send(player, "retain");
                var session = new Session(player, TimeSpan.FromSeconds(seconds), audio: false);
                if (cancellationToken.IsCancellationRequested)
                {
                    session.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return session;
            });
        }, cancellationToken);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CMTime(long Value, int Scale, uint Flags, long Epoch);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint InitialiseAudio(nint receiver, nint selector, nint url, out nint error);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendDouble(nint receiver, nint selector, double value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendFloat(nint receiver, nint selector, float value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte GetBool(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern CMTime GetTime(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendTime(nint receiver, nint selector, CMTime time);

    private static bool IsFiniteDuration(double seconds)
        => double.IsFinite(seconds) && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds;

    private static double Seconds(nint receiver, string name)
    {
        var time = GetTime(receiver, Selector(name));
        return time.Scale > 0 && (time.Flags & 0x1D) == 1 ? (double)time.Value / time.Scale : double.NaN;
    }

    private sealed class Session(nint player, TimeSpan duration, bool audio) : IMediaPreviewSession
    {
        private readonly object _gate = new();
        private nint _player = player;

        public TimeSpan Duration { get; } = duration;

        public Task<MediaPlaybackState> GetStateAsync() => InvokeAsync(p =>
        {
            var position = audio ? MacObjectiveC.Double(p, "currentTime") : Seconds(p, "currentTime");
            return new MediaPlaybackState(
                double.IsFinite(position) ? TimeSpan.FromSeconds(Math.Clamp(position, 0, Duration.TotalSeconds)) : TimeSpan.Zero,
                audio ? GetBool(p, Selector("isPlaying")) != 0 : MacObjectiveC.Send(p, "timeControlStatus") != 0,
                !audio && MacObjectiveC.Send(p, "status") == 2);
        }, new MediaPlaybackState(TimeSpan.Zero, false, true));

        public Task<bool> PlayAsync() => InvokeAsync(p =>
        {
            if (audio)
            {
                if (MacObjectiveC.Double(p, "currentTime") >= Duration.TotalSeconds - 0.05)
                    SendDouble(p, Selector("setCurrentTime:"), 0);
                return GetBool(p, Selector("play")) != 0;
            }

            if (Seconds(p, "currentTime") >= Duration.TotalSeconds - 0.05)
                SendTime(p, Selector("seekToTime:"), new CMTime(0, 1000, 1, 0));
            SendFloat(p, Selector("playImmediatelyAtRate:"), 1);
            return MacObjectiveC.Send(p, "status") != 2;
        }, false);

        public Task<bool> PauseAsync() => InvokeAsync(p =>
        {
            MacObjectiveC.Send(p, "pause");
            return true;
        }, false);

        public Task<bool> SeekAsync(TimeSpan position) => InvokeAsync(p =>
        {
            if (audio)
            {
                SendDouble(p, Selector("setCurrentTime:"), Math.Clamp(position.TotalSeconds, 0, Duration.TotalSeconds));
                return true;
            }
            var milliseconds = (long)Math.Clamp(position.TotalMilliseconds, 0, Duration.TotalMilliseconds);
            SendTime(p, Selector("seekToTime:"), new CMTime(milliseconds, 1000, 1, 0));
            return MacObjectiveC.Send(p, "status") != 2;
        }, false);

        private Task<T> InvokeAsync<T>(Func<nint, T> action, T disposedValue) => Task.Run(() =>
        {
            lock (_gate)
                return _player == 0 ? disposedValue : MacObjectiveC.WithPool(() => action(_player));
        });

        public void Dispose()
        {
            lock (_gate)
            {
                if (_player == 0)
                    return;

                MacObjectiveC.WithPool(() =>
                {
                    if (audio)
                        MacObjectiveC.Send(_player, "stop");
                    else
                    {
                        MacObjectiveC.Send(_player, "pause");
                        MacObjectiveC.Send(_player, "replaceCurrentItemWithPlayerItem:", 0);
                    }
                    MacObjectiveC.Send(_player, "release");
                    return true;
                });
                _player = 0;
            }
        }
    }
}
