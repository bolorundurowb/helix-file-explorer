using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class AppearanceTests(ITestOutputHelper output)
{
    [Fact]
    public void ApplyAppearance_shouldRestoreKeyboardAndPointerTargets_whenRestartingWithSavedSettings()
    {
        var root = Directory.CreateTempSubdirectory("helix-appearance-");
        try
        {
            var file = Path.Combine(root.FullName, "settings.json");
            new JsonSettingsStore(file).Save(new AppSettings { AutoCheckForUpdates = false, RestoreSessionOnStartup = false });
            var size = new PixelSize(800, 620);
            void Configure(IServiceCollection services)
                => services.AddSingleton<ISettingsStore>(new JsonSettingsStore(file));

            HeadlessScreenshot.Capture("SaveAppearance", size, ThemeMode.Light, Configure, (_, vm) =>
            {
                vm.Density = LayoutDensity.Compact;
                vm.InterfaceScale = 125;
                vm.Theme = ThemeMode.Dark;
                return Task.CompletedTask;
            });

            HeadlessScreenshot.Capture("RestartAppearance", size, ThemeMode.System, Configure, async (window, vm, themes) =>
            {
                ApplicationStartupCoordinator.ApplyAppearance(themes, new JsonSettingsStore(file).Load());
                await Task.Yield();
                window.UpdateLayout();

                vm.InterfaceScale.Must().Be(125);
                vm.Density.Must().Be(LayoutDensity.Compact);
                themes.CurrentMode.Must().Be(ThemeMode.Dark);
                var chip = window.FindControl<Button>("StatusCentreChip")!;
                chip.Focus(NavigationMethod.Tab).Must().BeTrue();
                var left = chip.TranslatePoint(default, window)!.Value.X;
                var right = chip.TranslatePoint(new Point(chip.Bounds.Width, 0), window)!.Value.X;
                (Math.Abs(right - left - chip.Bounds.Width * 1.25) < 1).Must().BeTrue();
                var point = chip.TranslatePoint(new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                vm.IsStatusCentreOpen.Must().BeTrue();
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(800, ThemeMode.Light, ThemeMode.Dark, LayoutDensity.Compact, 125)]
    [InlineData(1200, ThemeMode.Dark, ThemeMode.Light, LayoutDensity.Spacious, 110)]
    public void ApplyTheme_shouldKeepSplitPaneCommandsAccessible_whenAppearanceChanges(
        int width, ThemeMode theme, ThemeMode intermediate, LayoutDensity layout, int scale)
    {
        var path = HeadlessScreenshot.Capture($"After-{width}", new PixelSize(width, 720), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IVolumeProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IFileSystemProvider, HeadlessScreenshotTests.SampleLocations>();
        }, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(@"C:\Studio\Visual Design\Client work\Portfolio\Marketing campaigns\Web assets\Projects");
            await pane.RefreshAsync();
            vm.ToggleDualPaneCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var chip = window.FindControl<Button>("StatusCentreChip")!;
            chip.Focus(NavigationMethod.Tab).Must().BeTrue();

            vm.Theme = intermediate;
            vm.Theme = theme;
            vm.Density = layout;
            vm.InterfaceScale = scale;
            await Task.Yield();
            window.UpdateLayout();

            chip.IsFocused.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"Focused-{width}"));
            vm.OpenSettingsCommand.Execute(null);
            var settings = vm.SelectedTab!.Settings!;
            settings.SelectSection(settings.Sections[1]);
            await Task.Yield();
            window.UpdateLayout();
            var page = window.GetVisualDescendants().OfType<Views.SettingsPage>().Single(p => p.IsEffectivelyVisible);
            var density = page.FindControl<ComboBox>("DensityChoice")!;
            var right = density.TranslatePoint(new Point(density.Bounds.Width, 0), window)!.Value.X;
            (right <= width && right > 0).Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"Settings-{width}"));
            var reset = page.FindControl<Button>("ResetAppearance")!;
            reset.Focus(NavigationMethod.Tab).Must().BeTrue();
            await Task.Yield();
            window.UpdateLayout();
            var lastAccent = page.GetVisualDescendants().OfType<Button>().Last(b => b.Classes.Contains("accentSwatch"));
            var accentBottom = lastAccent.TranslatePoint(new Point(0, lastAccent.Bounds.Height), reset)!.Value.Y;
            accentBottom.Must().BeLessThanOrEqualTo(0);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"Reset-{width}"));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            vm.CloseSettingsCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var centre = chip.TranslatePoint(new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2), window)!.Value;
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            vm.IsStatusCentreOpen.Must().BeTrue();
            vm.ToggleStatusCentreCommand.Execute(null);
            vm.SelectedTab!.IsDualPane.Must().BeTrue();
            vm.Density.Must().Be(LayoutDensity.Default);
            vm.InterfaceScale.Must().Be(100);
            vm.Theme.Must().Be(ThemeMode.System);
        });
        output.WriteLine(path);
    }
}
