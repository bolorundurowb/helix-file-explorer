using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Input;

namespace HelixExplorer.ViewModels;

public sealed partial class ShortcutEditorItem(MainWindowViewModel main, CommandDefinition<MainWindowViewModel> definition) : ObservableObject
{
    public string Id => definition.Id;
    public string Label => definition.Label;
    public string Scope => (CommandRegistry.IsPaneCommand(definition.Id) ? "File pane" : "Window") + " · " + definition.Category;
    public bool CanRemove => CommandRegistry.ResolveGesture(Id, main).Length > 0;
    public bool CanReset => main.KeyboardShortcuts.ContainsKey(Id);
    public string Gesture => CommandRegistry.ResolveGesture(Id, main) is { Length: > 0 } gesture
        ? PlatformGestures.Display(gesture) : "Unassigned";

    [ObservableProperty] private bool _isCapturing;
    [ObservableProperty] private string _captureMessage = string.Empty;
    [ObservableProperty] private bool _hasConflict;
    public string CaptureLabel => IsCapturing ? "Press shortcut" : Gesture;
    public bool HasCaptureMessage => CaptureMessage.Length > 0;
    public string CaptureAutomationName => $"Change shortcut for {Label}";
    public string RemoveAutomationName => $"Remove shortcut for {Label}";
    public string ResetAutomationName => $"Reset shortcut for {Label}";
    partial void OnIsCapturingChanged(bool value) => OnPropertyChanged(nameof(CaptureLabel));
    partial void OnCaptureMessageChanged(string value) => OnPropertyChanged(nameof(HasCaptureMessage));

    public void Refresh()
    {
        OnPropertyChanged(nameof(Gesture));
        OnPropertyChanged(nameof(CaptureLabel));
        RemoveCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
    }

    public IReadOnlyList<CommandDefinition<MainWindowViewModel>> FindConflicts(string gesture)
        => CommandRegistry.FindConflicts(Id, [gesture], main);

    public void Assign(string gesture, IReadOnlyList<string> displaced) => main.SetKeyboardShortcut(Id, gesture, displaced);

    [RelayCommand(CanExecute = nameof(CanRemove))] private void Remove() => main.SetKeyboardShortcut(Id, string.Empty);
    [RelayCommand(CanExecute = nameof(CanReset))] private void Reset()
    {
        var conflicts = CommandRegistry.FindConflicts(Id, CommandRegistry.DefaultShortcuts(definition), main).Select(other => other.Id).ToArray();
        main.SetKeyboardShortcut(Id, null, conflicts);
    }
}
