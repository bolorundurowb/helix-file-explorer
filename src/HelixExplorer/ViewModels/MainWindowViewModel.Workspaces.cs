using HelixExplorer.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    private readonly ISettingsStore _workspaceSettings;
    private bool _savingWorkspace;
    private static readonly StartupChoice HomeStartup = new(UiStrings.Get("Home"));
    private static readonly StartupChoice SessionStartup = new(UiStrings.Get("LastSession"), RestoreSession: true);
    private StartupChoice _startupSelection = SessionStartup;

    [ObservableProperty]
    private IReadOnlyList<StartupChoice> _startupChoices = [HomeStartup, SessionStartup];

    public StartupChoice StartupSelection
    {
        get => _startupSelection;
        set
        {
            if (value is null || !StartupChoices.Contains(value) || !SetProperty(ref _startupSelection, value))
                return;

            StartupWorkspaceId = value.WorkspaceId;
            _settingsCoordinator.ScheduleSave(settings =>
            {
                if (value.WorkspaceId is { } id && !settings.Workspaces.Any(workspace => workspace.Id == id))
                    return;

                settings.StartupWorkspaceId = value.WorkspaceId;
                if (value.WorkspaceId is null)
                    settings.RestoreSessionOnStartup = value.RestoreSession;
            });
        }
    }

    [ObservableProperty]
    private IReadOnlyList<SavedWorkspace> _workspaces = [];

    [ObservableProperty]
    private SavedWorkspace? _selectedWorkspace;

    [ObservableProperty]
    private string _workspaceName = string.Empty;

    [ObservableProperty]
    private bool _isWorkspaceManagerOpen;

    [ObservableProperty]
    private string _workspaceMessage = string.Empty;

    [ObservableProperty]
    private Guid? _startupWorkspaceId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowsingWorkspaces), nameof(IsNamingWorkspace), nameof(IsConfirmingWorkspaceChange), nameof(WorkspaceEditorTitle), nameof(WorkspaceEditorAction), nameof(WorkspaceConfirmation))]
    private WorkspaceEditorMode _workspaceEditor;

    public bool IsBrowsingWorkspaces => WorkspaceEditor == WorkspaceEditorMode.Browse;
    public bool IsNamingWorkspace => WorkspaceEditor is WorkspaceEditorMode.Create or WorkspaceEditorMode.Rename;
    public bool IsConfirmingWorkspaceChange => WorkspaceEditor is WorkspaceEditorMode.Replace or WorkspaceEditorMode.Delete;
    public bool HasWorkspaces => Workspaces.Count > 0;
    public bool HasSelectedWorkspace => SelectedWorkspace is not null;
    public bool IsSelectedWorkspaceAtStartup => SelectedWorkspace is { } selected && selected.Id == StartupWorkspaceId;
    public string WorkspaceEditorTitle => WorkspaceEditor switch
    {
        WorkspaceEditorMode.Create => UiStrings.Get("SaveThisWindow"),
        WorkspaceEditorMode.Rename => UiStrings.Get("RenameWorkspace"),
        WorkspaceEditorMode.Replace => UiStrings.Get("ReplaceSavedLayout"),
        WorkspaceEditorMode.Delete => UiStrings.Get("DeleteWorkspace2"),
        _ => string.Empty
    };
    public string WorkspaceEditorAction => WorkspaceEditor switch
    {
        WorkspaceEditorMode.Rename => UiStrings.Get("Rename"),
        WorkspaceEditorMode.Replace => UiStrings.Get("ReplaceLayout"),
        WorkspaceEditorMode.Delete => UiStrings.Get("DeleteWorkspace"),
        _ => UiStrings.Get("SaveWorkspace")
    };
    public string WorkspaceConfirmation => WorkspaceEditor == WorkspaceEditorMode.Replace
        ? UiStrings.Format("ReplaceTheSavedTabsAndLayoutOfWith", SelectedWorkspace?.Name)
        : UiStrings.Format("RemoveFromWorkspacesYourFilesAndOpenTabs", SelectedWorkspace?.Name);

    partial void OnWorkspacesChanged(IReadOnlyList<SavedWorkspace> value) => OnPropertyChanged(nameof(HasWorkspaces));
    partial void OnStartupWorkspaceIdChanged(Guid? value) => OnPropertyChanged(nameof(IsSelectedWorkspaceAtStartup));

    partial void OnSelectedWorkspaceChanged(SavedWorkspace? value)
    {
        OnPropertyChanged(nameof(HasSelectedWorkspace));
        OnPropertyChanged(nameof(IsSelectedWorkspaceAtStartup));
    }

    [RelayCommand]
    private async Task ShowWorkspacesAsync()
    {
        WorkspaceEditor = WorkspaceEditorMode.Browse;
        WorkspaceMessage = string.Empty;
        IsWorkspaceManagerOpen = true;
        try
        {
            await ReloadWorkspacesAsync(SelectedWorkspace?.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WorkspaceMessage = UiStrings.Get("WorkspacesCouldNotBeLoaded");
        }
    }

    [RelayCommand]
    private void CloseWorkspaces()
    {
        if (!IsBrowsingWorkspaces)
        {
            WorkspaceMessage = string.Empty;
            WorkspaceEditor = WorkspaceEditorMode.Browse;
            return;
        }

        IsWorkspaceManagerOpen = false;
    }

    [RelayCommand]
    private void BeginSaveWorkspace() => BeginWorkspaceEdit(WorkspaceEditorMode.Create);

    [RelayCommand]
    private void BeginRenameWorkspace() => BeginWorkspaceEdit(WorkspaceEditorMode.Rename);

    [RelayCommand]
    private void ConfirmReplaceWorkspace() => BeginWorkspaceEdit(WorkspaceEditorMode.Replace);

    [RelayCommand]
    private void ConfirmDeleteWorkspace() => BeginWorkspaceEdit(WorkspaceEditorMode.Delete);

    private void BeginWorkspaceEdit(WorkspaceEditorMode mode)
    {
        WorkspaceMessage = string.Empty;
        WorkspaceName = mode == WorkspaceEditorMode.Rename ? SelectedWorkspace?.Name ?? string.Empty : string.Empty;
        WorkspaceEditor = mode;
    }

    [RelayCommand]
    private async Task ApplyWorkspaceEditAsync()
    {
        if (_savingWorkspace || IsBrowsingWorkspaces)
            return;

        WorkspaceMessage = string.Empty;
        switch (WorkspaceEditor)
        {
            case WorkspaceEditorMode.Create: await SaveNewWorkspaceAsync(); break;
            case WorkspaceEditorMode.Rename: await RenameWorkspaceAsync(); break;
            case WorkspaceEditorMode.Replace: await UpdateWorkspaceAsync(); break;
            case WorkspaceEditorMode.Delete: await DeleteWorkspaceAsync(); break;
        }

        if (string.IsNullOrEmpty(WorkspaceMessage))
            WorkspaceEditor = WorkspaceEditorMode.Browse;
    }

    private async Task ReloadWorkspacesAsync(Guid? select)
    {
        var settings = await Task.Run(_workspaceSettings.Load);
        ApplyStartupSettings(settings);
        SelectedWorkspace = Workspaces.FirstOrDefault(workspace => workspace.Id == select)
            ?? Workspaces.FirstOrDefault(workspace => workspace.Id == StartupWorkspaceId)
            ?? Workspaces.FirstOrDefault();
    }

    private void ApplyStartupSettings(AppSettings settings)
    {
        Workspaces = settings.Workspaces.OrderBy(workspace => workspace.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        StartupChoices = [HomeStartup, SessionStartup,
            .. Workspaces.Select(workspace => new StartupChoice(UiStrings.Format("Workspace", workspace.Name), workspace.Id))];
        var selection = StartupChoices.FirstOrDefault(choice =>
            choice.WorkspaceId is not null && choice.WorkspaceId == settings.StartupWorkspaceId)
            ?? (settings.RestoreSessionOnStartup ? SessionStartup : HomeStartup);
        StartupWorkspaceId = selection.WorkspaceId;
        _startupSelection = selection;
        OnPropertyChanged(nameof(StartupSelection));
    }

    private SavedWorkspace SnapshotWorkspace(Guid id, string name)
    {
        var session = new SessionDocument
        {
            TabGroups = CaptureTabGroupSnapshots()
        };
        foreach (var tab in Tabs)
        {
            if (!tab.IsBrowserTab)
                continue;

            if (ReferenceEquals(tab, SelectedTab))
                session.ActiveTabIndex = session.Tabs.Count;

            session.Tabs.Add(tab.CreateSnapshot());
        }

        return new SavedWorkspace(id, name, session, SidebarWidth, IsSidebarCollapsed, IsSidebarRail);
    }

    internal void RestoreWorkspace(SavedWorkspace workspace)
    {
        RestoreTabGroups(workspace.Session.TabGroups);
        var previous = Tabs.ToArray();
        foreach (var snapshot in workspace.Session.Tabs)
        {
            var tab = CreateTab(applyDefaults: false);
            AddTab(tab);
            tab.RestoreFrom(snapshot);
        }

        if (Tabs.Count == previous.Length)
            AddTab(CreateDefaultTab());

        SelectedTab = Tabs[previous.Length + Math.Clamp(workspace.Session.ActiveTabIndex, 0, Tabs.Count - previous.Length - 1)];
        foreach (var tab in previous)
        {
            Tabs.Remove(tab);
            DetachTab(tab);
            tab.Dispose();
        }

        SidebarWidth = WindowLayoutCoordinator.ClampSidebarWidth(workspace.SidebarWidth);
        IsSidebarCollapsed = workspace.SidebarCollapsed;
        IsSidebarRail = workspace.SidebarRail;
        OnPropertyChanged(nameof(HasMultipleTabs));
        IsWorkspaceManagerOpen = false;
    }

    [RelayCommand]
    private void OpenWorkspace()
    {
        if (SelectedWorkspace is { } workspace)
            RestoreWorkspace(workspace);
    }

    [RelayCommand]
    private async Task OpenWorkspaceInNewWindowAsync()
    {
        if (SelectedWorkspace is not { } workspace)
            return;

        var window = await _windowHost.OpenWindowAsync();
        if (window.DataContext is MainWindowViewModel vm)
            vm.RestoreWorkspace(workspace);

        IsWorkspaceManagerOpen = false;
    }

    [RelayCommand]
    private Task SaveNewWorkspaceAsync()
    {
        var name = WorkspaceName.Trim();
        var snapshot = SnapshotWorkspace(Guid.NewGuid(), name);
        return EditWorkspacesAsync(settings =>
        {
            EnsureUniqueName(settings, snapshot.Name, snapshot.Id);
            settings.Workspaces.Add(snapshot);
        }, snapshot.Id);
    }

    [RelayCommand]
    private Task UpdateWorkspaceAsync()
    {
        if (SelectedWorkspace is not { } selected)
            return Task.CompletedTask;

        var snapshot = SnapshotWorkspace(selected.Id, selected.Name);
        return EditWorkspacesAsync(settings =>
        {
            var index = FindWorkspace(settings, selected.Id);
            settings.Workspaces[index] = snapshot with { Name = settings.Workspaces[index].Name };
        }, selected.Id);
    }

    [RelayCommand]
    private Task RenameWorkspaceAsync()
    {
        if (SelectedWorkspace is not { } selected)
            return Task.CompletedTask;

        var name = WorkspaceName.Trim();
        return EditWorkspacesAsync(settings =>
        {
            EnsureUniqueName(settings, name, selected.Id);
            var index = FindWorkspace(settings, selected.Id);
            settings.Workspaces[index] = settings.Workspaces[index] with { Name = name };
        }, selected.Id);
    }

    [RelayCommand]
    private Task DeleteWorkspaceAsync()
    {
        if (SelectedWorkspace is not { } selected)
            return Task.CompletedTask;

        return EditWorkspacesAsync(settings =>
        {
            settings.Workspaces.RemoveAt(FindWorkspace(settings, selected.Id));
            if (settings.StartupWorkspaceId == selected.Id)
                settings.StartupWorkspaceId = null;
        }, null);
    }

    private async Task EditWorkspacesAsync(Action<AppSettings> edit, Guid? select, string success = "")
    {
        if (_savingWorkspace)
            return;

        _savingWorkspace = true;
        try
        {
            await Task.Run(() => _workspaceSettings.Update(edit));
            await ReloadWorkspacesAsync(select);
            WorkspaceMessage = success;
        }
        catch (InvalidOperationException ex)
        {
            WorkspaceMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WorkspaceMessage = UiStrings.Get("WorkspacesCouldNotBeSaved");
        }
        finally
        {
            _savingWorkspace = false;
        }
    }

    private static int FindWorkspace(AppSettings settings, Guid id)
    {
        var index = settings.Workspaces.FindIndex(workspace => workspace.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException(UiStrings.Get("ThisWorkspaceWasRemovedFromAnotherWindow"));
    }

    private static void EnsureUniqueName(AppSettings settings, string name, Guid id)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(UiStrings.Get("EnterAWorkspaceName"));

        if (settings.Workspaces.Any(workspace => workspace.Id != id &&
            string.Equals(workspace.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(UiStrings.Get("AWorkspaceWithThatNameAlreadyExists"));
    }
}

public sealed record StartupChoice(string Label, Guid? WorkspaceId = null, bool RestoreSession = false);

public enum WorkspaceEditorMode
{
    Browse,
    Create,
    Rename,
    Replace,
    Delete
}
