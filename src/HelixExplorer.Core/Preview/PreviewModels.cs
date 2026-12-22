namespace HelixExplorer.Core.Preview;

public enum PreviewContentKind
{
    Text,
    Code,
    Markdown,
    Json,
    Csv,
    Hex,
    Font,
    Image,
    DocumentText,
}

public enum CodeTokenKind
{
    Plain,
    Keyword,
    String,
    Comment,
    Number,
    Tag,
    Property,
}

public readonly record struct CodeToken(string Text, CodeTokenKind Kind);

public sealed record CodeLine(int LineNumber, string RawText, IReadOnlyList<CodeToken> Tokens);

public enum MarkdownBlockKind
{
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    BulletItem,
    Quote,
    CodeBlock,
    HorizontalRule,
}

public sealed record MarkdownBlock(MarkdownBlockKind Kind, string Text);

public sealed record JsonTreeNode(
    string Label,
    string ValueSummary,
    bool IsContainer,
    IReadOnlyList<JsonTreeNode> Children);

public sealed record CsvTableData(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool IsTruncated);

public sealed record StructuredPreviewDocument(
    PreviewContentKind Kind,
    string LanguageLabel,
    string EncodingName,
    string RawText,
    IReadOnlyList<CodeLine> Lines,
    IReadOnlyList<MarkdownBlock>? MarkdownBlocks = null,
    IReadOnlyList<JsonTreeNode>? JsonNodes = null,
    CsvTableData? CsvTable = null,
    string? FallbackNotice = null,
    bool IsTruncated = false);
