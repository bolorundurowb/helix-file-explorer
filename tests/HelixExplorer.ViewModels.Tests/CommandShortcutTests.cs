using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using HelixExplorer.Controls;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class CommandShortcutTests
{
    [Fact]
    public void ResolveGesture_shouldReturnEmpty_whenCommandIsUnassigned()
    {
        var gesture = CommandRegistry.ResolveGesture("appearance.toggleTheme");

        gesture.Must().Be(string.Empty);
    }

    [Fact]
    public void ResolveGesture_shouldHonourOverrides_whenRebindingMapIsProvided()
    {
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["file.rename"] = "Ctrl+R",
            ["file.delete"] = "",
        };

        CommandRegistry.ResolveGesture("file.rename", overrides).Must().Be("Ctrl+R");
        CommandRegistry.ResolveGesture("file.delete", overrides).Must().Be(string.Empty);
        CommandRegistry.ResolveGesture("file.copy", overrides).Must().Be("Ctrl+C");
    }

    [Fact]
    public void ResolveGesture_shouldReturnConfiguredTerminalGesture_whenTerminalGestureIsChanged()
    {
        var root = Directory.CreateTempSubdirectory("helix-shortcut-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();
            var vm = HeadlessSession.RunOnUiThread(() =>
            {
                var windowVm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                windowVm.InitializeWindow(restoreSession: false);
                windowVm.OpenInTerminalGesture = "Ctrl+Alt+T";
                return windowVm;
            });

            CommandRegistry.ResolveGesture(CommandRegistry.OpenInTerminalId, vm).Must().Be("Ctrl+Alt+T");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ToolButton_shouldReflectConfiguredTerminalGestureAndClearUnassignedHint()
    {
        var root = Directory.CreateTempSubdirectory("helix-toolbutton-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            var (initialTip, updatedTip, updatedAccel, unassignedTip, unassignedAccel) = HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);

                var terminalButton = new ToolButton
                {
                    Label = "Open in Terminal",
                    CommandId = CommandRegistry.OpenInTerminalId,
                    DataContext = vm,
                };
                var unassignedButton = new ToolButton
                {
                    Label = "Settings",
                    CommandId = "view.settings",
                    DataContext = vm,
                };

                var host = new Window
                {
                    Content = new StackPanel { Children = { terminalButton, unassignedButton } },
                    Width = 300,
                    Height = 120,
                };
                host.Show();
                try
                {
                    var tipBefore = ToolTip.GetTip(terminalButton) as string;
                    vm.OpenInTerminalGesture = "Ctrl+Alt+T";
                    var tipAfter = ToolTip.GetTip(terminalButton) as string;
                    var accelAfter = AutomationProperties.GetAcceleratorKey(terminalButton);
                    var settingsTip = ToolTip.GetTip(unassignedButton) as string;
                    var settingsAccel = AutomationProperties.GetAcceleratorKey(unassignedButton);
                    return (tipBefore, tipAfter, accelAfter, settingsTip, settingsAccel);
                }
                finally
                {
                    host.Close();
                }
            });

            initialTip.Must().Be("Open in Terminal (Ctrl+OemTilde)");
            updatedTip.Must().Be("Open in Terminal (Ctrl+Alt+T)");
            updatedAccel.Must().Be("Ctrl+Alt+T");
            unassignedTip.Must().Be("Settings");
            unassignedAccel.Must().BeNull();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ApplyCommandShortcuts_shouldUpdateContextMenuGestureAndClearStaleHint()
    {
        var root = Directory.CreateTempSubdirectory("helix-menu-shortcut-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            var (terminalGesture, unassignedGesture) = HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                vm.OpenInTerminalGesture = "Ctrl+Alt+T";

                var menu = new ContextMenu();
                var terminalItem = new MenuItem { Header = "Open in Terminal" };
                CommandShortcut.SetCommandId(terminalItem, CommandRegistry.OpenInTerminalId);

                var staleItem = new MenuItem
                {
                    Header = "Settings",
                    InputGesture = KeyGesture.Parse("Ctrl+K"),
                };
                CommandShortcut.SetCommandId(staleItem, "view.settings");

                menu.Items.Add(terminalItem);
                menu.Items.Add(staleItem);

                CommandMenuBuilder.ApplyCommandShortcuts(menu.Items, vm);

                return (terminalItem.InputGesture?.ToString(), staleItem.InputGesture);
            });

            terminalGesture.Must().Be("Ctrl+Alt+T");
            unassignedGesture.Must().BeNull();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void CommandPalette_shouldShowUpdatedTerminalGesture_whenTerminalGestureChanges()
    {
        var root = Directory.CreateTempSubdirectory("helix-palette-shortcut-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            var (terminalShortcut, unassignedShortcut) = HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                vm.OpenInTerminalGesture = "Ctrl+Alt+T";
                vm.ToggleCommandPaletteCommand.Execute(null);

                var terminal = vm.FilteredCommands.Single(c => c.CommandId == CommandRegistry.OpenInTerminalId);
                var toggleTheme = vm.FilteredCommands.Single(c => c.CommandId == "appearance.toggleTheme");
                return (terminal.Shortcut, toggleTheme.Shortcut);
            });

            terminalShortcut.Must().Be("Ctrl+Alt+T");
            unassignedShortcut.Must().Be(string.Empty);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void OpenInTerminalCommand_shouldNotExecute_whenRenameIsActive()
    {
        var root = Directory.CreateTempSubdirectory("helix-rename-terminal-");
        var filePath = Path.Combine(root.FullName, "sample.txt");
        File.WriteAllText(filePath, "hello");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            var canExecuteDuringRename = HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false, initialPath: root.FullName);
                var pane = vm.ActivePane!;
                pane.OpenInTerminalCommand.CanExecute(null).Must().BeTrue();
                vm.OpenInTerminalCommand.CanExecute(null).Must().BeTrue();

                // Simulate active inline rename in the pane.
                pane.SelectedEntry = pane.Entries.FirstOrDefault() ?? new EntryItemViewModel(
                    new FileSystemEntry
                    {
                        Name = "sample.txt",
                        FullPath = filePath,
                        IsDirectory = false,
                    });
                pane.BeginRenameCommand.Execute(null);
                pane.IsRenaming.Must().BeTrue();

                return vm.OpenInTerminalCommand.CanExecute(null);
            });

            canExecuteDuringRename.Must().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void MainWindow_shouldSurfaceUpdatedTerminalShortcutInPaletteAndToolbar_inLightAndDarkThemes()
    {
        var lightPath = HeadlessScreenshot.Capture(
            "issue-80-palette-light",
            new PixelSize(1280, 760),
            ThemeMode.Light,
            _ => { },
            (window, vm) =>
            {
                vm.OpenInTerminalGesture = "Ctrl+Alt+T";
                var terminalButton = window.FindControl<ToolButton>("OpenInTerminalButton");
                terminalButton.Must().NotBeNull();
                (ToolTip.GetTip(terminalButton!) as string).Must().Be("Open in Terminal (Ctrl+Alt+T)");
                AutomationProperties.GetName(terminalButton!).Must().Be("Open in Terminal");

                vm.ToggleCommandPaletteCommand.Execute(null);
                vm.CommandPaletteQuery = "Terminal";
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        var darkPath = HeadlessScreenshot.Capture(
            "issue-80-palette-dark",
            new PixelSize(1280, 760),
            ThemeMode.Dark,
            _ => { },
            (window, vm) =>
            {
                vm.OpenInTerminalGesture = "Ctrl+Alt+T";
                vm.ToggleCommandPaletteCommand.Execute(null);
                vm.CommandPaletteQuery = "Terminal";
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        var compactPath = HeadlessScreenshot.Capture(
            "issue-80-compact-toolbar",
            new PixelSize(720, 640),
            ThemeMode.Dark,
            _ => { },
            (window, vm) =>
            {
                vm.OpenInTerminalGesture = "Ctrl+Alt+T";
                var statusChip = window.FindControl<Button>("StatusCentreChip");
                statusChip.Must().NotBeNull();
                AutomationProperties.GetName(statusChip!).Must().Be("Status centre");
                (ToolTip.GetTip(statusChip!) as string).Must().Be("Status centre (Ctrl+Shift+J)");
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        File.Exists(lightPath).Must().BeTrue();
        File.Exists(darkPath).Must().BeTrue();
        File.Exists(compactPath).Must().BeTrue();
    }
}
