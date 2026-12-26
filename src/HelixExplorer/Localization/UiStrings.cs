namespace HelixExplorer.Localization;

/// <summary>Single table of user-facing strings for localization review.</summary>
public static class UiStrings
{
    public static string PreviewBuildLabel => "Preview";

    public static string ClipboardHasNoFiles => "No files, images or text to paste";

    public static string PasteFailed => "Paste failed";

    public static string DropFailed => "Drop failed";

    public static string DeleteFailed => "Delete failed";

    public static string OperationCancelled => "Operation cancelled";

    public static string OperationCompleteTitle => "Operation complete";

    public static string OperationFailedTitle => "Operation failed";

    public static string RenameFailed => "Rename failed";
    public static string ChangeFileExtension => "Change file extension?";
    public static string ConfirmRename => "Rename";
    public static string FileHoverSize(string size) => $"Size: {size}";
    public static string FileHoverModified(string modified) => $"Date modified: {modified}";
    public static string ConfirmFileExtensionChange(string oldName, string newName)
        => $"Renaming ‘{oldName}’ to ‘{newName}’ changes its file extension. The file may no longer open as expected.";

    public static string NewFolderFailed => "Could not create folder";

    public static string CompressToZipFailed => "Could not create archive";

    public static string ExtractFailed => "Could not extract";

    public static string OpenInTerminalFailed => "Could not open terminal";

    public static string CopyPathFailed => "Could not copy path";

    public static string ShowPropertiesFailed => "Could not open properties";

    public static string ShowMoreOptionsFailed => "Could not show more options";
    public static string FinderMoreOptions => "More options";
    public static string RevealInFinder => "Reveal in Finder";
    public static string QuickLook => "Quick Look";
    public static string OpenWith => "Open with…";
    public static string GetInfo => "Get Info";

    public static string ListBranchesFailed => "Could not list branches";

    public static string CheckoutBranchFailed(string branch) => $"Could not checkout {branch}";

    public static string MovedItems(int count) => $"Moved {count} item{(count == 1 ? "" : "s")}";

    public static string CopiedItems(int count) => $"Copied {count} item{(count == 1 ? "" : "s")}";

    public static string MovingItems => "Moving items…";

    public static string CopyingItems => "Copying items…";

    public static string DeletingItems => "Deleting items…";

    public static string DeletedItems(int count) => $"Deleted {count} item{(count == 1 ? "" : "s")}";

    public static string NoItemsDeleted => "No items were deleted";

    public static string PermanentlyDeleteTitle => "Permanently delete?";

    public static string DeletePermanentlyButton => "Delete permanently";

    public static string CancelButton => "Cancel";

    /// <summary>
    /// Names the one selected file, or the count when more than one item is selected.
    /// </summary>
    public static string PermanentlyDeleteMessage(string? singleName, int count)
    {
        if (count == 1 && !string.IsNullOrWhiteSpace(singleName))
            return $"\"{singleName}\" will be permanently deleted and cannot be restored.";

        var noun = count == 1 ? "item" : "items";
        return $"{count} {noun} will be permanently deleted and cannot be restored.";
    }

    public static string RecycleBinName => OperatingSystem.IsMacOS() ? "Trash" : "Recycle Bin";

    public static string EmptyRecycleBinTitle => $"Empty {RecycleBinName}?";

    public static string EmptyRecycleBinButton => $"Empty {RecycleBinName}";

    public static string EmptyRecycleBinMessage => $"All items in the {RecycleBinName} will be permanently deleted.";

    public static string RecycleBinEmptied => $"{RecycleBinName} emptied";

    public static string RestoredFromRecycleBin => "Restored selected item(s)";

    public static string RestoreDestination => "Choose a folder to restore the item to";

    public static string RestoreFailed => "Restore failed";

    public static string EmptyRecycleBinFailed => $"Empty {RecycleBinName} failed";

    public static string PathCopied => "Path copied";

    public static string PathsCopied => "Paths copied";

    public static string Extracted => "Extracted";

    public static string Extracting => "Extracting…";

    public static string CreatingArchive => "Creating archive…";

    public static string CreatedArchive(string name) => $"Created {name}";

    public static string FolderColored(string name) => $"Coloured {name}";

    public static string FolderColorCleared(string name) => $"Cleared colour for {name}";

    public static string PathIsNotADirectory => "The path is not a directory";

    public static string FolderNotFound => "The folder could not be found";

    public static string FolderIconChanged(string name) => $"Set icon for {name}";

    public static string FolderIconCleared(string name) => $"Cleared icon for {name}";

    public static string SetFolderIconFailed => "Could not set folder icon";

    public static string NoItemsCopied => "No items copied";

    public static string NetworkDiscoveryBanner => "Discovering network shares…";

    public static string NetworkDiscoveryFailed => "Network discovery unavailable";

    public static string PartialListing => "Some locations or items could not be accessed; results may be incomplete.";

    public static string NetworkConnectionFailed => "Could not connect to the network location";

    public static string NetworkOfflineCachedTitle => "Offline · Showing cached items";

    public static string NetworkOfflineCachedTimestamp(string formattedTime) => $"Last updated {formattedTime}";

    public static string NetworkOfflineNoCacheDetail => "No cached data is available for this network location.";

    public static string RetryButton => "Retry";

    public const string MoveToNewFolder = "Move to new folder";
    public static string NewFolderDefaultName => "New Folder";

    public static string ExtractLocationUnknown => "Could not determine extract location";

    public static string RestorePartiallyFailed(int failed)
        => $"Could not restore {failed} item{(failed == 1 ? "" : "s")}";

    public static string Undoing => "Undoing…";

    public static string Redoing => "Redoing…";

    public static string NothingToUndo => "Nothing to undo";

    public static string NothingToRedo => "Nothing to redo";

    public static string UndoFailed => "Undo failed";

    public static string RedoFailed => "Redo failed";

    public static string UndoBusy => "Wait for the current operation to finish";

    public static string UndoStale => "The files have changed since then";

    public static string UndoStaleDetail =>
        "The items involved have been moved, renamed, or deleted since that operation, so it can no longer be reversed.";

    public static string UndidOperation(string description) => $"Undid {description}";

    public static string RedidOperation(string description) => $"Redid {description}";

    public static string UndoCopyDescription(int count) => $"copy of {count} item{(count == 1 ? "" : "s")}";

    public static string UndoMoveDescription(int count) => $"move of {count} item{(count == 1 ? "" : "s")}";

    public static string UndoDeleteDescription(int count) => $"delete of {count} item{(count == 1 ? "" : "s")}";

    public static string UndoRenameDescription(string name) => $"rename to {name}";

    public static string UndoNewFolderDescription => "new folder";

    public static string UndoExtractDescription(int count) => $"extract of {count} item{(count == 1 ? "" : "s")}";

    public static string UndoCompressDescription(string name) => $"creating {name}";

    public static string FavouriteRemoved(string label) => $"Removed \"{label}\"";

    public const string AddToFavourites = "Add to favourites";
    public const string RemoveFromFavourites = "Remove from favourites";

    public static string UndoRemoveFavourite(string label) => $"Undo removing \"{label}\"";

    public static string MissingFavouriteTarget => "Target not found";
}
