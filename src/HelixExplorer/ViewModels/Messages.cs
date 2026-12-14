namespace HelixExplorer.ViewModels;

/// <summary>Requests navigation of the active pane to a filesystem path (home, folder, or shell location).</summary>
public sealed record GlobalNavigationRequestMessage(string Path);

/// <summary>Requests opening a URL in the system default browser.</summary>
public sealed record OpenUrlRequestMessage(string Url);

/// <summary>Requests renaming a pinned favourite's display alias without touching the filesystem.</summary>
public sealed record PinAliasRenameRequestMessage(string Path, string? Alias);

/// <summary>Requests clearing a pinned favourite's custom alias back to its original label.</summary>
public sealed record PinAliasRestoreRequestMessage(string Path);

/// <summary>Requests moving a pinned favourite up (-1) or down (+1) in the shared pin order.</summary>
public sealed record PinMoveRequestMessage(string Path, int Delta);

/// <summary>Requests removing a pinned favourite with undo support.</summary>
public sealed record PinRemoveRequestMessage(string Path);

/// <summary>Requests restoring the most recently removed pinned favourite.</summary>
public sealed record PinUndoRemoveRequestMessage;

/// <summary>Requests dismissing the pending favourite-removal undo prompt.</summary>
public sealed record PinDismissUndoRequestMessage;
