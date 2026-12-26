using Avalonia;
using Avalonia.Controls;
using HelixExplorer.Controls;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ToolbarLayoutEditorTests
{
    [Fact]
    public void ToolbarLayout_shouldPersistHideAndReorderAcrossReopenAndResetViaPalette()
    {
        var root = Directory.CreateTempSubdirectory("helix-toolbar-editor-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);

            // Window 1: hide "file.delete", move "file.openInTerminal" up, flush settings
            using (var scope1 = provider.CreateScope())
            {
                HeadlessSession.RunOnUiThread(() =>
                {
                    var vm = scope1.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    vm.InitializeWindow(restoreSession: false);
                    var settingsVm = new SettingsPageViewModel(vm, scope1.ServiceProvider.GetRequiredService<CommunityToolkit.Mvvm.Messaging.IMessenger>(), scope1.ServiceProvider.GetRequiredService<HelixExplorer.Core.Infrastructure.IUserDialogService>(), null);

                    var deleteItem = settingsVm.ToolbarItems.First(i => i.CommandId == "file.delete");
                    deleteItem.IsVisible = false;

                    var terminalItem = settingsVm.ToolbarItems.First(i => i.CommandId == CommandRegistry.OpenInTerminalId);
                    terminalItem.MoveUpCommand.Execute(null);

                    scope1.ServiceProvider.GetRequiredService<AppSettingsCoordinator>().Flush();
                });
            }

            // Window 2: reopen and verify persisted visibility + order, then reset via Command Palette recovery command
            using (var scope2 = provider.CreateScope())
            {
                HeadlessSession.RunOnUiThread(() =>
                {
                    var vm = scope2.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    vm.InitializeWindow(restoreSession: false);

                    vm.IsToolbarCommandVisible("file.delete").Must().BeFalse();
                    var order = vm.GetToolbarCommandOrder();
                    var terminalIndex = order.ToList().IndexOf(CommandRegistry.OpenInTerminalId);
                    terminalIndex.Must().Be(order.Count - 2);

                    // Recovery route independent of hidden toolbar buttons: Command Palette reset command
                    var resetCmd = CommandRegistry.Palette.First(c => c.Id == "settings.resetToolbarLayout");
                    resetCmd.Execute(vm);

                    vm.IsToolbarCommandVisible("file.delete").Must().BeTrue();
                    vm.GetToolbarCommandOrder().SequenceEqual(
                        ToolbarLayoutCatalog.DefaultItems.Select(i => i.CommandId)).Must().BeTrue();
                });
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void CommandPalette_shouldRetainKeyboardAccessToEveryHiddenToolbarAction()
    {
        var root = Directory.CreateTempSubdirectory("helix-toolbar-palette-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);

                foreach (var item in ToolbarLayoutCatalog.DefaultItems)
                    vm.SetToolbarCommandVisible(item.CommandId, false);

                var registeredIds = CommandRegistry.Palette.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var item in ToolbarLayoutCatalog.DefaultItems)
                    registeredIds.Contains(item.CommandId).Must().BeTrue();

                registeredIds.Contains("settings.resetToolbarLayout").Must().BeTrue();
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ToolbarLayout_shouldPreserveUnrelatedSettingsAcrossConcurrentWindows()
    {
        var root = Directory.CreateTempSubdirectory("helix-toolbar-concurrent-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope1 = provider.CreateScope();
            using var scope2 = provider.CreateScope();

            HeadlessSession.RunOnUiThread(() =>
            {
                var vm1 = scope1.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                var vm2 = scope2.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm1.InitializeWindow(restoreSession: false);
                vm2.InitializeWindow(restoreSession: false);

                vm1.SetToolbarCommandVisible("file.copyPath", false);
                vm2.ShowHiddenFiles = true;

                scope1.ServiceProvider.GetRequiredService<AppSettingsCoordinator>().Flush();
                scope2.ServiceProvider.GetRequiredService<AppSettingsCoordinator>().Flush();
            });

            var persisted = provider.GetRequiredService<ISettingsStore>().Load();
            persisted.HiddenToolbarCommands.Contains("file.copyPath").Must().BeTrue();
            persisted.ShowHiddenFiles.Must().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SettingsPageViewModel_shouldShareSidebarSectionPreferencesWithMainWindow()
    {
        var root = Directory.CreateTempSubdirectory("helix-sidebar-shared-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();

            HeadlessSession.RunOnUiThread(() =>
            {
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                var settingsVm = new SettingsPageViewModel(vm, scope.ServiceProvider.GetRequiredService<CommunityToolkit.Mvvm.Messaging.IMessenger>(), scope.ServiceProvider.GetRequiredService<HelixExplorer.Core.Infrastructure.IUserDialogService>(), null);

                var network = settingsVm.SidebarSectionItems.First(s =>
                    string.Equals(s.SectionId, "network", StringComparison.OrdinalIgnoreCase));
                network.IsVisible = false;
                vm.IsSidebarSectionVisible("network").Must().BeFalse();

                settingsVm.ResetSidebarSectionsCommand.Execute(null);
                vm.IsSidebarSectionVisible("network").Must().BeTrue();
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SettingsLayoutEditor_shouldRenderAcrossThemesAndCompactWidth()
    {
        var screenshotDir = Path.Combine(FindRepoRoot(), "assets", "screenshots", "issue-82");
        Directory.CreateDirectory(screenshotDir);

        var lightPath = HeadlessScreenshot.Capture(
            "issue-82-layout-editor-light",
            new PixelSize(1080, 760),
            ThemeMode.Light,
            _ => { },
            (window, vm) =>
            {
                vm.OpenSettingsCommand.Execute(null);
                vm.SetToolbarCommandVisible("file.delete", false);
                vm.MoveToolbarCommand(CommandRegistry.OpenInTerminalId, -1);
                var settingsVm = vm.SelectedTab!.Settings!;
                settingsVm.SelectSection(settingsVm.Sections.First(s => s.Key == "layout"));
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        var darkPath = HeadlessScreenshot.Capture(
            "issue-82-layout-editor-dark",
            new PixelSize(1080, 760),
            ThemeMode.Dark,
            _ => { },
            (window, vm) =>
            {
                vm.OpenSettingsCommand.Execute(null);
                vm.SetToolbarCommandVisible("file.delete", false);
                var settingsVm = vm.SelectedTab!.Settings!;
                settingsVm.SelectSection(settingsVm.Sections.First(s => s.Key == "layout"));
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        var compactPath = HeadlessScreenshot.Capture(
            "issue-82-layout-editor-compact",
            new PixelSize(680, 680),
            ThemeMode.Dark,
            _ => { },
            (window, vm) =>
            {
                vm.OpenSettingsCommand.Execute(null);
                var settingsVm = vm.SelectedTab!.Settings!;
                settingsVm.SelectSection(settingsVm.Sections.First(s => s.Key == "layout"));
                window.UpdateLayout();
                return Task.CompletedTask;
            });

        File.Copy(lightPath, Path.Combine(screenshotDir, "layout-editor-light.png"), overwrite: true);
        File.Copy(darkPath, Path.Combine(screenshotDir, "layout-editor-dark.png"), overwrite: true);
        File.Copy(compactPath, Path.Combine(screenshotDir, "layout-editor-compact.png"), overwrite: true);

        File.Exists(Path.Combine(screenshotDir, "layout-editor-light.png")).Must().BeTrue();
        File.Exists(Path.Combine(screenshotDir, "layout-editor-dark.png")).Must().BeTrue();
        File.Exists(Path.Combine(screenshotDir, "layout-editor-compact.png")).Must().BeTrue();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HelixExplorer.slnx")))
            dir = dir.Parent;

        return dir?.FullName ?? AppContext.BaseDirectory;
    }
}
