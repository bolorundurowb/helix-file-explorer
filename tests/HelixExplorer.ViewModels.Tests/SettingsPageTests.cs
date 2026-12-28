using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SettingsPageTests
{
    [Theory]
    [InlineData("en-NG")]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("zh-Hans")]
    [InlineData("ru")]
    public void SelectedLanguage_shouldPersistTheCultureChosenInAppearance(string cultureName)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = new JsonSettingsStore(Path.Combine(root.FullName, "settings.json"));
            store.Save(new AppSettings { AutoCheckForUpdates = false });

            HeadlessScreenshot.Capture($"LanguageChoice-{cultureName}", new PixelSize(900, 720), ThemeMode.Light,
                services => services.AddSingleton<ISettingsStore>(store), async (window, vm) =>
                {
                    vm.OpenSettingsCommand.Execute(null);
                    var settings = vm.SelectedTab!.Settings!;
                    settings.SelectSection(settings.Sections.Single(section => section.Key == "appearance"));
                    await Task.Yield();
                    window.UpdateLayout();
                    var selector = window.GetVisualDescendants().OfType<ComboBox>()
                        .Single(control => control.Name == "LanguageChoice" && control.IsEffectivelyVisible);
                    selector.SelectedItem.Must().Be(UiLanguage.Resolve(null));

                    selector.SelectedItem = selector.Items.OfType<UiLanguage>()
                        .Single(choice => choice.CultureName == cultureName);

                    vm.SelectedLanguage.CultureName.Must().Be(cultureName);
                });

            store.Load().UiLanguage.Must().Be(cultureName);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
