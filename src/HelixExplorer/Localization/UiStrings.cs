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

    public static string CreateArchiveTitle => "Create archive";
    public static string CreateArchiveMenu => "Create archive…";
    public static string CheckArchiveMenu => "Check archive…";
    public static string ArchiveDefaultName => "Archive";
    public static string ArchiveChooseDestination => "Choose where to save the archive";
    public static string ArchiveChooseComparisonFolder => "Choose a folder to compare";
    public static string ArchiveNameRequired => "Enter a name for the archive.";
    public static string ArchiveNameInvalid => "This name contains characters that cannot be used in a file name.";
    public static string ArchiveNameIsSource => "The archive cannot replace one of the items being archived. Choose another name.";
    public static string ArchiveNameIsFolder => "A folder with this name already exists. Choose another name.";
    public static string ArchiveOperationBusy => "Another file operation is running. Wait for it to finish, then try again.";
    public static string ArchiveReplaceTitle(string name) => $"Replace {name}?";
    public static string ArchiveReplaceMessage => "The existing archive stays in place until the new one is complete. Once replaced, it cannot be restored with Undo.";
    public static string CreatingNamedArchive(string name) => $"Creating {name}…";
    public static string VerifyingNamedArchive(string name) => $"Checking {name}…";
    public static string CreatedNamedArchive(string name, int files, string size, bool verified)
        => $"Created {name} ({Files(files)}, {size}){(verified ? " and verified its contents" : string.Empty)}";
    public static string CreateNamedArchiveFailed(string name) => $"Could not create {name}";
    public static string CreateNamedArchiveCancelled(string name) => $"Cancelled creating {name}";
    public static string ExistingArchiveUnchanged => "The existing archive was not changed.";
    public static string ArchiveFailedVerification => "The new archive did not pass its integrity check, so it was not saved.";

    public static string ArchiveVerifiedTitle => "No problems found";
    public static string ArchiveVerifiedDetail(int files) => files == 0
        ? "The archive is readable and contains no files."
        : $"{Files(files)} matched the {(files == 1 ? "checksum" : "checksums")} stored in the archive.";
    public static string ArchiveIncompleteTitle => "Could not check everything";
    public static string ArchiveDamagedTitle => "This archive is damaged";
    public static string ArchiveCounts(int verified, int damaged, int uncheckedFiles)
        => $"{verified} verified · {damaged} damaged · {uncheckedFiles} not checked";
    public static string ArchiveTestStoppedTitle => "Test stopped";
    public static string ArchiveTestStoppedDetail => "The archive was not fully checked, so its condition is unknown.";
    public static string ArchiveTestPassed(string name) => $"Checked {name}: no problems found";
    public static string ArchiveTestIncomplete(string name) => $"Checked {name}: some contents could not be verified";
    public static string ArchiveTestDamaged(string name) => $"Checked {name}: the archive is damaged";
    public static string ArchiveTestStopped(string name) => $"Stopped checking {name}";
    public static string WholeArchive => "Whole archive";

    public static string ArchiveMatchesTitle => "Paths and sizes match";
    public static string ArchiveMatchesDetail(int files) => $"{Files(files)} matched. File contents were not compared.";
    public static string ArchiveDiffersTitle(int differences) => $"{differences} {(differences == 1 ? "difference" : "differences")} found";
    public static string ArchiveComparisonCounts(int matching, int differentSize, int archiveOnly, int folderOnly)
        => $"{matching} matching · {differentSize} different size · {archiveOnly} only in archive · {folderOnly} only in folder";
    public static string ArchiveComparisonIncompleteTitle => "Comparison is incomplete";
    public static string ArchiveComparisonUnread(int count) => $"{count} {(count == 1 ? "item" : "items")} could not be compared.";
    public static string ArchiveNothingToCompareTitle => "Nothing to compare";
    public static string ArchiveNothingToCompareDetail => "Neither the archive nor the folder contains any files.";
    public static string ArchiveComparedInside(string folder) => $"Compared from inside “{folder}”, the archive’s top-level folder.";
    public static string ArchiveComparisonFailedTitle => "Could not compare";
    public static string ArchiveUnreadable => "The archive could not be read. It may be damaged. Test its integrity to find out more.";
    public static string ArchiveComparisonStoppedTitle => "Comparison stopped";
    public static string ArchiveComparisonStoppedDetail => "No result is available.";
    public static string ArchiveStatusSame => "Same size";
    public static string ArchiveStatusDifferent => "Different size";
    public static string ArchiveStatusArchiveOnly => "Only in archive";
    public static string ArchiveStatusFolderOnly => "Only in folder";
    public static string ArchiveStatusConflict => "File and folder";
    public static string ArchiveStatusUnread => "Not compared";
    public static string ArchiveSizes(string archiveSize, string folderSize) => $"Archive {archiveSize} · Folder {folderSize}";

    private static string Files(int count) => $"{count} {(count == 1 ? "file" : "files")}";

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
