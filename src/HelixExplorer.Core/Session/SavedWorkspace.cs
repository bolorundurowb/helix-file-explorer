namespace HelixExplorer.Core.Session;

public sealed record SavedWorkspace(
    Guid Id,
    string Name,
    SessionDocument Session,
    double SidebarWidth,
    bool SidebarCollapsed,
    bool SidebarRail);
