<div align="center">
  <img src="assets/helix-explorer-icon.png" alt="Helix Explorer icon" width="115" />
  <h1>Helix Explorer</h1>
  <p>A fast, free, open-source file manager for Windows and macOS.</p>
  <p>
    <a href="https://github.com/bolorundurowb/helix-file-explorer/actions/workflows/build-and-test.yml"><img src="https://github.com/bolorundurowb/helix-file-explorer/actions/workflows/build-and-test.yml/badge.svg" alt="Build and Test" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/github/license/bolorundurowb/helix-file-explorer" alt="Licence" /></a>
    <a href="https://github.com/bolorundurowb/helix-file-explorer/releases"><img src="https://img.shields.io/github/v/release/bolorundurowb/helix-file-explorer" alt="Latest stable release" /></a>
  </p>
  <p>
    <strong><a href="https://github.com/bolorundurowb/helix-file-explorer/releases/latest">Download stable (Windows)</a></strong>
    · <a href="https://github.com/bolorundurowb/helix-file-explorer/releases">Download 3.0 previews (Windows and macOS)</a>
  </p>
</div>

Keep two folders open side by side, preview a file before opening it, and save the tabs you use for a project as a workspace. Helix brings these everyday tasks into one window, alongside familiar desktop features like the Recycle Bin or Trash, network locations and file context menus.

![Helix Explorer in dark mode with project and archive folders side by side and an image preview on the right](assets/screenshots/pr-155/PreviewPane-Dark-1200-after.png)

## What you can do

### Move, organise and compare files

Open two folders side by side or stacked, then drag files between them. Link the panes to browse matching subfolders together, or compare folders by name, size and modification time to spot missing and changed files. The **File Shelf** lets you collect items from several folders and copy or move them together. Select several files and press **F2** to check proposed names before applying a batch rename. Open nested destinations by hovering over folders or tabs while dragging files.

Compare entire folder trees recursively, with optional glob filters and SHA-256 content verification. Review proposed copies and conflicts before synchronising folders, with undo history for completed operations. Find files with identical contents, see how much space the extra copies use and move the ones you choose to the Recycle Bin.

### Manage transfers

Track active, queued and recent file operations in the **Status Centre**, including transfer speed, remaining items and estimated time when available. Helix automatically queues competing heavy transfers on the same storage volume. Reorder, pause, resume or cancel queued operations, and retry failed items.

### Find what you need

Filter the current folder or search recursively across subfolders and selected locations. Narrow results by file type, extension, size, modification date or content using typed queries such as `ext:pdf`. Results appear as the search progresses, with highlighted matches and content snippets. Save frequent searches with their locations so you can run them again.

### Preview files without opening another app

Press **Space** for Quick Look, or dock the preview pane beside or below the file list.

- View images, supported camera RAW previews and representative folder thumbnails.
- Read text, rendered Markdown, syntax-highlighted code, JSON trees, CSV tables and other data formats.
- Navigate and zoom PDF pages, read supported Office document text and view EPUB covers.
- Inspect audio and video duration, play recordings and seek through them on demand.
- Browse ZIP, 7z and RAR archives, inspect their contents and preview supported members without extracting them.

![Helix Explorer in light mode with a document preview beside the file list](assets/screenshots/pr-178/DocumentInspector-Light-1200-after.png)

### Pick up where you left off

Keep tabs across the top or down the side. Group related tabs, pin frequently used folders, and search open tabs by name or path. Preview tabs on hover or keyboard focus, and save a **workspace** to bring back a project's folders, tabs and split layout together. Idle background tabs release listing, thumbnail and watcher resources automatically and restore their browsing state when reopened.

### Set up the window your way

Switch between Details, List, Grid and Miller columns. Choose a light, dark or system theme, adjust the interface size and density, and put the toolbar and sidebar actions you use most within reach.

## Get started

### Windows (10 or 11, x64)

1. Open the [latest stable release](https://github.com/bolorundurowb/helix-file-explorer/releases/latest) or choose a 3.0 preview from [all releases](https://github.com/bolorundurowb/helix-file-explorer/releases). Download the Windows x64 installer under **Assets**.
2. Run the installer, then open **Helix Explorer** from the Start menu.
3. With 3.0 previews, you can also download the asset ending in `windows-x64-portable.zip`, extract the entire archive and run `HelixExplorer.exe` directly.
4. Try **Ctrl+T** for a new tab, **Ctrl+D** for split view, or **Space** to preview a selected file.

### macOS (Apple Silicon)

macOS support is available in the 3.0 preview series and requires macOS 15 or later.

Choose a 3.0 preview from [all releases](https://github.com/bolorundurowb/helix-file-explorer/releases). Download the asset ending in `osx-arm64.dmg`, open it and drag **Helix Explorer.app** into Applications. Alternatively, extract the asset ending in `osx-arm64-portable.zip` and run the app from the extracted folder. macOS builds are ad-hoc signed and have not been notarised by Apple, so Gatekeeper may require approval for this application before first launch. The app uses Cmd for common shortcuts, such as **Cmd+T** and **Cmd+D**. Use **Ctrl+Tab** to switch tabs.

Both portable downloads are self-contained and can run without installation. Settings, sessions and application data continue to use the normal per-user profile on each platform.

macOS settings and sessions use `~/Library/Application Support/HelixExplorer`, with a separate `HelixExplorer.Dev` development profile. Grant individual folder permissions through the normal macOS prompts if access is restricted. Trash restoration requires a known original path or an explicit destination. Native integration and distribution limitations are recorded in the [macOS platform notes](src/HelixExplorer.MacOS/README.md).

## Build from source

Install the [.NET 11 SDK](https://dot.net), clone this repository and run the following commands from the repository root.

### Windows

```powershell
dotnet build HelixExplorer.slnx -c Release
dotnet test HelixExplorer.slnx -c Release
dotnet run --project src/HelixExplorer
```

### macOS

```sh
dotnet build src/HelixExplorer/HelixExplorer.csproj -c Release
dotnet test tests/HelixExplorer.Core.Tests -c Release
dotnet test tests/HelixExplorer.MacOS.Tests -c Release
dotnet test tests/HelixExplorer.ViewModels.Tests -c Release
dotnet run --project src/HelixExplorer
```

See the [contribution guide](CONTRIBUTING.md) for more development and testing instructions.

## Screenshots for UI changes

Every pull request that changes the user interface must include screenshots captured through Avalonia Headless. Capture both the previous UI and the updated UI with the real view and app styles, then attach the comparison to the pull request description.

Run the scenario on the headless UI thread, render through Skia with `UseHeadlessDrawing = false`, and save each frame with `CaptureRenderedFrame()`. Store the PNGs under `docs/screenshots/pr-<number>/`, named `<Scenario>-<width>-<before|after>.png`, and commit them with the change. Embed the images with raw GitHub URLs pinned to the commit SHA. Capture each relevant state when one comparison cannot show the change.

The [contribution guide](CONTRIBUTING.md) has the capture commands and the helper used by the tests.

## Project links

- [What's new](CHANGELOG.md)
- [Report a bug or suggest a feature](https://github.com/bolorundurowb/helix-file-explorer/issues)
- [Contribute to Helix Explorer](CONTRIBUTING.md)

**Provenance.** This project was built with extensive assistance from AI agents. The project includes automated tests for core functionality, platform integration and the user interface. Issues and contributions are welcome.

## Licence

[GPL-3.0](LICENSE)
