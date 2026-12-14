namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Implementations live in the UI project because Avalonia storage APIs are required.
/// </summary>
public interface IOsFileClipboard
{
    Task SetFilesAsync(IReadOnlyList<string> paths, ClipboardOperation operation, CancellationToken ct = default);

    Task<ClipboardContent?> ReadAsync(bool formatsOnly, CancellationToken ct = default);
}

public abstract record ClipboardContent
{
    public sealed record Files(IReadOnlyList<string> Paths, ClipboardOperation Operation) : ClipboardContent;
    public sealed record Text(string Value) : ClipboardContent;
    public sealed record Png(byte[] Bytes) : ClipboardContent;
}
