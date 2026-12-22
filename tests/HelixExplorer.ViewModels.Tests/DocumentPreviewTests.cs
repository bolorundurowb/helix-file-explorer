using System.Text;
using System.IO.Compression;
using HelixExplorer.Core.Preview;
using SkiaSharp;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class DocumentPreviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void QuickPreview_shouldNavigateZoomAndClearDocuments(ThemeMode theme)
    {
        HeadlessSession.WithIsolatedTheme(async themes =>
        {
            themes.ApplyTheme(theme);
            var provider = new AvaloniaFilePreviewProvider(new FixtureSource(), NullLogger<AvaloniaFilePreviewProvider>.Instance);
            var window = new FilePreviewWindow(provider, ["Field-notes.pdf", "Protected.pdf", "Broken.pdf"], 0, _ => { });
            try
            {
                window.Show();
                var status = window.FindControl<TextBlock>("PreviewStatus")!;
                var control = window.FindControl<PdfPreviewControl>("PdfPreview")!;
                await WaitUntilAsync(() => status.Text != "Loading preview…");
                status.Text.Must().Be("Field-notes.pdf");
                control.IsVisible.Must().BeTrue();
                var model = (HelixExplorer.ViewModels.PdfPreviewViewModel)control.DataContext!;
                model.PageCount.Must().Be(2);
                model.Image.Must().NotBeNull();
                window.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentPreview-{theme}-680-after"));

                var next = control.FindControl<Button>("NextPage")!;
                next.Focus();
                window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
                await WaitUntilAsync(() => model.PageIndex == 1);
                model.PageLabel.Must().Be("Page 2 / 2");
                next.IsEnabled.Must().BeFalse();
                var zoom = control.FindControl<Button>("ZoomIn")!;
                zoom.Command!.Execute(null);
                model.Zoom.Must().BeGreaterThan(1);
                zoom.Focus();
                window.Width = 460;
                window.Height = 360;
                window.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentPreviewCompact-{theme}-460-after"));

                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                await WaitUntilAsync(() => !control.IsVisible && status.Text != "Loading preview…");
                model.Image.Must().BeNull();
                status.Text.Must().Be("This document is protected, damaged or exceeds preview limits.");
                window.FindControl<Button>("OpenFileButton")!.IsVisible.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentPreviewProtected-{theme}-460-after"));

                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                await WaitUntilAsync(() => status.Text != "Loading preview…");
                control.IsVisible.Must().BeFalse();
                status.Text.Must().Be("This document is protected, damaged or exceeds preview limits.");
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Inspector_shouldDisplayPdfPageAndClearWhenFileChanges(ThemeMode theme)
    {
        output.WriteLine(HeadlessScreenshot.Capture($"DocumentInspector-{theme}-1200-after",
            new PixelSize(1200, 720), theme, services =>
            {
                services.AddSingleton<IFileSystemProvider, FixtureFileSystem>();
                services.AddSingleton<IFilePreviewSource, FixtureSource>();
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Studio", "Project Atlas"));
                await pane.RefreshAsync();
                pane.UpdateSelection([pane.Entries.Single(e => e.Name == "Field-notes.pdf")]);
                vm.PreviewPane.PaneWidth = 320;
                vm.TogglePreviewPaneCommand.Execute(null);
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                vm.PreviewPane.HasPdf.Must().BeTrue();
                var model = vm.PreviewPane.Pdf!;
                window.UpdateLayout();
                var pdf = window.GetVisualDescendants().OfType<PdfPreviewControl>().First(c => c.IsEffectivelyVisible);
                pdf.FindControl<Button>("NextPage")!.Command!.Execute(null);
                await WaitUntilAsync(() => model.PageIndex == 1);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentInspector-{theme}-1200-after"));
                pane.UpdateSelection([pane.Entries.Single(e => e.Name == "Broken.pdf")]);
                await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
                vm.PreviewPane.HasPdf.Must().BeFalse();
                vm.PreviewPane.IsUnavailable.Must().BeTrue();
                model.Image.Must().BeNull();
            }));
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void QuickPreview_shouldShowOfficeTextAndEpubCover(ThemeMode theme)
    {
        HeadlessSession.WithIsolatedTheme(async themes =>
        {
            themes.ApplyTheme(theme);
            var source = new FixtureSource();
            var provider = new AvaloniaFilePreviewProvider(source, NullLogger<AvaloniaFilePreviewProvider>.Instance);
            var window = new FilePreviewWindow(provider, ["Project-brief.docx", "Field-guide.epub"], 0, _ => { });
            try
            {
                window.Show();
                var rich = window.FindControl<RichPreviewControl>("RichPreview")!;
                await WaitUntilAsync(() => rich.IsVisible);
                rich.Document!.Kind.Must().Be(PreviewContentKind.DocumentText);
                rich.Document.RawText.Contains("Project Atlas").Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentOffice-{theme}-680-after"));

                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                var cover = window.FindControl<Image>("PreviewImage")!;
                await WaitUntilAsync(() => cover.IsVisible && cover.Source is not null);
                rich.IsVisible.Must().BeFalse();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"DocumentEpub-{theme}-680-after"));

                var pdfThumbnail = await provider.LoadDocumentThumbnailAsync("Field-notes.pdf", 128, CancellationToken.None);
                var epubThumbnail = await provider.LoadDocumentThumbnailAsync("Field-guide.epub", 128, CancellationToken.None);
                using var pdf = SKBitmap.Decode(pdfThumbnail!);
                using var book = SKBitmap.Decode(epubThumbnail!);
                Math.Max(pdf.Width, pdf.Height).Must().Be(128);
                Math.Max(book.Width, book.Height).Must().Be(128);
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

    [Fact]
    public void QuickPreview_shouldDiscardASupersededPdfRead()
    {
        HeadlessSession.RunOnUiThread(async () =>
        {
            var source = new FixtureSource();
            var provider = new AvaloniaFilePreviewProvider(source, NullLogger<AvaloniaFilePreviewProvider>.Instance);
            var window = new FilePreviewWindow(provider, ["Slow.pdf", "Field-notes.pdf"], 0);
            try
            {
                window.Show();
                await source.SlowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                var preview = window.FindControl<PdfPreviewControl>("PdfPreview")!;
                await WaitUntilAsync(() => preview.IsVisible);
                var latest = preview.DataContext;
                source.SlowResult.SetResult(CreatePdf());
                await source.SlowFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Yield();
                preview.DataContext.Must().Be(latest);
                window.FindControl<TextBlock>("FileName")!.Text.Must().Be("Field-notes.pdf");
            }
            finally
            {
                source.SlowResult.TrySetResult(CreatePdf());
                window.Close();
            }
            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Grid_shouldRenderFirstPageAndBookCoverThumbnails(ThemeMode theme)
    {
        output.WriteLine(HeadlessScreenshot.Capture($"DocumentGrid-{theme}-1000-after",
            new PixelSize(1000, 620), theme, services =>
            {
                services.AddSingleton<IFileSystemProvider>(new FixtureFileSystem(includeAll: true));
                services.AddSingleton<IFilePreviewSource, FixtureSource>();
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Studio", "Project Atlas"));
                await pane.RefreshAsync();
                pane.ViewMode = LayoutMode.Grid;
                pane.ThumbnailSize = 128;
                var pdf = pane.Entries.Single(e => e.Name == "Field-notes.pdf");
                var epub = pane.Entries.Single(e => e.Name == "Field-guide.epub");
                await WaitUntilAsync(() => pdf.EntryImage is not null && epub.EntryImage is not null);
                pdf.EntryImage!.PixelSize.Height.Must().Be(128);
                epub.EntryImage!.PixelSize.Height.Must().Be(128);
            }));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
            await Task.Delay(20);
        condition().Must().BeTrue();
    }

    internal static byte[] CreatePdf()
    {
        string[] contents =
        [
            "0.12 0.20 0.31 rg 0 540 520 200 re f 0.03 0.62 0.68 rg 0 530 520 10 re f 1 1 1 rg BT /F1 16 Tf 48 690 Td (PROJECT ATLAS) Tj /F1 42 Tf 0 -65 Td (Field notes) Tj /F1 23 Tf 0 -36 Td (December 2026) Tj ET 0.12 0.20 0.31 rg BT /F1 27 Tf 48 470 Td (Project overview) Tj /F1 18 Tf 0 -42 Td (Research and planning) Tj 0 -58 Td (Implementation) Tj 0 -58 Td (Review and delivery) Tj ET 0.03 0.62 0.68 rg 48 397 424 3 re f 48 339 424 3 re f 48 281 424 3 re f 0.45 0.51 0.60 rg BT /F1 17 Tf 48 75 Td (INTERNAL BRIEF   /   01) Tj ET",
            "0.12 0.20 0.31 rg 0 605 520 135 re f 1 1 1 rg BT /F1 34 Tf 48 665 Td (Delivery checklist) Tj /F1 18 Tf 0 -36 Td (Project Atlas) Tj ET 0.03 0.62 0.68 rg 48 550 20 20 re f 48 470 20 20 re f 48 390 20 20 re f 0.12 0.20 0.31 rg BT /F1 22 Tf 84 552 Td (Review document) Tj 0 -80 Td (Verify artefacts) Tj 0 -80 Td (Confirm delivery) Tj ET 0.45 0.51 0.60 rg BT /F1 17 Tf 48 75 Td (INTERNAL BRIEF   /   02) Tj ET"
        ];
        var objects = new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 520 740] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 520 740] /Resources << /Font << /F1 5 0 R >> >> /Contents 7 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {contents[0].Length} >>\nstream\n{contents[0]}\nendstream",
            $"<< /Length {contents[1].Length} >>\nstream\n{contents[1]}\nendstream"
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var obj in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private static byte[] CreateOffice()
        => Package(("word/document.xml", Encoding.UTF8.GetBytes("""
            <document><p><t>Project Atlas — delivery brief</t></p><p><t>December 2026</t></p>
            <p><t>Purpose</t></p><p><t>Prepare the project materials for the final review and handover.</t></p>
            <p><t>1. Research and planning</t></p><p><t>Confirm reference files, requirements and delivery dates.</t></p>
            <p><t>2. Implementation</t></p><p><t>Complete the file review and collect the final artefacts.</t></p>
            <p><t>3. Review and delivery</t></p><p><t>Verify the checklist and share the signed-off materials.</t></p></document>
            """)));

    private static byte[] CreateBook()
    {
        using var surface = SKSurface.Create(new SKImageInfo(420, 600));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0x1B, 0x32, 0x48));
        using var accent = new SKPaint { Color = new SKColor(0x31, 0xBE, 0xBC), IsAntialias = true };
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var title = new SKFont(SKTypeface.Default, 52);
        using var body = new SKFont(SKTypeface.Default, 22);
        canvas.DrawRect(26, 26, 368, 8, accent);
        canvas.DrawText("ATLAS SERIES", 34, 80, SKTextAlign.Left, body, white);
        canvas.DrawText("Field", 34, 180, SKTextAlign.Left, title, white);
        canvas.DrawText("guide", 34, 242, SKTextAlign.Left, title, white);
        canvas.DrawCircle(240, 375, 98, accent);
        using var outline = new SKPaint { Color = new SKColor(0x1B, 0x32, 0x48), Style = SKPaintStyle.Stroke, StrokeWidth = 4, IsAntialias = true };
        canvas.DrawCircle(240, 375, 73, outline);
        canvas.DrawCircle(240, 375, 46, outline);
        canvas.DrawText("Atlas team", 34, 548, SKTextAlign.Left, body, white);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return Package(("META-INF/container.xml", "<container><rootfile full-path='content.opf'/></container>"u8.ToArray()),
            ("content.opf", "<package><metadata><title>Field guide</title><creator>Atlas team</creator></metadata><manifest><item id='c' href='cover.png' properties='cover-image'/></manifest></package>"u8.ToArray()),
            ("cover.png", png.ToArray()));
    }

    private static byte[] Package(params (string Name, byte[] Bytes)[] files)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry(file.Name).Open();
                entry.Write(file.Bytes);
            }
        }
        return data.ToArray();
    }

    private sealed class FixtureFileSystem : IFileSystemProvider
    {
        private readonly bool _includeAll;
        public FixtureFileSystem() : this(false) { }
        public FixtureFileSystem(bool includeAll) => _includeAll = includeAll;

        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
        public string ResolvePath(string path) => path;
        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var names = _includeAll
                ? new[] { "Field-notes.pdf", "Broken.pdf", "Project-brief.docx", "Field-guide.epub" }
                : ["Field-notes.pdf", "Broken.pdf"];
            var entries = names.Select(name =>
                new FileSystemEntry(Path.Combine(path, name), name, false, 1_024, new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc), Path.GetExtension(name))).ToArray();
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }
    }

    private sealed class FixtureSource : IFilePreviewSource
    {
        public TaskCompletionSource SlowStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte[]?> SlowResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SlowFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
        {
            if (Path.GetFileName(path) == "Slow.pdf")
            {
                SlowStarted.SetResult();
                var result = await SlowResult.Task;
                SlowFinished.SetResult();
                return result;
            }
            if (Path.GetFileName(path) == "Protected.pdf")
            {
                using var stream = typeof(DocumentPreviewTests).Assembly.GetManifestResourceStream("HelixExplorer.ViewModels.Tests.Protected.pdf")!;
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return bytes.ToArray();
            }
            return Path.GetFileName(path) switch
            {
                "Broken.pdf" => "%PDF-1.4 broken"u8.ToArray(),
                "Project-brief.docx" => CreateOffice(),
                "Field-guide.epub" => CreateBook(),
                _ => CreatePdf(),
            };
        }
    }
}
