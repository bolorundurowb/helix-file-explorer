using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using HelixExplorer.Input;
using HelixExplorer.Localization;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ArchiveDialogTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200, 100)]
    [InlineData(ThemeMode.Dark, 1200, 100)]
    [InlineData(ThemeMode.Light, 640, 125)]
    public void ArchiveCreationView_shouldCreateAnArchiveUsingTheKeyboard(ThemeMode theme, int width, int scale)
    {
        using var workspace = new ArchiveWorkspace();
        workspace.Write("Coastal survey.zip", "existing");

        Capture(workspace, $"ArchiveCreateDone-{theme}", theme, width, async (window, vm) =>
        {
            vm.InterfaceScale = scale;
            var pane = await ShowFolderAsync(window, vm, workspace);
            pane.UpdateSelection([pane.Entries.Single(entry => entry.Name == "Coastal survey")]);
            var grid = await OpenFromMenuAsync(window, pane, UiStrings.CreateArchiveMenu, $"ArchiveMenu-{theme}-{width}-after");
            await WaitFor(() => vm.IsArchiveCreationOpen);
            var view = window.FindControl<ArchiveCreationView>("ArchiveCreationPanel")!;
            var name = view.FindControl<TextBox>("NameField")!;
            await WaitFor(() => name.IsFocused);
            Save(window, $"ArchiveCreate-{theme}-{width}-after");

            var format = view.FindControl<ComboBox>("FormatField")!;
            format.Focus(NavigationMethod.Tab).Must().BeTrue();
            format.IsDropDownOpen = true;
            await WaitFor(() => format.ContainerFromIndex(3) is not null);
            format.ContainerFromIndex(3)!.IsEnabled.Must().BeFalse();
            format.ContainerFromIndex(1)!.IsEnabled.Must().BeTrue();
            Save(window, $"ArchiveFormats-{theme}-{width}-after");
            Press(window, Key.Escape, PhysicalKey.Escape);
            format.IsDropDownOpen.Must().BeFalse();
            vm.IsArchiveCreationOpen.Must().BeTrue();

            vm.ArchiveCreation.SelectedFormat = vm.ArchiveCreation.Formats.Single(item => item.Label == "TAR");
            window.UpdateLayout();
            view.FindControl<ComboBox>("LevelField")!.IsEffectivelyEnabled.Must().BeFalse();
            view.FindControl<CheckBox>("VerifyField")!.IsEffectivelyEnabled.Must().BeFalse();
            view.FindControl<TextBlock>("VerifyHint")!.IsEffectivelyVisible.Must().BeTrue();
            Save(window, $"ArchiveTar-{theme}-{width}-after");

            vm.ArchiveCreation.SelectedFormat = vm.ArchiveCreation.Formats.Single(item => item.Label == "ZIP");
            vm.ArchiveCreation.SelectedLevel!.Level.Must().Be(ArchiveCompressionLevel.Balanced);
            vm.ArchiveCreation.Name = "Coastal survey";
            name.Focus().Must().BeTrue();
            Press(window, Key.Enter, PhysicalKey.Enter);
            var back = view.FindControl<Button>("BackButton")!;
            await WaitFor(() => back.IsFocused);
            Save(window, $"ArchiveReplace-{theme}-{width}-after");
            Press(window, Key.Escape, PhysicalKey.Escape);
            await WaitFor(() => name.IsFocused);
            vm.IsArchiveCreationOpen.Must().BeTrue();

            Press(window, Key.Escape, PhysicalKey.Escape);
            vm.IsArchiveCreationOpen.Must().BeFalse();
            await WaitFor(() => grid.IsKeyboardFocusWithin);

            await vm.OpenArchiveCreationAsync(pane);
            await WaitFor(() => name.IsFocused);
            vm.ArchiveCreation.Name = "December survey";
            Press(window, Key.Enter, PhysicalKey.Enter);
            await WaitFor(() => !vm.IsArchiveCreationOpen);
            await vm.ArchiveCreation.PendingCreation.WaitAsync(TimeSpan.FromSeconds(10));

            pane.Entries.Any(entry => entry.Name == "December survey.zip").Must().BeTrue();
            File.ReadAllText(workspace.PathTo("Coastal survey.zip")).Must().Be("existing");
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, 100)]
    [InlineData(ThemeMode.Dark, 1200, 100)]
    [InlineData(ThemeMode.Light, 640, 125)]
    public void ArchiveCheckView_shouldShowDamageAndFolderDifferences(ThemeMode theme, int width, int scale)
    {
        using var workspace = new ArchiveWorkspace();

        Capture(workspace, $"ArchiveCheckClosed-{theme}", theme, width, async (window, vm) =>
        {
            var archive = await workspace.CreateArchiveAsync();
            vm.InterfaceScale = scale;
            var pane = await ShowFolderAsync(window, vm, workspace);
            pane.UpdateSelection([pane.Entries.Single(entry => entry.FullPath == archive)]);
            var grid = await OpenFromMenuAsync(window, pane, UiStrings.CheckArchiveMenu, $"ArchiveCheckMenu-{theme}-{width}-after");
            await WaitFor(() => vm.IsArchiveCheckOpen);
            var view = window.FindControl<ArchiveCheckView>("ArchiveCheckPanel")!;
            var test = view.FindControl<Button>("TestButton")!;
            await WaitFor(() => test.IsFocused);
            view.FindControl<ArchiveOutcomeView>("IntegrityResult")!.IsVisible.Must().BeFalse();
            Save(window, $"ArchiveCheck-{theme}-{width}-after");

            Press(window, Key.Space, PhysicalKey.Space);
            await WaitFor(() => vm.ArchiveCheck.IntegrityOutcome is not null && test.IsFocused);
            vm.ArchiveCheck.IntegrityOutcome!.IsPassed.Must().BeTrue();
            var compare = view.FindControl<Button>("CompareButton")!;
            compare.Focus(NavigationMethod.Tab).Must().BeTrue();
            Press(window, Key.Space, PhysicalKey.Space);
            await WaitFor(() => vm.ArchiveCheck.ComparisonOutcome is not null && compare.IsFocused);
            vm.ArchiveCheck.ComparisonOutcome!.IsPassed.Must().BeTrue();
            Save(window, $"ArchivePassed-{theme}-{width}-after");

            ArchiveWorkspace.Corrupt(archive);
            workspace.Write("Coastal survey/Read me.txt", "Shorter");
            workspace.Write("Coastal survey/Late notes.txt", "Added after the archive was made.");
            await vm.ArchiveCheck.TestIntegrityCommand.ExecuteAsync(null);
            await vm.ArchiveCheck.CompareCommand.ExecuteAsync(null);
            window.UpdateLayout();
            vm.IsStatusCentreOpen.Must().BeFalse();
            view.FindControl<ListBox>("IssueList")!.IsEffectivelyVisible.Must().BeTrue();
            view.FindControl<ListBox>("ComparisonList")!.ItemCount.Must().Be(2);
            Save(window, $"ArchiveDamaged-{theme}-{width}-after");

            Press(window, Key.Escape, PhysicalKey.Escape);
            vm.IsArchiveCheckOpen.Must().BeFalse();
            await WaitFor(() => grid.IsKeyboardFocusWithin);
        });
    }

    [Fact]
    public void ArchiveCheckView_shouldNotLookSuccessful_whenTheFormatHasNoChecksums()
    {
        using var workspace = new ArchiveWorkspace();

        Capture(workspace, "ArchiveIncomplete-Light-1200-after", ThemeMode.Light, 1200, async (window, vm) =>
        {
            var archive = await workspace.CreateArchiveAsync("Coastal survey.tar", ArchiveFormat.Tar);
            var pane = await ShowFolderAsync(window, vm, workspace);
            pane.UpdateSelection([pane.Entries.Single(entry => entry.FullPath == archive)]);
            await vm.OpenArchiveCheckAsync(pane);

            await vm.ArchiveCheck.TestIntegrityCommand.ExecuteAsync(null);

            window.UpdateLayout();
            var result = window.FindControl<ArchiveCheckView>("ArchiveCheckPanel")!.FindControl<ArchiveOutcomeView>("IntegrityResult")!;
            result.FindControl<TextBlock>("OutcomeTitle")!.Text.Must().Be(UiStrings.ArchiveIncompleteTitle);
        });
    }

    [Fact]
    public void KeyBindings_shouldNotReachTheFilesBehind_whenADialogueIsOpen()
    {
        using var workspace = new ArchiveWorkspace();

        Capture(workspace, "ArchiveShortcuts", ThemeMode.Light, 1200, async (window, vm) =>
        {
            var archive = await workspace.CreateArchiveAsync();
            var pane = await ShowFolderAsync(window, vm, workspace);
            pane.UpdateSelection([pane.Entries.Single(entry => entry.FullPath == archive)]);
            await vm.OpenArchiveCheckAsync(pane);
            await WaitFor(() => window.FindControl<ArchiveCheckView>("ArchiveCheckPanel")!.FindControl<Button>("TestButton")!.IsFocused);

            window.KeyPress(Key.A, PlatformGestures.PrimaryModifier == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control,
                PhysicalKey.A, null);

            pane.SelectedCount.Must().Be(1);
            vm.IsArchiveCheckOpen.Must().BeTrue();
        });
    }

    [Fact]
    public void ArchiveCommands_shouldFollowTheSelection_inTheMenuAndPalette()
    {
        using var workspace = new ArchiveWorkspace();

        Capture(workspace, "ArchiveCommands", ThemeMode.Light, 1200, async (window, vm) =>
        {
            var archive = await workspace.CreateArchiveAsync();
            var create = CommandRegistry.Palette.Single(command => command.Id == "file.createArchive");
            var check = CommandRegistry.Palette.Single(command => command.Id == "file.checkArchive");
            var pane = await ShowFolderAsync(window, vm, workspace);
            CommandRegistry.IsPaneCommand(create.Id).Must().BeTrue();
            CommandRegistry.IsPaneCommand(check.Id).Must().BeTrue();

            pane.UpdateSelection([]);
            create.CanExecute!(vm).Must().BeFalse();
            check.CanExecute!(vm).Must().BeFalse();

            pane.UpdateSelection([pane.Entries.Single(entry => entry.Name == "Budget.csv")]);
            create.CanExecute!(vm).Must().BeTrue();
            check.CanExecute!(vm).Must().BeFalse();

            pane.UpdateSelection([pane.Entries.Single(entry => entry.FullPath == archive)]);
            pane.CanCreateArchive.Must().BeTrue();
            check.CanExecute!(vm).Must().BeTrue();

            pane.NavigateTo(ArchivePath.Combine(archive, string.Empty));
            await pane.RefreshAsync();
            create.CanExecute!(vm).Must().BeFalse();
            pane.ArchiveToCheck.Must().Be(archive);
        });
    }

    private void Capture(ArchiveWorkspace workspace, string name, ThemeMode theme, int width, Func<MainWindow, MainWindowViewModel, Task> arrange)
        => output.WriteLine(HeadlessScreenshot.Capture(name, new PixelSize(width, 760), theme, services =>
        {
            services.AddSingleton<IFileSystemProvider>(workspace);
            services.AddSingleton<IArchiveProvider>(workspace.Archives);
        }, arrange));

    private void Save(Window window, string name) => output.WriteLine(HeadlessScreenshot.SaveFrame(window, name));

    private static async Task<PaneViewModel> ShowFolderAsync(Window window, MainWindowViewModel vm, ArchiveWorkspace workspace)
    {
        var pane = vm.ActivePane!;
        pane.NavigateTo(workspace.Root);
        await pane.RefreshAsync();
        window.UpdateLayout();
        return pane;
    }

    private async Task<DataGrid> OpenFromMenuAsync(Window window, PaneViewModel pane, string header, string screenshot)
    {
        var view = window.GetVisualDescendants().OfType<PaneView>().Single(item => item.IsEffectivelyVisible && item.DataContext == pane);
        var grid = view.FindControl<DataGrid>("DetailsGrid")!;
        var menu = (ContextMenu)view.FindResource("EntryContextMenu")!;
        var height = window.Height;
        window.Height = 1040;
        window.UpdateLayout();
        menu.Open(grid);
        await Task.Yield();
        window.UpdateLayout();
        var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, header));
        menu.Items.OfType<MenuItem>().Last(entry => entry.IsVisible).BringIntoView();
        Save(window, screenshot);
        item.IsVisible.Must().BeTrue();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        window.Height = height;
        return grid;
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }
}