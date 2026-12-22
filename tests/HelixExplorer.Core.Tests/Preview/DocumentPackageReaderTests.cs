using System.IO.Compression;
using System.Text;
using System.Xml;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Tests.Preview;

public sealed class DocumentPackageReaderTests
{
    [Fact]
    public void Read_shouldExtractWordParagraphsWithoutReadingMacrosOrExternalRelationships()
    {
        var bytes = Package(("word/document.xml", "<document><p><t>Project Atlas</t><t> — brief</t></p><p><t>Review date</t></p></document>"),
            ("word/vbaProject.bin", "macro"),
            ("word/_rels/document.xml.rels", "<!DOCTYPE x SYSTEM 'https://example.invalid/external'>"));

        var preview = DocumentPackageReader.Read(".docm", bytes);

        preview.Label.Must().Be("Word document");
        preview.Text.Must().Be($"Project Atlas — brief{Environment.NewLine}Review date");
    }

    [Fact]
    public void Read_shouldExtractWorksheetValuesAndSharedStrings()
    {
        var bytes = Package(("xl/sharedStrings.xml", "<sst><si><t>Quarterly revenue</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet><row><c t='s'><v>0</v></c><c><f>REMOTE()</f><v>42</v></c></row></worksheet>"));

        var preview = DocumentPackageReader.Read(".xlsx", bytes);

        preview.Text.Must().Be($"Sheet 1{Environment.NewLine}Quarterly revenue  |  42");
    }

    [Fact]
    public void Read_shouldExtractPresentationSlidesInNumericalOrder()
    {
        var bytes = Package(("ppt/slides/slide10.xml", "<slide><p><t>Delivery</t></p></slide>"),
            ("ppt/slides/slide2.xml", "<slide><p><t>Planning</t></p></slide>"));

        var preview = DocumentPackageReader.Read(".pptx", bytes);

        preview.Text.Must().Be($"Slide 2{Environment.NewLine}Planning{Environment.NewLine}Slide 10{Environment.NewLine}Delivery");
    }

    [Fact]
    public void Read_shouldResolveTheLocalEpubCover()
    {
        var bytes = Package(("META-INF/container.xml", "<container><rootfile full-path='OEBPS/content.opf'/></container>"),
            ("OEBPS/content.opf", "<package><metadata><title>Field guide</title><creator>Atlas team</creator></metadata><manifest><item id='c' href='images/cover.png' properties='cover-image'/></manifest></package>"),
            ("OEBPS/images/cover.png", "cover bytes"));

        var preview = DocumentPackageReader.Read(".epub", bytes);

        preview.Text.Must().Be("Field guide\nAtlas team");
        preview.Cover.Must().BeEquivalentTo(Encoding.UTF8.GetBytes("cover bytes"));
    }

    [Fact]
    public void Read_shouldIgnoreRemoteEpubCoverReferences()
    {
        var bytes = Package(("META-INF/container.xml", "<container><rootfile full-path='content.opf'/></container>"),
            ("content.opf", "<package><metadata><title>Field guide</title></metadata><manifest><item id='c' href='https://example.invalid/cover.png' properties='cover-image'/></manifest></package>"));

        var preview = DocumentPackageReader.Read(".epub", bytes);

        (preview.Cover is null).Must().BeTrue();
        preview.Text.Must().Be("Field guide");
    }

    [Fact]
    public void Read_shouldRejectExternalXmlEntities()
    {
        var bytes = Package(("word/document.xml", "<!DOCTYPE document [<!ENTITY ext SYSTEM 'file:///secret'>]><document><p><t>&ext;</t></p></document>"));

        var error = Record.Exception(() => DocumentPackageReader.Read(".docx", bytes));

        (error is XmlException).Must().BeTrue();
    }

    [Fact]
    public void Read_shouldRejectAnOversizedXmlPart()
    {
        var bytes = Package(("word/document.xml", "<document>" + new string('a', 2 * 1024 * 1024) + "</document>"));

        var error = Record.Exception(() => DocumentPackageReader.Read(".docx", bytes));

        (error is InvalidDataException).Must().BeTrue();
    }

    [Fact]
    public void Read_shouldBoundExtractedText()
    {
        var bytes = Package(("word/document.xml", "<document><p><t>" + new string('a', 25_000) + "</t></p></document>"));

        var preview = DocumentPackageReader.Read(".docx", bytes);

        preview.IsTruncated.Must().BeTrue();
        preview.Text.Length.Must().BeLessThanOrEqualTo(24_000);
    }

    [Fact]
    public async Task FindSnippetAsync_shouldUseDocumentTextExtraction()
    {
        var root = Directory.CreateTempSubdirectory("helix-document-");
        try
        {
            var path = Path.Combine(root.FullName, "brief.docx");
            await File.WriteAllBytesAsync(path, Package(("word/document.xml", "<document><p><t>Project Atlas</t></p></document>")));

            var match = await FileContentSearcher.FindSnippetAsync(path, "Atlas", 1_000_000);

            match.Must().NotBeNull();
            match!.Text.Must().Be("Project Atlas");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] Package(params (string Path, string Contents)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry(file.Path).Open();
                entry.Write(Encoding.UTF8.GetBytes(file.Contents));
            }
        }
        return stream.ToArray();
    }
}
