namespace HelixExplorer.Core.Preview;

public interface IMediaPreviewProvider
{
    Task<IMediaPreviewSession?> OpenAsync(string path, CancellationToken cancellationToken);
}

/// <summary>A paused, local media session owned by a single preview.</summary>
public interface IMediaPreviewSession : IDisposable
{
    TimeSpan Duration { get; }
    Task<MediaPlaybackState> GetStateAsync();
    Task<bool> PlayAsync();
    Task<bool> PauseAsync();
    Task<bool> SeekAsync(TimeSpan position);
}

public readonly record struct MediaPlaybackState(TimeSpan Position, bool IsPlaying, bool IsUnavailable = false);

public static class MediaPreviewRules
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".webm", ".wmv", ".mpeg", ".mpg", ".3gp", ".mts", ".m2ts"
    };

    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".rw2", ".orf", ".pef", ".srw"
    };

    public static bool IsAudio(string path) => AudioExtensions.Contains(Path.GetExtension(path));
    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    public static bool IsRaw(string path) => RawExtensions.Contains(Path.GetExtension(path));
}
