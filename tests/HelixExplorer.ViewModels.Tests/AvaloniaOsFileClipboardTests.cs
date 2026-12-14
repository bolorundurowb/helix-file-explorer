using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.Windows.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class AvaloniaOsFileClipboardTests(ITestOutputHelper output)
{
    [Fact]
    public void ReadAsync_shouldPasteUtf8AndOfferRename_whenTheNameAlreadyExists()
    {
        const string snippet = "Ẹ káàrọ̀ 🚀";
        var fixture = Directory.CreateTempSubdirectory();
        var root = fixture.CreateSubdirectory("Documents/Work/Research/Notes/December/Clipboard examples");
        var existing = Path.Combine(root.FullName, "Clipboard.txt");
        File.WriteAllText(existing, "keep");
        var adapter = new AvaloniaOsFileClipboard();
        try
        {
            var screenshot = HeadlessScreenshot.Capture("PasteText", new PixelSize(900, 620), ThemeMode.Light, services =>
            {
                services.AddSingleton<IOsFileClipboard>(adapter);
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }, async (window, vm) =>
            {
                adapter.Owner = window;
                var pane = vm.SelectedTab!.LeftPane;
                pane.NavigateTo(root.FullName);
                await pane.RefreshAsync();
                await window.Clipboard!.SetTextAsync(snippet);

                window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
                await pane.PasteCommand.ExecutionTask!;
                window.UpdateLayout();

                pane.IsRenaming.Must().BeTrue();
                pane.SelectedEntry!.Name.Must().Be("Clipboard (2).txt");
                var editor = window.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => box.IsEffectivelyVisible && box.Text == "Clipboard (2).txt");
                editor.Focus();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, "PasteCollision"));
                await window.Clipboard!.SetTextAsync("Morning");
                editor.SelectionStart = 0;
                editor.SelectionEnd = "Clipboard (2)".Length;
                window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
                editor.Text.Must().Be("Morning.txt");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Directory.GetFiles(root.FullName).Length.Must().Be(2);
            });

            output.WriteLine(screenshot);
            File.ReadAllText(existing).Must().Be("keep");
            File.ReadAllBytes(Path.Combine(root.FullName, "Clipboard (2).txt"))
                .SequenceEqual(System.Text.Encoding.UTF8.GetBytes(snippet)).Must().BeTrue();
        }
        finally
        {
            fixture.Delete(true);
        }
    }

    [Fact]
    public void ReadAsync_shouldCopyTheFile_whenTheClipboardAlsoContainsText()
    {
        var root = Directory.CreateTempSubdirectory();
        var destination = root.CreateSubdirectory("Destination");
        var source = Path.Combine(root.FullName, "Original.txt");
        File.WriteAllText(source, "original bytes");
        var adapter = new AvaloniaOsFileClipboard();
        try
        {
            HeadlessScreenshot.Capture("FileList", new PixelSize(900, 620), ThemeMode.Light, services =>
            {
                services.AddSingleton<IOsFileClipboard>(adapter);
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }, async (window, vm) =>
            {
                adapter.Owner = window;
                var pane = vm.SelectedTab!.LeftPane;
                pane.NavigateTo(destination.FullName);
                await pane.RefreshAsync();
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText("fallback"));
                var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(source));
                transfer.Add(DataTransferItem.CreateFile(file!));
                await window.Clipboard!.SetDataAsync(transfer);

                await pane.PasteCommand.ExecuteAsync(null);

                pane.IsRenaming.Must().BeFalse();
            });

            Directory.GetFiles(destination.FullName).Length.Must().Be(1);
            File.ReadAllText(Path.Combine(destination.FullName, "Original.txt")).Must().Be("original bytes");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReadAsync_shouldEncodePng_whenBitmapIsPasted()
    {
        var fixture = Directory.CreateTempSubdirectory();
        var root = fixture.CreateSubdirectory("Documents/Work/Research/Notes/December/Clipboard examples");
        var adapter = new AvaloniaOsFileClipboard();
        try
        {
            var screenshot = HeadlessScreenshot.Capture("PasteBitmap", new PixelSize(900, 620), ThemeMode.Dark, services =>
            {
                services.AddSingleton<IOsFileClipboard>(adapter);
                services.AddSingleton<IFileSystemProvider, WinFileSystemProvider>();
            }, async (window, vm) =>
            {
                adapter.Owner = window;
                var pane = vm.SelectedTab!.LeftPane;
                pane.NavigateTo(root.FullName);
                await pane.RefreshAsync();
                using var source = new SKBitmap(3, 2);
                source.Erase(SKColors.Blue);
                using var stream = source.Encode(SKEncodedImageFormat.Png, 100).AsStream();
                using var bitmap = new Bitmap(stream);
                await window.Clipboard!.SetBitmapAsync(bitmap);

                await pane.PasteCommand.ExecuteAsync(null);
                window.UpdateLayout();

                pane.IsRenaming.Must().BeTrue();
                pane.SelectedEntry!.Name.Must().Be("Image.png");
            });

            output.WriteLine(screenshot);
            using var saved = SKBitmap.Decode(Path.Combine(root.FullName, "Image.png"));
            saved.GetPixel(2, 1).Must().Be(SKColors.Blue);
        }
        finally
        {
            fixture.Delete(true);
        }
    }
}
