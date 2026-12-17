using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class RichPreviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void RichPreview_shouldRenderMarkdownCodeJsonCsvHexAndFallbackModes(ThemeMode theme)
    {
        var fixtures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Guide.md"] = Encoding.UTF8.GetBytes("# Helix Preview\n\nInspect **developer** files with ![banner](https://example.com/no-fetch.png).\n\n- Zero remote fetches\n- Source or rendered toggle\n\n```csharp\npublic sealed class Demo { }\n```"),
            ["Program.cs"] = Encoding.UTF8.GetBytes("// Entry point\npublic sealed class Program\n{\n    public static int Main() => 42;\n}"),
            ["Valid.json"] = Encoding.UTF8.GetBytes("""{"name":"Helix","phase":2,"features":["markdown","json","csv"]}"""),
            ["Broken.json"] = Encoding.UTF8.GetBytes("{\n  \"name\": \"Helix\",\n  \"broken\": [1, 2,\n}"),
            ["Metrics.csv"] = Encoding.UTF8.GetBytes("Module,Status,Notes\r\nPreview,Ready,\"Quoted, value\"\r\nSplit,Ready,OK"),
            ["Payload.bin"] = [0x00, 0x48, 0x45, 0x4C, 0x49, 0x58, 0x00, 0xFF, 0x7F, 0x10, 0x20, 0x30, 0x41, 0x42, 0x43, 0x00],
        };

        var path = HeadlessScreenshot.Capture($"RichPreview-Markdown-{theme}-1200-after", new PixelSize(1200, 680), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, DevSampleLocations>();
            services.AddSingleton<IVolumeProvider, DevSampleLocations>();
            services.AddSingleton<IFileSystemProvider, DevSampleLocations>();
            services.AddSingleton<IFilePreviewSource>(new FixturePreviewSource(fixtures));
        }, async (window, vm) =>
        {
            var tab = vm.SelectedTab!;
            tab.LeftPane.NavigateTo(@"C:\Studio\Dev");
            await tab.LeftPane.RefreshAsync();

            var md = tab.LeftPane.Entries.Single(e => e.Name == "Guide.md");
            var cs = tab.LeftPane.Entries.Single(e => e.Name == "Program.cs");
            var validJson = tab.LeftPane.Entries.Single(e => e.Name == "Valid.json");
            var brokenJson = tab.LeftPane.Entries.Single(e => e.Name == "Broken.json");
            var csv = tab.LeftPane.Entries.Single(e => e.Name == "Metrics.csv");
            var bin = tab.LeftPane.Entries.Single(e => e.Name == "Payload.bin");

            tab.LeftPane.UpdateSelection([md]);
            vm.PreviewPane.PaneWidth = 420;
            vm.TogglePreviewPaneCommand.Execute(null);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            vm.PreviewPane.HasRichDocument.Must().BeTrue();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Markdown);
            var rich = window.GetVisualDescendants().OfType<RichPreviewControl>().First(c => c.IsEffectivelyVisible);
            rich.IsStructuredMode.Must().BeTrue();
            output.WriteLine($"MARKDOWN_RENDERED: {HeadlessScreenshot.SaveFrame(window, $"RichPreview-Markdown-{theme}-1200-after")}");

            // Toggle Markdown to Source mode and search
            rich.SetStructuredMode(false);
            rich.SetSearchQuery("Helix");
            window.UpdateLayout();
            rich.IsStructuredMode.Must().BeFalse();

            // Highlighted C# code with line numbers
            tab.LeftPane.UpdateSelection([cs]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Code);
            vm.PreviewPane.PreviewDocument.LanguageLabel.Must().Be("C#");
            output.WriteLine($"CODE: {HeadlessScreenshot.SaveFrame(window, $"RichPreview-Code-{theme}-1200-after")}");

            // Valid JSON collapsible tree
            tab.LeftPane.UpdateSelection([validJson]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Json);
            output.WriteLine($"JSON: {HeadlessScreenshot.SaveFrame(window, $"RichPreview-Json-{theme}-1200-after")}");

            // Malformed JSON falls back to plain text with notice
            tab.LeftPane.UpdateSelection([brokenJson]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Text);
            vm.PreviewPane.PreviewDocument.FallbackNotice.Must().NotBeNull();

            // Quoted CSV table
            tab.LeftPane.UpdateSelection([csv]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Csv);
            output.WriteLine($"CSV: {HeadlessScreenshot.SaveFrame(window, $"RichPreview-Csv-{theme}-1200-after")}");

            // Binary hex dump
            tab.LeftPane.UpdateSelection([bin]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();
            vm.PreviewPane.PreviewDocument!.Kind.Must().Be(PreviewContentKind.Hex);
            output.WriteLine($"HEX: {HeadlessScreenshot.SaveFrame(window, $"RichPreview-Hex-{theme}-1200-after")}");
        });

        output.WriteLine(path);
    }

    private sealed class FixturePreviewSource(IReadOnlyDictionary<string, byte[]> files) : IFilePreviewSource
    {
        public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
        {
            var name = Path.GetFileName(path);
            if (!files.TryGetValue(name, out var bytes))
                return Task.FromResult<byte[]?>(null);

            return Task.FromResult<byte[]?>(bytes.Length > maximumBytes ? bytes[..maximumBytes] : bytes);
        }
    }

    private sealed class DevSampleLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
        public string ResolvePath(string path) => path;

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var modified = new DateTime(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc);
            string[] names = ["Guide.md", "Program.cs", "Valid.json", "Broken.json", "Metrics.csv", "Payload.bin"];
            var entries = names.Select(n => new FileSystemEntry(
                Path.Combine(path, n), n, false, 1_024, modified, Path.GetExtension(n))).ToArray();
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }
    }
}
