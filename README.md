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
    <strong><a href="https://github.com/bolorundurowb/helix-file-explorer/releases/latest">Download Helix Explorer</a></strong>
    · <a href="https://github.com/bolorundurowb/helix-file-explorer/releases">Browse all releases</a>
  </p>
</div>

Keep two folders open side by side, preview a file before opening it, and save the tabs you use for a project as a workspace. Helix brings these everyday tasks into one window, alongside familiar desktop features like the Recycle Bin or Trash, network locations and file context menus.

![Helix Explorer in dark mode with project and archive folders side by side and an image preview on the right](assets/screenshots/pr-155/PreviewPane-Dark-1200-after.png)

## What you can do

### Move, organise and compare files

Open two folders side by side or stacked, then drag files between them. Link the panes to browse matching subfolders together, or compare folders by name, size and modification time to spot missing and changed files. The **File Shelf** lets you collect items from several folders and copy or move them together. Select several files and press **F2** to check proposed names before applying a batch rename.

### Find and preview what you need

Filter the open folder or search through subfolders by file name or content. Press **Space** for a quick look, or dock the preview pane beside or below the file list. Preview images, text, Markdown and common code and data formats. You can also browse ZIP, 7z and RAR archives from the file manager.

![Helix Explorer in light mode rendering a Markdown file beside the file list](assets/screenshots/pr-156/RichPreview-Markdown-Light-1200-after.png)

### Pick up where you left off

Keep tabs across the top or down the side. Group related tabs, pin frequently used folders, and search open tabs by name or path. Save a **workspace** to bring back a project's folders, tabs and split layout together.

### Set up the window your way

Switch between Details, List, Grid and Miller columns. Choose a light, dark or system theme, adjust the interface size and density, and put the toolbar and sidebar actions you use most within reach.

## Get started

### Windows

1. Open the [latest stable release](https://github.com/bolorundurowb/helix-file-explorer/releases/latest) and download the Windows x64 installer under **Assets**.
2. Run the installer, then open **Helix Explorer** from the Start menu.
3. Alternatively, download the `windows-x64-portable.zip`, extract the entire archive and run `HelixExplorer.exe` directly.
4. Try **Ctrl+T** for a new tab, **Ctrl+D** for split view, or **Space** to preview a selected file.

### macOS (Apple Silicon)

The initial distribution targets macOS 15 or later.

Download the `osx-arm64.dmg` release asset, open it and drag **Helix Explorer.app** into Applications. Alternatively, extract the `osx-arm64-portable.zip` and run the app from the extracted folder. The initial macOS build is ad-hoc signed and has not been notarised by Apple, so Gatekeeper may require approval for this application before first launch. The app uses Cmd for common shortcuts, such as **Cmd+T** and **Cmd+D**. Use **Ctrl+Tab** to switch tabs.

For development on an Apple Silicon Mac with the .NET 11 SDK, run:

```sh
dotnet run --project src/HelixExplorer
dotnet test tests/HelixExplorer.Core.Tests -c Release
dotnet test tests/HelixExplorer.MacOS.Tests -c Release
dotnet test tests/HelixExplorer.ViewModels.Tests -c Release
```

Both portable downloads are self-contained and can run without installation. Settings, sessions and application data continue to use the normal per-user profile on each platform.

macOS settings and sessions use `~/Library/Application Support/HelixExplorer`, with a separate `HelixExplorer.Dev` development profile. Grant individual folder permissions through the normal macOS prompts if access is restricted. Trash restoration requires a known original path or an explicit destination. Native integration and distribution limitations are recorded in the [macOS platform notes](src/HelixExplorer.MacOS/README.md).

## Project links

- [What's new](CHANGELOG.md)
- [Report a bug or suggest a feature](https://github.com/bolorundurowb/helix-file-explorer/issues)
- [Contribute to Helix Explorer](CONTRIBUTING.md)

**Provenance.** This project was built with extensive assistance from AI agents. Every feature and capability has been thoroughly tested to ensure a high-quality, reliable experience.

## Licence

[GPL-3.0](LICENSE)
