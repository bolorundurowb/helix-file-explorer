using System.Runtime.CompilerServices;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.FileSystem;

public interface IFileSystemProvider
{
    ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default);

    ValueTask<SearchResult> SearchRecursiveAsync(
        string path,
        string query,
        SearchOptions options,
        CancellationToken cancellationToken = default);

    async IAsyncEnumerable<SearchBatch> StreamSearchRecursiveAsync(
        string path,
        string query,
        SearchOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var parsed = SearchQueryParser.Parse(query);
        var result = await SearchRecursiveAsync(path, query, options, cancellationToken).ConfigureAwait(false);
        var items = result.Entries
            .Select(e => new SearchMatchItem(
                e,
                new SearchMatchContext(
                    ContentSnippet: null,
                    LineNumber: null,
                    NameHighlights: SearchMatchHighlighter.FindNameHighlights(e.Name, parsed),
                    ParentDirectory: Path.GetDirectoryName(e.FullPath))))
            .ToList();
        yield return new SearchBatch(items, items.Count, UnreadableCount: 0, result.Capped, IsFinal: true);
    }

    StringComparer PathComparer => StringComparer.Ordinal;

    bool IsValidFileName(string name)
        => !string.IsNullOrWhiteSpace(name) && name != "." && name != ".."
           && name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    bool IsApplicationBundle(string path) => false;

    string ResolvePath(string path);

    string ExpandPathVariables(string path) => path;

    bool DirectoryExists(string path);

    bool FileExists(string path);
}
