using HelixExplorer.Core.Localization;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HelixExplorer.Core.Preview;

public sealed record DocumentPackagePreview(string Label, string Text, byte[]? Cover = null, bool IsTruncated = false);

public static class DocumentPackageReader
{
    public const int MaxPackageBytes = 32 * 1024 * 1024;
    private const long MaxExpandedBytes = 64 * 1024 * 1024;
    private const int MaxXmlBytes = 2 * 1024 * 1024;
    private const int MaxCoverBytes = 8 * 1024 * 1024;
    private const int MaxEntries = 2048;
    private const int MaxTextLength = 24_000;

    private static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".docm", ".pptx", ".pptm", ".xlsx", ".xlsm", ".epub"
    };

    public static bool IsPackageExtension(string extension) => PackageExtensions.Contains(extension);

    public static bool IsLegacyExtension(string extension)
        => extension.ToLowerInvariant() is ".doc" or ".ppt" or ".xls";

    public static DocumentPackagePreview Read(string extension, byte[] bytes, CancellationToken cancellationToken = default, bool includeCover = true)
    {
        if (bytes.Length > MaxPackageBytes)
            throw new InvalidDataException("Document exceeds the preview size limit.");

        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxEntries || archive.Entries.Sum(entry => entry.Length) > MaxExpandedBytes)
            throw new InvalidDataException("Document exceeds the expanded-size limit.");

        var format = extension.ToLowerInvariant();
        if (format == ".epub")
            return ReadEpub(archive, cancellationToken, includeCover);

        var text = new StringBuilder();
        var label = format switch
        {
            ".docx" or ".docm" => ReadWord(archive, text, cancellationToken),
            ".pptx" or ".pptm" => ReadPresentation(archive, text, cancellationToken),
            ".xlsx" or ".xlsm" => ReadWorkbook(archive, text, cancellationToken),
            _ => throw new InvalidDataException("Document format is unavailable."),
        };

        if (text.Length == 0)
            throw new InvalidDataException("Document contains no previewable text.");
        return new(label, text.ToString().TrimEnd(), IsTruncated: text.Length >= MaxTextLength);
    }

    private static string ReadWord(ZipArchive archive, StringBuilder text, CancellationToken token)
    {
        var document = ReadXml(archive.GetEntry("word/document.xml"), token);
        foreach (var paragraph in Elements(document, "p"))
        {
            Append(text, string.Concat(Elements(paragraph, "t").Select(e => e.Value)));
            if (text.Length >= MaxTextLength) break;
        }
        return DomainStrings.Get("WordDocument");
    }

    private static string ReadPresentation(ZipArchive archive, StringBuilder text, CancellationToken token)
    {
        foreach (var slide in NumberedEntries(archive, "ppt/slides/slide"))
        {
            Append(text, DomainStrings.Format("Slide", EntryNumber(slide, "ppt/slides/slide")));
            foreach (var paragraph in Elements(ReadXml(slide, token), "p"))
            {
                Append(text, string.Concat(Elements(paragraph, "t").Select(e => e.Value)));
                if (text.Length >= MaxTextLength) break;
            }
            if (text.Length >= MaxTextLength) break;
        }
        return DomainStrings.Get("Presentation");
    }

    private static string ReadWorkbook(ZipArchive archive, StringBuilder text, CancellationToken token)
    {
        var strings = archive.GetEntry("xl/sharedStrings.xml") is { } shared
            ? Elements(ReadXml(shared, token), "si").Select(e => string.Concat(Elements(e, "t").Select(t => t.Value))).ToArray()
            : [];
        foreach (var sheet in NumberedEntries(archive, "xl/worksheets/sheet"))
        {
            Append(text, DomainStrings.Format("Sheet", EntryNumber(sheet, "xl/worksheets/sheet")));
            foreach (var row in Elements(ReadXml(sheet, token), "row"))
            {
                var cells = row.Elements().Where(e => e.Name.LocalName == "c").Select(cell => ReadCell(cell, strings));
                Append(text, string.Join("  |  ", cells));
                if (text.Length >= MaxTextLength) break;
            }
            if (text.Length >= MaxTextLength) break;
        }
        return DomainStrings.Get("Workbook");
    }

    private static string ReadCell(XElement cell, string[] sharedStrings)
    {
        var value = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
        if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index) && (uint)index < sharedStrings.Length)
            return sharedStrings[index];

        return value ?? string.Concat(Elements(cell, "t").Select(e => e.Value));
    }

    private static DocumentPackagePreview ReadEpub(ZipArchive archive, CancellationToken cancellationToken, bool includeCover)
    {
        var container = ReadXml(archive.GetEntry("META-INF/container.xml"), cancellationToken);
        var root = (string?)Elements(container, "rootfile").FirstOrDefault()?.Attribute("full-path");
        if (root is null || ResolveLocalPath(string.Empty, root) is not { } packagePath)
            throw new InvalidDataException("EPUB package is unavailable.");

        var package = ReadXml(archive.GetEntry(packagePath), cancellationToken);
        var title = Elements(package, "title").FirstOrDefault()?.Value;
        var author = Elements(package, "creator").FirstOrDefault()?.Value;
        var text = string.Join('\n', new[] { title, author }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var cover = includeCover ? ReadEpubCover(archive, package, packagePath, cancellationToken) : null;

        if (cover is null && text.Length == 0)
            throw new InvalidDataException("EPUB cover and metadata are unavailable.");
        return new(DomainStrings.Get("EPUBBook"), text.Length > MaxTextLength ? text[..MaxTextLength] : text, cover);
    }

    private static byte[]? ReadEpubCover(ZipArchive archive, XDocument package, string packagePath, CancellationToken token)
    {
        var coverId = (string?)Elements(package, "meta")
            .FirstOrDefault(e => (string?)e.Attribute("name") == "cover")?.Attribute("content");
        var coverItem = Elements(package, "item").FirstOrDefault(e =>
            ((string?)e.Attribute("properties"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("cover-image") == true
            || (coverId is not null && (string?)e.Attribute("id") == coverId));

        if ((string?)coverItem?.Attribute("href") is not { } href
            || ResolveLocalPath(packagePath, href) is not { } coverPath
            || archive.GetEntry(coverPath) is not { Length: > 0 and <= MaxCoverBytes } entry)
            return null;

        using var coverStream = entry.Open();
        var cover = new byte[(int)entry.Length];
        coverStream.ReadExactly(cover);
        token.ThrowIfCancellationRequested();
        return cover;
    }

    private static string? ResolveLocalPath(string packagePath, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') || path.Contains('\\') || path.StartsWith('/'))
            return null;
        var separator = packagePath.LastIndexOf('/');
        var joined = separator >= 0 ? packagePath[..(separator + 1)] + path : path;
        var parts = new List<string>();
        foreach (var part in Uri.UnescapeDataString(joined).Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                if (part.Contains(':') || part.Contains('\\')) return null;
                parts.Add(part);
            }
        }
        return string.Join('/', parts);
    }

    private static XDocument ReadXml(ZipArchiveEntry? entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry is null || entry.Length > MaxXmlBytes)
            throw new InvalidDataException("Document part is missing or exceeds the preview limit.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlBytes,
        });
        return XDocument.Load(reader);
    }

    private static IEnumerable<XElement> Elements(XContainer root, string localName)
        => root.Descendants().Where(e => e.Name.LocalName == localName);

    private static IEnumerable<ZipArchiveEntry> NumberedEntries(ZipArchive archive, string prefix)
        => archive.Entries.Where(entry => EntryNumber(entry, prefix) > 0).OrderBy(entry => EntryNumber(entry, prefix));

    private static int EntryNumber(ZipArchiveEntry entry, string prefix)
        => entry.FullName.StartsWith(prefix, StringComparison.Ordinal)
           && entry.FullName.EndsWith(".xml", StringComparison.Ordinal)
           && int.TryParse(entry.FullName.AsSpan(prefix.Length, entry.FullName.Length - prefix.Length - 4),
               NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static void Append(StringBuilder text, string value)
    {
        if (text.Length >= MaxTextLength || string.IsNullOrWhiteSpace(value)) return;
        var remaining = MaxTextLength - text.Length;
        text.Append(value.AsSpan(0, Math.Min(value.Length, remaining)));
        if (text.Length < MaxTextLength) text.AppendLine();
    }
}
