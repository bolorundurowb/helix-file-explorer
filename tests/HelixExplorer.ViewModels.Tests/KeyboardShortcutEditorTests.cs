using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class KeyboardShortcutEditorTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1280, ThemeMode.Light)]
    [InlineData(720, ThemeMode.Dark)]
    public void Capture_shouldCancelReassignAndRestoreDefaults(int width, ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"KeyboardShortcuts-{width}-after", new PixelSize(width, 760), theme,
            _ => { }, (window, vm) =>
            {
                vm.OpenSettingsCommand.Execute(null);
                window.UpdateLayout();
                var page = window.GetVisualDescendants().OfType<SettingsPage>().Single(p => p.IsEffectivelyVisible);
                var settings = (SettingsPageViewModel)page.DataContext!;
                settings.SelectSection(settings.Sections.Single(s => s.Key == "keyboard"));
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"KeyboardCatalogue-{width}"));
                settings.ShortcutQuery = "New Tab";
                window.UpdateLayout();
                var capture = CaptureButton(page, "file.newTab");
                capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                capture.IsFocused.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"KeyboardFocused-{width}"));
                window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
                ((ShortcutEditorItem)capture.DataContext!).CaptureMessage.Must().Be("This shortcut is reserved for navigation and editing.");
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"KeyboardReserved-{width}"));
                window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"KeyboardConflict-{width}"));
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                CommandRegistry.ResolveGesture("file.newTab", vm).Must().Be("Ctrl+T");
                capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
                if (width == 1280)
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                else
                    page.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Reassign") && button.IsEffectivelyVisible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CommandRegistry.ResolveGesture("file.newTab", vm).Must().Be("Ctrl+W");
                CommandRegistry.ResolveGesture("file.closeTab", vm).Must().Be(string.Empty);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"KeyboardReassigned-{width}"));
                settings.ShortcutItems.Single(item => item.Id == "file.newTab").ResetCommand.Execute(null);
                CommandRegistry.ResolveGesture("file.newTab", vm).Must().Be("Ctrl+T");
                settings.ShortcutItems.Single(item => item.Id == "file.newTab").RemoveCommand.Execute(null);
                CommandRegistry.ResolveGesture("file.newTab", vm).Must().Be(string.Empty);
                settings.ResetShortcutsCommand.Execute(null);
                CommandRegistry.ResolveGesture("file.newTab", vm).Must().Be("Ctrl+T");
                CommandRegistry.ResolveGesture("file.closeTab", vm).Must().Be("Ctrl+W");
                return Task.CompletedTask;
            });
        output.WriteLine(path);
    }

    [Fact]
    public void SetKeyboardShortcut_shouldDispatchExactlyOneCommandAfterRestart()
    {
        var root = Directory.CreateTempSubdirectory("helix-shortcuts-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            HeadlessSession.RunOnUiThread(() =>
            {
                using (var scope = provider.CreateScope())
                {
                    var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    vm.InitializeWindow(restoreSession: false);
                    vm.SetKeyboardShortcut("file.newTab", "Ctrl+W", ["file.closeTab"]);
                    scope.ServiceProvider.GetRequiredService<AppSettingsCoordinator>().Flush();
                }
                using var restarted = provider.CreateScope();
                var restored = restarted.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                restored.InitializeWindow(restoreSession: false);
                var window = new MainWindow { DataContext = restored, Width = 1000, Height = 700 };
                window.Show();
                try
                {
                    var count = restored.Tabs.Count;
                    window.Focus();
                    window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
                    restored.Tabs.Count.Must().Be(count + 1);
                    window.KeyBindings.Count(binding => binding.Gesture == KeyGesture.Parse("Ctrl+W")).Must().Be(1);
                }
                finally { window.Close(); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void LoadKeyboardShortcuts_shouldMigrateTerminalPreferenceAndPreserveTextEditing()
    {
        var root = Directory.CreateTempSubdirectory("helix-shortcuts-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            var store = new JsonSettingsStore(Path.Combine(root.FullName, "settings.json"));
            store.Update(settings => settings.OpenInTerminalGesture = "Ctrl+Alt+T");
            using var provider = services.BuildServiceProvider(validateScopes: true);
            HeadlessSession.RunOnUiThread(() =>
            {
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                scope.ServiceProvider.GetRequiredService<AppSettingsCoordinator>().Flush();
                store.Load().KeyboardShortcuts[CommandRegistry.OpenInTerminalId].Must().Be("Ctrl+Alt+T");
                vm.SetKeyboardShortcut("file.newTab", "Ctrl+A", ["selection.all"]);
                var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
                window.Show();
                try
                {
                    vm.OpenSettingsCommand.Execute(null);
                    window.UpdateLayout();
                    var page = window.GetVisualDescendants().OfType<SettingsPage>().Single(p => p.IsEffectivelyVisible);
                    var settings = (SettingsPageViewModel)page.DataContext!;
                    settings.SelectSection(settings.Sections.Single(section => section.Key == "keyboard"));
                    window.UpdateLayout();
                    var search = page.FindControl<TextBox>("ShortcutSearch")!;
                    search.Text = "Terminal";
                    search.Focus();
                    var count = vm.Tabs.Count;
                    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                    Math.Abs(search.SelectionEnd - search.SelectionStart).Must().Be("Terminal".Length);
                    vm.Tabs.Count.Must().Be(count);
                }
                finally { window.Close(); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    private static Button CaptureButton(SettingsPage page, string id)
        => page.GetVisualDescendants().OfType<Button>().Single(button =>
            button.DataContext is ShortcutEditorItem item && item.Id == id
            && Equals(button.Content, item.Gesture));
}
