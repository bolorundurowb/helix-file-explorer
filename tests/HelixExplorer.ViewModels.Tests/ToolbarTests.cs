using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Controls;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ToolbarTests(ITestOutputHelper output)
{
    private const string DeepPath = @"C:\Studio\Visual Design\Client work\Portfolio\Marketing campaigns\Web assets\Projects";

    [Theory]
    [InlineData(1360, ThemeMode.Light)]
    [InlineData(800, ThemeMode.Dark)]
    public void Resize_shouldOfferOverflowCommandsAndKeepTheActiveFolderVisible(int width, ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"Toolbar-{width}", new PixelSize(1360, 640), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IVolumeProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IFileSystemProvider, HeadlessScreenshotTests.SampleLocations>();
        }, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(DeepPath);
            await pane.RefreshAsync();
            window.UpdateLayout();
            var more = window.FindControl<ToolButton>("MoreCommands")!;
            more.IsEffectivelyVisible.Must().BeFalse();

            window.Width = 800;
            window.Measure(new Size(800, 640));
            window.Arrange(new Rect(0, 0, 800, 640));
            await Task.Yield();
            window.UpdateLayout();
            more.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var menu = (MenuFlyout)more.Flyout!;
            menu.IsOpen.Must().BeTrue();
            var split = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Dual pane"));
            split.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            vm.SelectedTab!.IsDualPane.Must().BeTrue();

            pane.EnterFilterMode();
            pane.FilterText = "Brief";
            await Task.Yield();
            window.UpdateLayout();
            var address = window.GetVisualDescendants().OfType<Views.Omnibar>()
                .Single(bar => bar.IsEffectivelyVisible && bar.DataContext == pane);
            var parents = address.FindControl<ToolButton>("Ancestors")!;
            using var filterFrame = window.CaptureRenderedFrame();
            parents.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var folders = (MenuFlyout)parents.Flyout!;
            folders.IsOpen.Must().BeTrue();
            var studio = folders.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Studio"));
            window.UpdateLayout();
            studio.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Path.TrimEndingDirectorySeparator(pane.CurrentPath).Must().Be(@"C:\Studio");

            pane.NavigateTo(DeepPath);
            await pane.RefreshAsync();
            pane.EnterSearchMode();
            window.Width = width;
            window.Measure(new Size(width, 640));
            window.Arrange(new Rect(0, 0, width, 640));
            await Task.Yield();
            window.UpdateLayout();
            var scroll = address.FindControl<ScrollViewer>("BreadcrumbScroll")!;
            var crumbs = address.GetVisualDescendants().OfType<BreadcrumbItem>()
                .Where(item => item.IsEffectivelyVisible).ToArray();
            crumbs.Last().IsLast.Must().BeTrue();
            (crumbs.Sum(item => item.Bounds.Width) <= scroll.Bounds.Width + 1).Must().BeTrue();
            var query = address.FindControl<TextBox>("SearchBox")!;
            query.Bounds.Width.Must().BeGreaterThanOrEqualTo(170);
            parents.IsEffectivelyVisible.Must().BeTrue();
        });

        output.WriteLine(path);
    }
}
