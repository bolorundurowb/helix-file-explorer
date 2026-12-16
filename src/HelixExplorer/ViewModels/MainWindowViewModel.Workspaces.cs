using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    private readonly ISettingsStore _workspaceSettings;
    private bool _savingWorkspace;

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

    partial void OnSelectedWorkspaceChanged(SavedWorkspace? value)
    {
        if (value is not null)
            WorkspaceName = value.Name;
    }

    [RelayCommand]
    private async Task ShowWorkspacesAsync()
    {
        IsWorkspaceManagerOpen = true;
        WorkspaceMessage = string.Empty;
        await ReloadWorkspacesAsync(null);
    }

    [RelayCommand]
    private void CloseWorkspaces() => IsWorkspaceManagerOpen = false;

    private async Task ReloadWorkspacesAsync(Guid? select)
    {
        var settings = await Task.Run(_workspaceSettings.Load);
        Workspaces = settings.Workspaces.OrderBy(workspace => workspace.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        SelectedWorkspace = Workspaces.FirstOrDefault(workspace => workspace.Id == select);
    }

    private SavedWorkspace SnapshotWorkspace(Guid id, string name)
    {
        var session = new SessionDocument();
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

    [RelayCommand]
    private Task SetStartupWorkspaceAsync()
    {
        if (SelectedWorkspace is not { } selected)
            return Task.CompletedTask;

        return EditWorkspacesAsync(settings =>
        {
            FindWorkspace(settings, selected.Id);
            settings.StartupWorkspaceId = selected.Id;
        }, selected.Id, "This workspace will open at startup.");
    }

    [RelayCommand]
    private Task ClearStartupWorkspaceAsync()
        => EditWorkspacesAsync(settings => settings.StartupWorkspaceId = null, SelectedWorkspace?.Id,
            "The normal startup preference has been restored.");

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
            WorkspaceMessage = "Workspaces could not be saved.";
        }
        finally
        {
            _savingWorkspace = false;
        }
    }

    private static int FindWorkspace(AppSettings settings, Guid id)
    {
        var index = settings.Workspaces.FindIndex(workspace => workspace.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException("This workspace was removed from another window.");
    }

    private static void EnsureUniqueName(AppSettings settings, string name, Guid id)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Enter a workspace name.");

        if (settings.Workspaces.Any(workspace => workspace.Id != id &&
            string.Equals(workspace.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A workspace with that name already exists.");
    }
}
