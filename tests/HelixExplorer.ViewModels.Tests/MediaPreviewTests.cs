using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class MediaPreviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void QuickPreview_shouldPlaySeekAndReleaseSessions(ThemeMode theme)
    {
        using var root = new FixtureDirectory();
        var recording = Path.Combine(root.Path, "Field recording.wav");
        var video = Path.Combine(root.Path, "Coastal walk.mp4");
        var invalid = Path.Combine(root.Path, "Unsupported.ogg");
        WriteWave(recording);
        File.WriteAllBytes(video, [0]);
        File.WriteAllBytes(invalid, [0]);
        var adapter = new FakeMediaProvider();

        var capture = HeadlessSession.WithIsolatedTheme(async themes =>
        {
            themes.ApplyTheme(theme);
            var services = HeadlessWindowServices.Create(root.Path);
            services.AddSingleton<IMediaPreviewProvider>(adapter);
            services.AddSingleton<IFileVisualProvider, PosterVisuals>();
            using var provider = services.BuildServiceProvider(validateScopes: true);
            string? opened = null;
            var preview = new FilePreviewWindow(provider.GetRequiredService<AvaloniaFilePreviewProvider>(),
                [recording, video, invalid], 0, value => opened = value);
            try
            {
                preview.Show();
                var control = preview.FindControl<MediaPreviewControl>("MediaPreview")!;
                await WaitUntilAsync(() => control.DataContext is MediaPreviewViewModel);
                var media = (MediaPreviewViewModel)control.DataContext!;
                var audioSession = adapter.LastSession!;
                audioSession.PlayCalls.Must().Be(0);
                media.DurationText.Must().Be("2:27");
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"MediaPreview-{theme}-680-after"));

                var play = control.FindControl<Button>("PlayPause")!;
                Click(preview, play);
                await WaitUntilAsync(() => audioSession.PlayCalls == 1 && media.IsPlaying);
                var slider = control.FindControl<Slider>("PositionSlider")!;
                slider.Focus(NavigationMethod.Tab).Must().BeTrue();
                preview.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                await WaitUntilAsync(() => audioSession.Position > TimeSpan.Zero);
                preview.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"MediaSeek-{theme}-680-after"));

                Click(preview, preview.FindControl<Button>("NextFile")!);
                audioSession.Disposed.Must().BeTrue();
                await WaitUntilAsync(() => control.DataContext is MediaPreviewViewModel { IsVideo: true, HasPoster: true });
                var videoSession = adapter.LastSession!;
                videoSession.PlayCalls.Must().Be(0);
                preview.Width = 460;
                preview.Height = 360;
                preview.UpdateLayout();
                await WaitUntilAsync(() => preview.ClientSize.Width <= 461);
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"MediaVideo-{theme}-460-after"));
                Click(preview, control.FindControl<Button>("PlayPause")!);
                await WaitUntilAsync(() => videoSession.PlayCalls == 1);
                preview.Width = 680;
                preview.Height = 500;
                await WaitUntilAsync(() => preview.ClientSize.Width >= 679);
                preview.Width = 460;
                preview.Height = 360;
                await WaitUntilAsync(() => preview.ClientSize.Width <= 461);

                Click(preview, preview.FindControl<Button>("NextFile")!);
                videoSession.Disposed.Must().BeTrue();
                await WaitUntilAsync(() => control.DataContext is MediaPreviewViewModel { CanPlay: false });
                var unavailable = (MediaPreviewViewModel)control.DataContext!;
                unavailable.ShowOpenFile.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(preview, $"MediaFallback-{theme}-460-after"));

                var fallbackButton = control.GetVisualDescendants().OfType<Button>()
                    .Single(button => Equals(button.Content, "Open file"));
                Click(preview, fallbackButton);
                await WaitUntilAsync(() => opened == invalid);
                opened.Must().Be(invalid);

                var closing = new FilePreviewWindow(provider.GetRequiredService<AvaloniaFilePreviewProvider>(), [video], 0);
                closing.Show();
                try
                {
                    var closingControl = closing.FindControl<MediaPreviewControl>("MediaPreview")!;
                    await WaitUntilAsync(() => closingControl.DataContext is MediaPreviewViewModel { CanPlay: true });
                    var closingSession = adapter.LastSession!;
                    Click(closing, closingControl.FindControl<Button>("PlayPause")!);
                    await WaitUntilAsync(() => closingSession.IsPlaying);
                    closing.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    closingSession.Disposed.Must().BeTrue();
                }
                finally { closing.Close(); }

                return opened;
            }
            finally
            {
                preview.Close();
            }
        });

        capture.Must().Be(invalid);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void PreviewPane_shouldShowPosterAndReleasePlaybackOnSelectionAndClose(ThemeMode theme)
    {
        using var root = new FixtureDirectory();
        var adapter = new FakeMediaProvider();
        var mediaPath = Path.Combine(Path.GetPathRoot(root.Path)!, "Studio", "Media");
        var capture = HeadlessScreenshot.Capture($"MediaInspectorClosed-{theme}-840-after", new PixelSize(1200, 680), theme,
            services =>
            {
                var locations = new MediaLocations(mediaPath);
                services.AddSingleton<IFileSystemProvider>(locations);
                services.AddSingleton<IQuickAccessProvider>(locations);
                services.AddSingleton<IVolumeProvider>(locations);
                services.AddSingleton<IMediaPreviewProvider>(adapter);
                services.AddSingleton<IFileVisualProvider, PosterVisuals>();
            },
            async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(mediaPath);
                await pane.RefreshAsync();
                var video = pane.Entries.Single(entry => entry.Name == "Coastal walk.mp4");
                var raw = pane.Entries.Single(entry => entry.Name == "Camera capture.nef");
                var folder = pane.Entries.Single(entry => entry.IsDirectory);
                pane.ViewMode = LayoutMode.Grid;
                pane.ThumbnailSize = 112;
                pane.UpdateSelection([video]);
                vm.PreviewPane.PaneWidth = 320;
                vm.TogglePreviewPaneCommand.Execute(null);
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                await WaitUntilAsync(() => folder.HasFolderThumbnail && raw.EntryImage is not null && video.EntryImage is not null);
                vm.PreviewPane.HasMedia.Must().BeTrue();
                ReferenceEquals(video.EntryImage, vm.PreviewPane.MediaPreview!.Poster).Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"MediaInspector-{theme}-1200-after"));

                var media = vm.PreviewPane.MediaPreview!;
                var session = adapter.LastSession!;
                await media.TogglePlaybackCommand.ExecuteAsync(null);
                session.IsPlaying.Must().BeTrue();
                pane.UpdateSelection([raw]);
                session.Disposed.Must().BeTrue();
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                vm.PreviewPane.HasImage.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"MediaCamera-{theme}-1200-after"));

                pane.UpdateSelection([folder]);
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                vm.PreviewPane.HasImage.Must().BeTrue();

                pane.UpdateSelection([video]);
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                media = vm.PreviewPane.MediaPreview!;
                session = adapter.LastSession!;
                await media.TogglePlaybackCommand.ExecuteAsync(null);
                window.Width = 840;
                vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Bottom);
                window.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"MediaInspectorBottom-{theme}-840-after"));
                vm.TogglePreviewPaneCommand.Execute(null);
                session.Disposed.Must().BeTrue();
                vm.PreviewPane.MediaPreview.Must().BeNull();
            });

        output.WriteLine(capture);
    }

    [NativeMediaFact]
    public async Task NativePlayer_shouldPlaySeekAndReleaseLocalWaveFile()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "silence.wav");
        WriteWave(path);
        using var services = HeadlessWindowServices.Create(root.Path).BuildServiceProvider(validateScopes: true);
        var platform = services.GetRequiredService<IMediaPreviewProvider>();

        using (var session = await platform.OpenAsync(path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)))
        {
            session.Must().NotBeNull();
            session!.Duration.TotalSeconds.Must().BeGreaterThan(1);
            (await session.GetStateAsync()).IsPlaying.Must().BeFalse();
            (await session.PlayAsync()).Must().BeTrue();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            MediaPlaybackState state;
            do
            {
                await Task.Delay(80, timeout.Token);
                state = await session.GetStateAsync();
            } while (state.Position.TotalMilliseconds < 100);
            (await session.PauseAsync()).Must().BeTrue();
            (await session.SeekAsync(TimeSpan.FromSeconds(1))).Must().BeTrue();
        }

        // Windows refuses an exclusive handle while a native decoder still holds the file.
        using var releaseTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            try
            {
                using var handle = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException)
            {
                await Task.Delay(50, releaseTimeout.Token);
            }
        }

        File.Delete(path);
        File.Exists(path).Must().BeFalse();
    }

    [Fact]
    public async Task NativePlayer_shouldRejectMalformedWaveFile()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "broken.wav");
        File.WriteAllText(path, "This is not a media file.");
        using var services = HeadlessWindowServices.Create(root.Path).BuildServiceProvider(validateScopes: true);
        var platform = services.GetRequiredService<IMediaPreviewProvider>();

        using var invalid = await platform.OpenAsync(path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        invalid.Must().BeNull();
    }

    [NativePausedMediaFact]
    public async Task NativePlayer_shouldOpenSeekAndDisposeWithoutStartingPlayback()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "paused.wav");
        WriteWave(path);
        using var services = HeadlessWindowServices.Create(root.Path).BuildServiceProvider(validateScopes: true);
        var platform = services.GetRequiredService<IMediaPreviewProvider>();

        var session = await platform.OpenAsync(path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        session.Must().NotBeNull();
        using (session!)
        {
            session!.Duration.Must().Be(TimeSpan.FromSeconds(3));
            (await session.GetStateAsync()).IsPlaying.Must().BeFalse();
            (await session.SeekAsync(TimeSpan.FromSeconds(1))).Must().BeTrue();
            var state = await session.GetStateAsync();
            state.Position.Must().Be(TimeSpan.FromSeconds(1));
            state.IsPlaying.Must().BeFalse();
            session.Dispose();
            (await session.GetStateAsync()).IsUnavailable.Must().BeTrue();
            (await session.SeekAsync(TimeSpan.Zero)).Must().BeFalse();
        }
    }

    [Fact]
    public async Task NativePlayer_shouldRejectRelativePathsAndDirectories()
    {
        using var root = new FixtureDirectory();
        using var services = HeadlessWindowServices.Create(root.Path).BuildServiceProvider(validateScopes: true);
        var platform = services.GetRequiredService<IMediaPreviewProvider>();

        using var relative = await platform.OpenAsync("relative.wav", CancellationToken.None);
        using var directory = await platform.OpenAsync(root.Path, CancellationToken.None);

        relative.Must().BeNull();
        directory.Must().BeNull();
    }

    [Fact]
    public async Task NativeThumbnail_shouldReturnRepresentativeImageForFolder()
    {
        using var root = new FixtureDirectory();
        var picture = Path.Combine(root.Path, "picture.png");
        File.WriteAllBytes(picture, (await new PosterVisuals().GetAsync(
            new FileVisualRequest(picture, false, 128, true)))!.Png);
        var registrations = HeadlessWindowServices.Create(root.Path);
        registrations.Remove(registrations.Last(registration => registration.ServiceType == typeof(IFileVisualProvider)));
        using var services = registrations.BuildServiceProvider(validateScopes: true);
        var visuals = services.GetRequiredService<IFileVisualProvider>();

        var direct = await visuals.GetAsync(new FileVisualRequest(picture, false, 128, true));
        var folder = await visuals.GetAsync(new FileVisualRequest(root.Path, true, 128, true));

        direct.Must().NotBeNull();
        folder.Must().NotBeNull();
        using var decoded = SKBitmap.Decode(folder!.Png);
        decoded.Width.Must().BeGreaterThan(0);
        decoded.Height.Must().BeGreaterThan(0);
    }

    [Fact]
    public async Task NativeThumbnail_shouldReturnNoImageForMissingOrEmptyFolder()
    {
        using var root = new FixtureDirectory();
        var empty = Directory.CreateDirectory(Path.Combine(root.Path, "empty"));
        var missing = Path.Combine(root.Path, "missing.png");
        var registrations = HeadlessWindowServices.Create(root.Path);
        registrations.Remove(registrations.Last(registration => registration.ServiceType == typeof(IFileVisualProvider)));
        using var services = registrations.BuildServiceProvider(validateScopes: true);
        var visuals = services.GetRequiredService<IFileVisualProvider>();

        var nonexistent = await visuals.GetAsync(new FileVisualRequest(missing, false, 128, true));
        var folder = await visuals.GetAsync(new FileVisualRequest(empty.FullName, true, 128, true));

        nonexistent.Must().BeNull();
        folder.Must().BeNull();
    }

    [MacMediaFact]
    public async Task NativePlayer_shouldReadVideoDurationAndReleaseThePausedSession()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "synthetic.mov");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SyntheticClip.mov"), path);
        using var services = HeadlessWindowServices.Create(root.Path).BuildServiceProvider(validateScopes: true);
        var platform = services.GetRequiredService<IMediaPreviewProvider>();

        var session = await platform.OpenAsync(path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        session.Must().NotBeNull();
        using (session!)
        {
            session!.Duration.TotalSeconds.Must().BeGreaterThan(0);
            (await session.GetStateAsync()).IsPlaying.Must().BeFalse();
            (await session.SeekAsync(TimeSpan.FromMilliseconds(250))).Must().BeTrue();
            (await session.PauseAsync()).Must().BeTrue();
            session.Dispose();
            (await session.GetStateAsync()).IsUnavailable.Must().BeTrue();
        }
    }

    [Fact]
    public void LoadAsync_shouldPreserveVideoPoster_whenNativeDecoderThrows()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "unsupported.mov");

        var state = HeadlessSession.RunOnUiThread(async () =>
        {
            var registrations = HeadlessWindowServices.Create(root.Path);
            registrations.AddSingleton<IMediaPreviewProvider, ThrowingMediaProvider>();
            registrations.AddSingleton<IFileVisualProvider, PosterVisuals>();
            using var services = registrations.BuildServiceProvider(validateScopes: true);
            var previews = services.GetRequiredService<AvaloniaFilePreviewProvider>();
            using var preview = await previews.LoadAsync(path, CancellationToken.None);
            return (HasPoster: preview?.Media?.HasPoster ?? false, CanPlay: preview?.Media?.CanPlay ?? true);
        });

        state.HasPoster.Must().BeTrue();
        state.CanPlay.Must().BeFalse();
    }

    [Fact]
    public void LoadAsync_shouldReleaseMediaSession_whenPosterLoadIsSuperseded()
    {
        using var root = new FixtureDirectory();
        var path = Path.Combine(root.Path, "pending.mov");
        var player = new FakeMediaProvider();
        var visual = new DelayedVisuals();

        var disposed = HeadlessSession.RunOnUiThread(async () =>
        {
            var registrations = HeadlessWindowServices.Create(root.Path);
            registrations.AddSingleton<IMediaPreviewProvider>(player);
            registrations.AddSingleton<IFileVisualProvider>(visual);
            using var services = registrations.BuildServiceProvider(validateScopes: true);
            var previews = services.GetRequiredService<AvaloniaFilePreviewProvider>();
            using var cancellation = new CancellationTokenSource();
            var load = previews.LoadAsync(path, cancellation.Token);
            try
            {
                await visual.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                cancellation.Cancel();
                await Ensure.ThrowsAsync<OperationCanceledException>(() => load);
                return player.LastSession!.Disposed;
            }
            finally { visual.Result.TrySetResult(null); }
        });

        disposed.Must().BeTrue();
    }

    private static void Click(Window window, Control control)
    {
        window.UpdateLayout();
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    private static void WriteWave(string path)
    {
        const int sampleRate = 8_000;
        const int samples = sampleRate * 3;
        const int bytes = samples * sizeof(short);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        writer.Write(new byte[bytes]);
    }

    private sealed class MacMediaFactAttribute : FactAttribute
    {
        public MacMediaFactAttribute()
        {
            if (!OperatingSystem.IsMacOS())
                Skip = "Requires the macOS AVFoundation movie decoder.";
        }
    }

    private sealed class NativePausedMediaFactAttribute : FactAttribute
    {
        public NativePausedMediaFactAttribute()
        {
            if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("HELIX_NATIVE_MEDIA_INTEGRATION") != "1")
                Skip = "WinMM requires a usable local playback device even when opening a paused session.";
        }
    }

    private sealed class NativeMediaFactAttribute : FactAttribute
    {
        public NativeMediaFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("HELIX_NATIVE_MEDIA_INTEGRATION") != "1")
                Skip = "Requires a real local playback device. Set HELIX_NATIVE_MEDIA_INTEGRATION=1 to run.";
        }
    }

    private sealed class FixtureDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("helix-media-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class ThrowingMediaProvider : IMediaPreviewProvider
    {
        public Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken)
            => Task.FromException<IMediaPreviewSession?>(new IOException("Decoder could not open media"));
    }

    private sealed class DelayedVisuals : IFileVisualProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<FileVisualData?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<FileVisualData?> GetAsync(FileVisualRequest request, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return new ValueTask<FileVisualData?>(Result.Task);
        }
    }

    private sealed class FakeMediaProvider : IMediaPreviewProvider
    {
        public FakeSession? LastSession { get; private set; }

        public Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(path).StartsWith("Unsupported", StringComparison.Ordinal))
                return Task.FromResult<IMediaPreviewSession?>(null);

            LastSession = new FakeSession();
            return Task.FromResult<IMediaPreviewSession?>(LastSession);
        }
    }

    private sealed class FakeSession : IMediaPreviewSession
    {
        public TimeSpan Duration { get; } = TimeSpan.FromSeconds(147);
        public TimeSpan Position { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool Disposed { get; private set; }
        public int PlayCalls { get; private set; }

        public Task<MediaPlaybackState> GetStateAsync() => Task.FromResult(new MediaPlaybackState(Position, IsPlaying));
        public Task<bool> PlayAsync() { PlayCalls++; IsPlaying = true; return Task.FromResult(true); }
        public Task<bool> PauseAsync() { IsPlaying = false; return Task.FromResult(true); }
        public Task<bool> SeekAsync(TimeSpan position) { Position = position; return Task.FromResult(true); }
        public void Dispose() { Disposed = true; IsPlaying = false; }
    }

    private sealed class PosterVisuals : IFileVisualProvider
    {
        private readonly FileVisualData _video = RenderPoster(new SKColor(58, 102, 137), new SKColor(245, 174, 125));
        private readonly FileVisualData _camera = RenderPoster(new SKColor(101, 133, 151), new SKColor(229, 214, 179));
        private readonly FileVisualData _folder = RenderPoster(new SKColor(106, 89, 157), new SKColor(242, 161, 169));

        private static FileVisualData RenderPoster(SKColor top, SKColor bottom)
        {
            using var surface = SKSurface.Create(new SKImageInfo(512, 288));
            var canvas = surface.Canvas;
            using var paint = new SKPaint { IsAntialias = true };
            using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 288),
                [top, bottom], null, SKShaderTileMode.Clamp);
            paint.Shader = sky;
            canvas.DrawRect(new SKRect(0, 0, 512, 288), paint);
            paint.Shader = null;
            paint.Color = new SKColor(255, 225, 167);
            canvas.DrawCircle(350, 87, 31, paint);
            paint.Color = new SKColor(52, 91, 103);
            canvas.DrawRect(new SKRect(0, 155, 512, 288), paint);
            using var headland = new SKPath();
            headland.MoveTo(0, 115); headland.LineTo(120, 135); headland.LineTo(214, 195);
            headland.LineTo(290, 230); headland.LineTo(512, 245); headland.LineTo(512, 288); headland.LineTo(0, 288);
            headland.Close();
            paint.Color = new SKColor(31, 51, 66);
            canvas.DrawPath(headland, paint);
            using var snapshot = surface.Snapshot();
            using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            return new FileVisualData(png.ToArray());
        }

        public ValueTask<FileVisualData?> GetAsync(FileVisualRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<FileVisualData?>(request.PreferThumbnail
                ? request.IsDirectory ? _folder : MediaPreviewRules.IsRaw(request.Path) ? _camera : _video
                : null);
    }

    private sealed class MediaLocations(string root) : IFileSystemProvider, IVolumeProvider, IQuickAccessProvider
    {
        public string GetPath(KnownFolderKind folder) => root;
        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, root, "Media")];
        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(root, "Media", "Media", DriveType.Fixed, true, 64L << 30, 40L << 30)];
        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var modified = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
            return ValueTask.FromResult(new DirectoryListing(path,
            [
                new(Path.Combine(path, "Coastal walk.mp4"), "Coastal walk.mp4", false, 184_000_000, modified, ".mp4"),
                new(Path.Combine(path, "Camera capture.nef"), "Camera capture.nef", false, 24_000_000, modified, ".nef"),
                new(Path.Combine(path, "Location photos"), "Location photos", true, 0, modified, ""),
                new(Path.Combine(path, "Field recording.wav"), "Field recording.wav", false, 4_200_000, modified, ".wav")
            ]));
        }
    }
}
