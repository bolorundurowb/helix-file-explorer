using System.Text;
using HelixExplorer.Core.Filtering;
using HelixExplorer.Core.Preview;
using System.Xml;

namespace HelixExplorer.Core.Search;

public static class FileContentSearcher
{
    public const int DefaultMaxSnippetLength = 120;

    public static bool IsSearchableExtension(string? extension)
        => !string.IsNullOrEmpty(extension)
           && (TextFileClassifier.IsLikelyTextExtension(extension) || DocumentPackageReader.IsPackageExtension(extension));

    public static async Task<bool> ContainsAsync(
        string path,
        string query,
        long maxBytes,
        CancellationToken cancellationToken)
        => await FindSnippetAsync(path, query, maxBytes, DefaultMaxSnippetLength, cancellationToken)
            .ConfigureAwait(false) is not null;

    /// <summary>
    /// Searches a text file up to <paramref name="maxBytes"/> and returns a single bounded,
    /// whitespace-normalised snippet around the first case-insensitive hit, or null if unmatched,
    /// oversized or binary.
    /// </summary>
    public static async Task<ContentMatchSnippet?> FindSnippetAsync(
        string path,
        string query,
        long maxBytes,
        int maxSnippetLength = DefaultMaxSnippetLength,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || GlobMatcher.HasGlobMetacharacters(query))
            return null;

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (stream.Length == 0 || stream.Length > maxBytes)
            return null;

        var extension = Path.GetExtension(path);
        var isPackage = DocumentPackageReader.IsPackageExtension(extension);
        if (isPackage && stream.Length > DocumentPackageReader.MaxPackageBytes)
            return null;

        var length = (int)Math.Min(stream.Length, maxBytes);
        var buffer = new byte[length];
        var read = await stream.ReadAtLeastAsync(buffer, length, false, cancellationToken).ConfigureAwait(false);
        string text;
        if (isPackage)
        {
            try
            {
                if (read != buffer.Length) return null;
                text = DocumentPackageReader.Read(extension, buffer, cancellationToken, includeCover: false).Text;
            }
            catch (Exception ex) when (ex is InvalidDataException or XmlException or NotSupportedException or OverflowException)
            {
                return null;
            }
        }
        else
        {
            if (read <= 0 || TextFileClassifier.LooksBinary(buffer.AsSpan(0, read)))
                return null;
            text = Encoding.UTF8.GetString(buffer, 0, read);
        }
        var matchIndex = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (matchIndex < 0)
            return null;

        var lineNumber = 1;
        for (var i = 0; i < matchIndex; i++)
        {
            if (text[i] == '\n')
                lineNumber++;
        }

        var budget = Math.Max(24, maxSnippetLength);
        var halfContext = Math.Max(8, (budget - query.Length) / 2);
        var start = Math.Max(0, matchIndex - halfContext);
        var end = Math.Min(text.Length, matchIndex + query.Length + halfContext);

        // Snap to line boundaries when nearby so snippets read naturally.
        var lineStart = text.LastIndexOf('\n', Math.Max(0, matchIndex - 1));
        if (lineStart >= 0 && matchIndex - (lineStart + 1) <= halfContext)
            start = lineStart + 1;

        var lineEnd = text.IndexOf('\n', matchIndex);
        if (lineEnd >= 0 && lineEnd - matchIndex <= query.Length + halfContext)
            end = lineEnd;

        var slice = text[start..end].Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        if (slice.Length > budget)
            slice = slice[..budget].TrimEnd();

        var prefix = start > 0 && (lineStart < 0 || start > lineStart + 1) ? "…" : string.Empty;
        var suffix = end < text.Length && (lineEnd < 0 || end < lineEnd) ? "…" : string.Empty;
        return new ContentMatchSnippet($"{prefix}{slice}{suffix}", lineNumber);
    }
}
