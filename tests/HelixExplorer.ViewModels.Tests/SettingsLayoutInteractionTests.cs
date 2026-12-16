using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SettingsLayoutInteractionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(800, ThemeMode.Dark)]
    [InlineData(1360, ThemeMode.Light)]
    public void ReorderSidebarSection_shouldUpdateTheLayoutFromDragAndKeyboard(int width, ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"SettingsSidebar-{width}", new PixelSize(width, 900), theme,
            _ => { }, (window, vm) =>
            {
                vm.OpenSettingsCommand.Execute(null);
                window.UpdateLayout();
                var page = window.GetVisualDescendants().OfType<SettingsPage>().Single();
                var settings = (SettingsPageViewModel)page.DataContext!;
                settings.SelectSection(settings.Sections.Single(section => section.Key == "layout"));
                window.UpdateLayout();
                var list = page.FindControl<ItemsControl>("SidebarSectionEditorList")!;
                var initial = settings.SidebarSectionItems.Select(item => item.SectionId).ToArray();
                var source = SidebarRow(list, initial[0]);
                var target = SidebarRow(list, initial[1]);
                target.BringIntoView();
                window.UpdateLayout();
                var checkBox = source.GetVisualDescendants().OfType<CheckBox>().Single();
                checkBox.Focus(NavigationMethod.Tab);
                checkBox.IsFocused.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SettingsSidebarFocused-{width}"));

                var handle = source.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "⋮⋮");
                var grab = Centre(handle, window);
                var drop = Centre(target, window);
                window.MouseMove(grab);
                window.MouseDown(grab, MouseButton.Left);
                window.MouseMove(drop, RawInputModifiers.LeftMouseButton);
                window.MouseUp(drop, MouseButton.Left);

                settings.SidebarSectionItems[1].SectionId.Must().Be(initial[0]);
                vm.GetSidebarSectionOrder()[1].Must().Be(initial[0]);
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SettingsSidebarReordered-{width}"));
                window.UpdateLayout();
                var moved = SidebarRow(list, initial[0]).GetVisualDescendants().OfType<CheckBox>().Single();
                moved.Focus(NavigationMethod.Tab);
                window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);

                settings.SidebarSectionItems[0].SectionId.Must().Be(initial[0]);
                SidebarRow(list, initial[0]).GetVisualDescendants().OfType<CheckBox>().Single().IsFocused.Must().BeTrue();
                return Task.CompletedTask;
            });

        output.WriteLine(path);
    }

    private static Border SidebarRow(ItemsControl list, string section)
        => list.GetVisualDescendants().OfType<Border>().Single(border =>
            border.Classes.Contains("settingsRow") && border.DataContext is SidebarSectionEditorItem item
            && item.SectionId == section);

    private static Point Centre(Control control, Window window)
        => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
}
