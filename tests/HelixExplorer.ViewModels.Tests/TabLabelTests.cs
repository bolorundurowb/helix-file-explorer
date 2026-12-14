using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using HelixExplorer.Core.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class TabLabelTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1180, ThemeMode.Light)]
    [InlineData(820, ThemeMode.Dark)]
    public void CloseOtherTabs_shouldKeepPinnedLabels_whenFoldersShareAName(int width, ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"TabsAfter-{theme}", new PixelSize(width, 560), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IVolumeProvider, HeadlessScreenshotTests.SampleLocations>();
            services.AddSingleton<IFileSystemProvider, HeadlessScreenshotTests.SampleLocations>();
        }, async (window, vm) =>
        {
            var first = vm.SelectedTab!;
            first.LeftPane.NavigateTo(@"C:\Studio\Alpha\Work\Reports");
            await first.LeftPane.RefreshAsync();
            vm.NewTabCommand.Execute(null);
            var second = vm.SelectedTab!;
            second.LeftPane.NavigateTo(@"C:\Studio\Beta\Work\Reports");
            await second.LeftPane.RefreshAsync();
            second.SetTintCommand.Execute("#E46D34");
            window.UpdateLayout();

            first.Title.Must().Be("Reports · Alpha");
            second.Title.Must().Be("Reports · Beta");
            vm.NewTabCommand.Execute(null);
            var third = vm.SelectedTab!;
            third.LeftPane.NavigateTo(@"C:\Studio\Gamma\Reports");
            await third.LeftPane.RefreshAsync();
            first.Title.Must().Be("Reports · Alpha");
            third.Title.Must().Be("Reports · Gamma");
            third.CloseCommand.Execute(null);
            vm.SelectedTab = second;
            second.TogglePinCommand.Execute(null);
            vm.MoveTab(1, 0);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"TabsPinned-{theme}"));
            second.RenameTabCommand.Execute(null);
            window.Dispatcher.RunJobs();
            window.UpdateLayout();
            var editor = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "TabLabelEditor" && b.IsVisible);
            editor.IsKeyboardFocusWithin.Must().BeTrue();
            window.KeyTextInput("Monthly");
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"TabsEditing-{theme}"));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            second.Title.Must().Be("Monthly");
            second.LeftPane.CurrentPath.Must().Be(@"C:\Studio\Beta\Work\Reports\");
            first.Title.Must().Be("Reports");

            vm.NewTabCommand.Execute(null);
            first.CloseOtherTabsCommand.Execute(null);
            vm.Tabs.Count.Must().Be(2);
            vm.Tabs[0].IsPinned.Must().BeTrue();
            first.CloseTabsToLeftCommand.CanExecute(null).Must().BeFalse();
            window.UpdateLayout();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"TabsLabelled-{theme}"));
            second.ResetLabelCommand.Execute(null);
            second.Title.Must().Be("Reports · Beta");
            second.TogglePinCommand.Execute(null);
            first.CloseTabsToLeftCommand.CanExecute(null).Must().BeTrue();
            second.TogglePinCommand.Execute(null);
            second.CloseCommand.Execute(null);
            vm.Tabs.Count.Must().Be(1);
            first.Title.Must().Be("Reports");
        });
        output.WriteLine(path);
    }

    [Fact]
    public void SaveSession_shouldRestoreTheSelectedBrowserTab_whenSettingsPrecedesIt()
    {
        var root = Directory.CreateTempSubdirectory("tab-session-");
        try
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                var services = HeadlessWindowServices.Create(root.FullName);
                services.AddSingleton<ISessionStore>(new JsonSessionStore(Path.Combine(root.FullName, "session.json")));
                services.AddSingleton<IQuickAccessProvider, HeadlessScreenshotTests.SampleLocations>();
                services.AddSingleton<IVolumeProvider, HeadlessScreenshotTests.SampleLocations>();
                services.AddSingleton<IFileSystemProvider, HeadlessScreenshotTests.SampleLocations>();
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var original = provider.CreateScope();
                var vm = original.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(false, @"C:\Studio\Alpha\Reports");
                vm.OpenSettingsCommand.Execute(null);
                vm.NewTabCommand.Execute(null);
                var pinned = vm.SelectedTab!;
                pinned.LeftPane.NavigateTo(@"C:\Studio\Beta\Reports");
                pinned.TogglePinCommand.Execute(null);
                pinned.Label = "Monthly";
                pinned.SetTintCommand.Execute("#E46D34");
                vm.NewTabCommand.Execute(null);
                vm.SelectedTab = pinned;

                vm.SaveSession();
                using var restored = provider.CreateScope();
                var reopened = restored.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                reopened.InitializeWindow(true);

                reopened.Tabs.Count.Must().Be(3);
                reopened.SelectedTab.Must().Be(reopened.Tabs[1]);
                reopened.Tabs[1].Title.Must().Be("Monthly");
                reopened.Tabs[1].IsPinned.Must().BeTrue();
                reopened.Tabs[1].Tint.Must().Be(pinned.Tint);
                reopened.Tabs[1].LeftPane.CurrentPath.Must().Be(@"C:\Studio\Beta\Reports\");
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
