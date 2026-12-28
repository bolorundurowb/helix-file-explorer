using HelixExplorer.Core.Localization;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace HelixExplorer.Core.Preview;

public static class StructuredPreviewParser
{
    public const int MaxTextBytes = 64 * 1024;
    public const int MaxHexBytes = 4 * 1024;
    public const int MaxLines = 1_000;
    public const int MaxJsonNodes = 1_500;
    public const int MaxCsvRows = 200;
    public const int MaxCsvColumns = 32;

    private static readonly Dictionary<string, string> CodeLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#",
        [".ts"] = "TypeScript",
        [".tsx"] = "TSX",
        [".js"] = "JavaScript",
        [".jsx"] = "JSX",
        [".py"] = "Python",
        [".rs"] = "Rust",
        [".go"] = "Go",
        [".java"] = "Java",
        [".kt"] = "Kotlin",
        [".c"] = "C",
        [".cpp"] = "C++",
        [".h"] = "C/C++ Header",
        [".hpp"] = "C++ Header",
        [".css"] = "CSS",
        [".html"] = "HTML",
        [".htm"] = "HTML",
        [".sql"] = "SQL",
        [".sh"] = "Shell",
        [".ps1"] = "PowerShell",
        [".bat"] = "Batch",
        [".csproj"] = "XML",
        [".props"] = "XML",
        [".targets"] = "XML",
        [".axaml"] = "XAML",
        [".xaml"] = "XAML",
        [".xml"] = "XML",
        [".yaml"] = "YAML",
        [".yml"] = "YAML",
        [".toml"] = "TOML",
        [".ini"] = "INI",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "bool", "break", "byte", "case", "catch", "char",
        "class", "const", "continue", "decimal", "def", "default", "delegate", "do", "double",
        "elif", "else", "enum", "event", "export", "extends", "extern", "false", "finally",
        "float", "fn", "for", "foreach", "from", "func", "function", "get", "if", "implements",
        "import", "in", "init", "int", "interface", "internal", "is", "let", "long", "match",
        "mut", "namespace", "new", "null", "object", "override", "package", "params", "partial",
        "private", "protected", "pub", "public", "readonly", "record", "ref", "return", "sealed",
        "select", "set", "short", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "type", "typeof", "uint", "ulong", "unchecked", "unsafe", "use", "using", "val",
        "var", "virtual", "void", "where", "while", "yield",
    };

    public static bool IsFontExtension(string extension)
        => extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase)
           || extension.Equals(".otf", StringComparison.OrdinalIgnoreCase);

    public static (string Text, string EncodingName) DecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes[3..]), "UTF-8 BOM");

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes[2..]), "UTF-16 LE");

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(bytes[2..]), "UTF-16 BE");

        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var text = utf8Strict.GetString(bytes);
            var isAscii = true;
            foreach (var b in bytes)
            {
                if (b > 0x7F)
                {
                    isAscii = false;
                    break;
                }
            }

            return (text, isAscii ? "ASCII" : "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), "Latin-1");
        }
    }

    public static bool LooksBinary(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
            return false;

        // UTF-16 BOM files contain null bytes legitimately.
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            return false;

        var sampleLength = Math.Min(bytes.Length, 1024);
        var controlCount = 0;
        for (var i = 0; i < sampleLength; i++)
        {
            var b = bytes[i];
            if (b == 0)
                return true;
            if (b < 0x09 || (b > 0x0D && b < 0x20))
                controlCount++;
        }

        return controlCount * 10 > sampleLength;
    }

    public static StructuredPreviewDocument Parse(string fileName, ReadOnlySpan<byte> bytes)
    {
        var extension = Path.GetExtension(fileName);

        if (LooksBinary(bytes))
            return BuildHexDocument(bytes);

        var (rawText, encodingName) = DecodeText(bytes);
        if (rawText.Contains('\0'))
            return BuildHexDocument(bytes);

        if (extension.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            var lines = BuildLines(rawText, "Markdown", out var truncated);
            var blocks = ParseMarkdownBlocks(rawText);
            return new StructuredPreviewDocument(
                PreviewContentKind.Markdown,
                "Markdown",
                encodingName,
                rawText,
                lines,
                MarkdownBlocks: blocks,
                IsTruncated: truncated);
        }

        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var lines = BuildLines(rawText, "JSON", out var truncated);
            var nodes = TryParseJsonTree(rawText, out var error);
            if (nodes is not null)
            {
                return new StructuredPreviewDocument(
                    PreviewContentKind.Json,
                    "JSON",
                    encodingName,
                    rawText,
                    lines,
                    JsonNodes: nodes,
                    IsTruncated: truncated);
            }

            return new StructuredPreviewDocument(
                PreviewContentKind.Text,
                DomainStrings.Get("JSONPlainText"),
                encodingName,
                rawText,
                lines,
                FallbackNotice: DomainStrings.Format("MalformedJSONShowingPlainText", error),
                IsTruncated: truncated);
        }

        if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var lines = BuildLines(rawText, "CSV", out var truncated);
            var table = TryParseCsv(rawText);
            if (table is not null && table.Headers.Count > 0)
            {
                return new StructuredPreviewDocument(
                    PreviewContentKind.Csv,
                    "CSV",
                    encodingName,
                    rawText,
                    lines,
                    CsvTable: table,
                    IsTruncated: truncated || table.IsTruncated);
            }

            return new StructuredPreviewDocument(
                PreviewContentKind.Text,
                DomainStrings.Get("CSVPlainText"),
                encodingName,
                rawText,
                lines,
                FallbackNotice: DomainStrings.Get("CouldNotParseTabularColumnsShowingPlainText"),
                IsTruncated: truncated);
        }

        if (CodeLanguages.TryGetValue(extension, out var language))
        {
            string? notice = null;
            if (language is "XML" or "XAML")
                notice = ValidateSafeXml(rawText);

            var lines = BuildLines(rawText, language, out var truncated);
            return new StructuredPreviewDocument(
                PreviewContentKind.Code,
                language,
                encodingName,
                rawText,
                lines,
                FallbackNotice: notice,
                IsTruncated: truncated);
        }

        var plainLines = BuildLines(rawText, "Plain text", out var plainTruncated);
        return new StructuredPreviewDocument(
            PreviewContentKind.Text,
            DomainStrings.Get("PlainText"),
            encodingName,
            rawText,
            plainLines,
            IsTruncated: plainTruncated);
    }

    public static StructuredPreviewDocument BuildHexDocument(ReadOnlySpan<byte> bytes)
    {
        var count = Math.Min(bytes.Length, MaxHexBytes);
        var truncated = bytes.Length > MaxHexBytes;
        var sb = new StringBuilder(count * 4);
        var lines = new List<CodeLine>((count + 15) / 16);

        var lineNumber = 1;
        for (var offset = 0; offset < count; offset += 16)
        {
            var rowLen = Math.Min(16, count - offset);
            var lineBuilder = new StringBuilder(78);
            lineBuilder.Append(offset.ToString("X8"));
            lineBuilder.Append("  ");

            for (var i = 0; i < 16; i++)
            {
                if (i == 8)
                    lineBuilder.Append(' ');

                if (i < rowLen)
                {
                    lineBuilder.Append(bytes[offset + i].ToString("X2"));
                    lineBuilder.Append(' ');
                }
                else
                {
                    lineBuilder.Append("   ");
                }
            }

            lineBuilder.Append(" |");
            for (var i = 0; i < rowLen; i++)
            {
                var b = bytes[offset + i];
                lineBuilder.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
            }

            lineBuilder.Append('|');
            var rowText = lineBuilder.ToString();
            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(rowText);

            lines.Add(new CodeLine(lineNumber++, rowText, [new CodeToken(rowText, CodeTokenKind.Plain)]));
        }

        return new StructuredPreviewDocument(
            PreviewContentKind.Hex,
            DomainStrings.Get("HexDump"),
            DomainStrings.Get("Binary"),
            sb.ToString(),
            lines,
            IsTruncated: truncated);
    }

    public static IReadOnlyList<int> FindMatchingLines(IReadOnlyList<CodeLine> lines, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || lines.Count == 0)
            return [];

        var matches = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].RawText.Contains(query, StringComparison.OrdinalIgnoreCase))
                matches.Add(lines[i].LineNumber);
        }

        return matches;
    }

    private static string? ValidateSafeXml(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = MaxTextBytes,
            };
            using var stringReader = new StringReader(xml);
            using var reader = XmlReader.Create(stringReader, settings);
            while (reader.Read()) { }
            return null;
        }
        catch (XmlException ex)
        {
            return DomainStrings.Format("XMLWarningLineShowingSafeText", ex.LineNumber);
        }
    }

    private static List<JsonTreeNode>? TryParseJsonTree(string json, out string error)
    {
        error = string.Empty;
        try
        {
            var options = new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            };
            using var doc = JsonDocument.Parse(json, options);
            var remaining = MaxJsonNodes;
            var root = BuildJsonNode("$", doc.RootElement, ref remaining);
            return [root];
        }
        catch (JsonException ex)
        {
            error = DomainStrings.Format("Line2", ex.LineNumber + 1);
            return null;
        }
    }

    private static JsonTreeNode BuildJsonNode(string label, JsonElement element, ref int remaining)
    {
        if (remaining <= 0)
            return new JsonTreeNode(label, DomainStrings.Get("Truncated"), false, []);

        remaining--;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var children = new List<JsonTreeNode>();
                var count = 0;
                foreach (var prop in element.EnumerateObject())
                {
                    count++;
                    if (remaining <= 0)
                    {
                        children.Add(new JsonTreeNode("…", DomainStrings.Get("MorePropertiesOmitted"), false, []));
                        break;
                    }

                    children.Add(BuildJsonNode(prop.Name, prop.Value, ref remaining));
                }

                return new JsonTreeNode(label, $"{{ {count} }}", true, children);
            }
            case JsonValueKind.Array:
            {
                var children = new List<JsonTreeNode>();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (remaining <= 0)
                    {
                        children.Add(new JsonTreeNode("…", DomainStrings.Get("MoreItemsOmitted"), false, []));
                        break;
                    }

                    children.Add(BuildJsonNode($"[{index}]", item, ref remaining));
                    index++;
                }

                return new JsonTreeNode(label, $"[ {index} ]", true, children);
            }
            case JsonValueKind.String:
                return new JsonTreeNode(label, $"\"{element.GetString()}\"", false, []);
            case JsonValueKind.Number:
                return new JsonTreeNode(label, element.GetRawText(), false, []);
            case JsonValueKind.True:
                return new JsonTreeNode(label, "true", false, []);
            case JsonValueKind.False:
                return new JsonTreeNode(label, "false", false, []);
            case JsonValueKind.Null:
                return new JsonTreeNode(label, "null", false, []);
            default:
                return new JsonTreeNode(label, element.GetRawText(), false, []);
        }
    }

    private static CsvTableData? TryParseCsv(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var truncated = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"' && field.Length == 0)
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    if (currentRow.Count < MaxCsvColumns)
                        currentRow.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;

                    if (currentRow.Count < MaxCsvColumns)
                        currentRow.Add(field.ToString());
                    field.Clear();

                    if (currentRow.Count > 1 || (currentRow.Count == 1 && currentRow[0].Length > 0))
                        rows.Add(currentRow);

                    currentRow = [];
                    if (rows.Count > MaxCsvRows)
                    {
                        truncated = true;
                        break;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (!truncated && (field.Length > 0 || currentRow.Count > 0))
        {
            if (currentRow.Count < MaxCsvColumns)
                currentRow.Add(field.ToString());
            if (currentRow.Count > 1 || (currentRow.Count == 1 && currentRow[0].Length > 0))
                rows.Add(currentRow);
        }

        if (rows.Count == 0)
            return null;

        var headers = rows[0];
        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, rows.Count - 1));
        for (var r = 1; r < rows.Count; r++)
        {
            var normalized = new string[headers.Count];
            for (var c = 0; c < headers.Count; c++)
                normalized[c] = c < rows[r].Count ? rows[r][c] : string.Empty;
            dataRows.Add(normalized);
        }

        return new CsvTableData(headers, dataRows, truncated);
    }

    private static List<MarkdownBlock> ParseMarkdownBlocks(string markdown)
    {
        var blocks = new List<MarkdownBlock>();
        var rawLines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var inFence = false;
        var fenceBuffer = new StringBuilder();
        var paragraphBuffer = new StringBuilder();

        void FlushParagraph()
        {
            if (paragraphBuffer.Length == 0)
                return;
            blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, StripInlineMarkdown(paragraphBuffer.ToString().Trim())));
            paragraphBuffer.Clear();
        }

        var count = Math.Min(rawLines.Length, MaxLines);
        for (var i = 0; i < count; i++)
        {
            var line = rawLines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (inFence)
                {
                    blocks.Add(new MarkdownBlock(MarkdownBlockKind.CodeBlock, fenceBuffer.ToString().TrimEnd()));
                    fenceBuffer.Clear();
                    inFence = false;
                }
                else
                {
                    inFence = true;
                }

                continue;
            }

            if (inFence)
            {
                if (fenceBuffer.Length > 0)
                    fenceBuffer.Append('\n');
                fenceBuffer.Append(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.HorizontalRule, string.Empty));
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading3, StripInlineMarkdown(trimmed[4..].Trim())));
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading2, StripInlineMarkdown(trimmed[3..].Trim())));
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading1, StripInlineMarkdown(trimmed[2..].Trim())));
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Quote, StripInlineMarkdown(trimmed[2..].Trim())));
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal)
                || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.BulletItem, StripInlineMarkdown(trimmed[2..].Trim())));
                continue;
            }

            if (paragraphBuffer.Length > 0)
                paragraphBuffer.Append(' ');
            paragraphBuffer.Append(trimmed);
        }

        if (inFence && fenceBuffer.Length > 0)
            blocks.Add(new MarkdownBlock(MarkdownBlockKind.CodeBlock, fenceBuffer.ToString().TrimEnd()));
        FlushParagraph();
        return blocks;
    }

    private static string StripInlineMarkdown(string text)
    {
        // Strip basic inline emphasis and link syntax locally without fetching any URLs or HTML.
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '!' && i + 1 < text.Length && text[i + 1] == '[')
            {
                // Replace remote/local image syntax ![alt](url) with "[Image: alt]" so nothing is fetched.
                var closeBracket = text.IndexOf(']', i + 2);
                var closeParen = closeBracket > 0 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '('
                    ? text.IndexOf(')', closeBracket + 2)
                    : -1;
                if (closeParen > closeBracket)
                {
                    var alt = text[(i + 2)..closeBracket];
                    sb.Append(string.IsNullOrWhiteSpace(alt) ? "[Image]" : $"[Image: {alt}]");
                    i = closeParen;
                    continue;
                }
            }

            if (ch == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                var closeParen = closeBracket > 0 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '('
                    ? text.IndexOf(')', closeBracket + 2)
                    : -1;
                if (closeParen > closeBracket)
                {
                    sb.Append(text[(i + 1)..closeBracket]);
                    i = closeParen;
                    continue;
                }
            }

            if (ch is '*' or '_' or '`')
                continue;

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static List<CodeLine> BuildLines(string text, string language, out bool truncated)
    {
        var split = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        truncated = split.Length > MaxLines;
        var count = Math.Min(split.Length, MaxLines);
        var result = new List<CodeLine>(count);
        for (var i = 0; i < count; i++)
        {
            var raw = split[i];
            var tokens = TokenizeLine(raw, language);
            result.Add(new CodeLine(i + 1, raw, tokens));
        }

        return result;
    }

    private static List<CodeToken> TokenizeLine(string line, string language)
    {
        if (string.IsNullOrEmpty(line))
            return [];

        if (language is "Plain text" or "CSV")
            return [new CodeToken(line, CodeTokenKind.Plain)];

        var tokens = new List<CodeToken>();
        var i = 0;
        var n = line.Length;

        while (i < n)
        {
            var ch = line[i];

            // Line comments
            if ((ch == '/' && i + 1 < n && line[i + 1] == '/')
                || (ch == '#' && language is "Python" or "YAML" or "Shell" or "PowerShell" or "TOML" or "INI")
                || (ch == '-' && i + 1 < n && line[i + 1] == '-' && language == "SQL"))
            {
                tokens.Add(new CodeToken(line[i..], CodeTokenKind.Comment));
                break;
            }

            // XML/HTML tags
            if (ch == '<' && language is "XML" or "XAML" or "HTML")
            {
                var close = line.IndexOf('>', i + 1);
                if (close > i)
                {
                    tokens.Add(new CodeToken(line[i..(close + 1)], CodeTokenKind.Tag));
                    i = close + 1;
                    continue;
                }
            }

            // Quoted strings
            if (ch is '"' or '\'')
            {
                var start = i++;
                while (i < n)
                {
                    if (line[i] == '\\' && i + 1 < n)
                    {
                        i += 2;
                        continue;
                    }

                    if (line[i] == ch)
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                tokens.Add(new CodeToken(line[start..i], CodeTokenKind.String));
                continue;
            }

            // Numbers
            if (char.IsDigit(ch))
            {
                var start = i++;
                while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] is '.' or '_'))
                    i++;
                tokens.Add(new CodeToken(line[start..i], CodeTokenKind.Number));
                continue;
            }

            // Identifiers / Keywords / YAML keys
            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i++;
                while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] is '_' or '-'))
                    i++;
                var word = line[start..i];
                if (language == "YAML" && i < n && line[i] == ':')
                    tokens.Add(new CodeToken(word, CodeTokenKind.Property));
                else if (Keywords.Contains(word))
                    tokens.Add(new CodeToken(word, CodeTokenKind.Keyword));
                else
                    tokens.Add(new CodeToken(word, CodeTokenKind.Plain));
                continue;
            }

            // Punctuation / whitespace run
            var plainStart = i++;
            while (i < n && !char.IsLetterOrDigit(line[i]) && line[i] is not ('"' or '\'' or '/' or '#' or '<' or '_'))
                i++;
            tokens.Add(new CodeToken(line[plainStart..i], CodeTokenKind.Plain));
        }

        return tokens;
    }
}
