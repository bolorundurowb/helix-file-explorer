# Changelog

User-facing changes to Helix Explorer are recorded here, newest release first.

## Unreleased

## [3.1.1](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.1.1) (2026-12-28)

### Added

- Run the Windows portable ZIP from an extracted folder without changing an installed Helix Explorer profile. Settings, session, database and logs stay beside the application, and a read-only folder is reported instead of writing elsewhere.

- Read release notes, see package size and live download speed, and download the package matching your distribution in the update dialogue.

- Verify Windows and macOS downloads against the SHA-256 checksums in each release’s `SHA256SUMS` file.

### Changed

- Keep browsing responsive by loading icons for visible items first, cancelling outdated folder and Git work, and releasing a closed tab's watchers and images.

### Fixed

- In Grid view, hold Shift and press Left or Right to extend the selection to the neighbouring file or folder. ([#190](https://github.com/bolorundurowb/helix-file-explorer/issues/190))

## [3.1.0](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.1.0) (2026-12-28)

### Added

- Choose the system language, English (Nigeria), French, Spanish, Simplified Chinese or Russian in Settings under Appearance. Restart Helix Explorer to apply the change.

### Fixed

- Hovering a tab no longer shows the plain title-and-path tooltip on top of the tab preview card. The tooltip remains available when tab preview summaries are turned off.

## [3.0.0](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.0.0) (2026-12-27)

This stable release includes the 3.0.0 preview features, including Apple Silicon macOS support, indexed search, folder size analysis, duplicate finding, nested archives and in-app updates.

### Fixed

- In Details view, rename a selected item by clicking its name, and open it when double-clicking Date modified, Type or Size. ([#191](https://github.com/bolorundurowb/helix-file-explorer/issues/191))

- Select a Details row in dark mode without a separate white outline around the current cell or file icon. ([#192](https://github.com/bolorundurowb/helix-file-explorer/issues/192))

### Changed

- Install Helix Explorer with the updated PolyInstall setup wizard.

## [3.0.0-preview.4](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.0.0-preview.4) (2026-12-26)

### Added

- Enable filename indexing for chosen folders and search across them with coverage, freshness and controls for exclusions, pausing and rebuilding. ([#108](https://github.com/bolorundurowb/helix-file-explorer/issues/108))

- Calculate a folder's size from the preview pane, and analyse storage by folder, largest files, file type, build outputs, empty folders and growth since an earlier scan. Scans start only when you ask, can be cancelled and resumed, and label incomplete totals and skipped items. ([#113](https://github.com/bolorundurowb/helix-file-explorer/issues/113))

- Find files with identical contents across chosen folders, review every location and the space you could reclaim, then move extra copies to the Recycle Bin. ([#114](https://github.com/bolorundurowb/helix-file-explorer/issues/114))

- Browse bounded nested archives, search archive member names and text contents, extract selected safe entries to a chosen folder or drag them out, and prompt for archive passwords without retaining secrets. ([#116](https://github.com/bolorundurowb/helix-file-explorer/issues/116))

- Browse cached network locations during outages with an offline banner, last-updated timestamp, Retry button and disabled unsafe actions until reconnection succeeds.

- Create ZIP, TAR and TAR.GZ archives with a choice of compression level and an integrity check before the archive is saved. An existing archive stays in place if creation fails. ([#117](https://github.com/bolorundurowb/helix-file-explorer/issues/117))

- Test an archive for damage, with files that could not be verified reported separately from a pass. ([#117](https://github.com/bolorundurowb/helix-file-explorer/issues/117))

- Compare the paths and sizes of files in an archive with a folder before extracting anything. ([#117](https://github.com/bolorundurowb/helix-file-explorer/issues/117))

- Browse and extract TAR.GZ archives, including their empty folders. ([#117](https://github.com/bolorundurowb/helix-file-explorer/issues/117))

- Download installer or portable updates directly in Helix Explorer with progress and cancellation. ([#179](https://github.com/bolorundurowb/helix-file-explorer/issues/179))

- Search commands, customise keyboard shortcuts, resolve conflicting assignments and restore defaults.

- Inspect PDF pages with navigation and zoom, read bounded Office document text, and view EPUB covers and document thumbnails from Quick Look and the preview pane.

- Inspect audio and video duration, play or seek recordings on demand, view supported camera RAW previews and see representative folder thumbnails without opening another app.

- Inspect archive contents and preview supported members in Quick Look and the preview pane without extracting files.

### Changed

- Browse with clearer section hierarchy, aligned file sizes, responsive search and workspace dialogs, and more consistent preview typography.

- Use consistent input alignment, clearer placeholders and accessible action buttons across search, rename, dialogs and previews.

- Download a smaller Windows installer built with the updated PolyInstall runtime.

## [3.0.0-preview.2](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.0.0-preview.2) (2026-12-20)

### Added

- Install Helix Explorer on macOS from a disk image, or run the self-contained portable ZIP on Windows and macOS without installing it.

## [3.0.0-preview.1](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.0.0-preview.1) (2026-12-20)

### Added

- Browse and manage files on Apple Silicon macOS with a self-contained Helix Explorer application bundle.
- Use macOS Command shortcuts, native window decorations, Trash labels and file URL drag and clipboard integration.
- Keep folder preferences and file identity consistent across case-sensitive and case-insensitive mounted filesystems.

## [3.0.0-preview.0](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v3.0.0-preview.0) (2026-12-18)

### Added

- Hover over folders, breadcrumbs, favourites or tabs while dragging files to open nested destinations after a short delay, with Escape or cancel restoring your prior folder and selection.
- View lightweight tab preview summaries on hover, keyboard focus or `Alt+Shift+P`, and automatically reclaim thumbnails, listings and watchers for idle background tabs while restoring fresh entries, selection and scroll position on reactivation.
- Compare open folder trees recursively with optional glob filtering and SHA-256 content verification, preview proposed copy directions, conflicts and skipped paths, revalidate sources before writing and record approved syncs in Undo history without deleting implicitly.
- Inspect active, queued and recent transfers in Status Centre with source, destination, transferred bytes, remaining items, speed and time estimates when known, plus expandable error details, Open destination, safe Undo and Clear history.
- Automatically queue competing heavy transfers by storage volume while allowing unrelated volumes and small jobs to proceed, with reorder, Pause all, Resume all and cancel controls in Status Centre.
- Retry only failed items from Status Centre with separate succeeded, failed, skipped and cancelled counts, source and destination revalidation, normal conflict prompting and Undo history recording.
- Show determinate, indeterminate, paused, error and pending-decision progress states on the Windows taskbar for the owning window only, clearing indicators automatically on completion, cancellation or window close.
- Filter and search with unified scopes (Current folder, Subfolders and Selected locations, with unavailable Indexed scope clearly disabled), typed query syntax (`type:`, `ext:`, `size:`, `modified:`, `content:`, quoted phrases, globs, `-exclude` and fuzzy name matching), removable filter chips, inline syntax error feedback and a Reset action.
- Stream recursive search results in bounded cancellable batches with live progress, capped-result and unreadable-file notices, highlighted match text in names, bounded content snippets, stale-batch discarding and Open containing folder with matched item selection.
- Name, edit, run and delete saved searches with their scope separately from recent search history, prompt for replacement folders when a saved search root is missing, and clear or pause search history while keeping saved searches intact.

## [2.0.4](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v2.0.4) (2026-12-17)

This stable release includes the 2.0.3 preview features, including saved workspaces, the File Shelf, folder comparison, linked panes, richer previews and vertical tab groups.

### Added

- Choose horizontal or vertical tabs in Settings under Tabs & startup.
- Choose Home, your last session, or a saved workspace as the startup destination.
- See proposed batch rename results and conflicts update as you edit the rule.
- Copy or move staged files directly from the File Shelf and see which transfers are unfinished.
- Open a file from Quick Preview or the preview pane when its preview is unavailable.
- Read linked navigation and folder comparison details in narrow split views.

## [2.0.3-preview.5](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v2.0.3-preview.5) (2026-12-17)

### Added

- Toggle a resizable preview pane (`Alt+P`) docked on the right or bottom to inspect the active pane's selection, metadata and image details while browsing.
- Preview rendered or source Markdown, syntax-highlighted code with line numbers and search, collapsible JSON trees, CSV tables, safe XML and YAML, bounded hex dumps and font specimens.
- Link navigation between split panes so matching child and parent folders open together while keeping independent view modes, pausing with recovery choices when a peer folder is missing.
- Compare two open split-pane folders using metadata to mark left-only, right-only, newer, size-mismatch, unknown and equal-metadata entries, with per-side Select differences actions.
- Switch between horizontal and vertical tabs, organise tabs into collapsible groups persisted with workspaces, and search open tabs by label, group or path (`Ctrl+Shift+O`).

## [2.0.3-preview.4](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v2.0.3-preview.4) (2026-12-17)

### Changed

- Find Workspaces near the top of the sidebar and preview its saved tabs and panes before opening a layout.
- See the active transfer destination in the File Shelf and retry unfinished copies from the shelf.

## [2.0.3-preview.3](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v2.0.3-preview.3) (2026-12-16)

### Added

- Collect selections from different folders on a window's file shelf and remove references without deleting the sources.
- Copy, move or compress files from the shelf into the active folder.
- Save named workspaces and reopen their tabs, split panes and layouts in this window, a new window or at startup.
- Preview and apply batch rename rules with F2, save reusable presets and undo a batch together.
- Press Space to inspect an image or text file and use the arrow keys to browse neighbouring files.

## [2.0.3-preview.2](https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v2.0.3-preview.2) (2026-12-16)

### Added

- Move selected items into a new folder by naming it inline, with partial-failure reporting and undo.
- Duplicate a split tab or reopen closed tabs with both locations, the active pane, view modes and tab presentation restored.
- Show, hide, reorder and reset toolbar actions and sidebar sections in Settings, with toolbar reset also available from the Command Palette.
- Choose compact, default or spacious layouts and adjust interface scaling independently, with live updates and an appearance reset.

### Changed

- Group Settings by task so tab, file view and keyboard options are easier to find.
- Show current keyboard shortcuts on toolbar buttons, in context menus and in the Command Palette.
- Group related sections on Home and simplify sidebar menus by removing folder colour and icon actions.
- Expand Windows environment variables typed into the address bar when navigating and suggesting folders.

### Fixed

- Focus the visible filename editor when renaming in List and Grid views.
