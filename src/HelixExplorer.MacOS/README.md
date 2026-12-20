# Helix Explorer for macOS

The macOS adapter implements Core's platform contracts for the shared Avalonia application. The initial release targets Apple Silicon, with macOS 15 as the declared minimum. Windows continues to use its original platform adapter and installer.

## Build, test and package

With the .NET 11 SDK on macOS, run these commands from the repository root:

```sh
dotnet build src/HelixExplorer/HelixExplorer.csproj -c Release
dotnet test tests/HelixExplorer.Core.Tests -c Release
dotnet test tests/HelixExplorer.MacOS.Tests -c Release
dotnet test tests/HelixExplorer.ViewModels.Tests -c Release
```

Use `HELIX_DEV_PROFILE=1` and `HELIX_DEV_PROFILE_ROOT=/absolute/path/to/temporary/profile` for an isolated smoke test. The override only applies to development profiles and keeps data, logs and scratch in separate subdirectories.

```sh
dotnet publish src/HelixExplorer/HelixExplorer.csproj -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64
bash scripts/package-macos.sh 3.0.0-preview.0 publish/osx-arm64 dist
```

Use the actual publish version for both commands when packaging a release (add `-p:Version=<version>` to `dotnet publish`). The script packages a `.app` bundle, applies an ad-hoc signature, verifies its signature and architecture, and produces a drag-to-Applications DMG and a portable ZIP. Both contain the same signed bundle. Developer ID signing and notarisation require separate release credentials and validation. macOS may require explicit approval to open an ad-hoc-signed download. No production tag is needed to test the package locally.

## Platform coverage

| Area | Implementation |
|---|---|
| Local files and search | Filesystem listings, bounded streaming search, hidden entries, home and mounted volumes. Application bundles open as apps by default; users can browse package contents in a new tab. Recursive search skips package contents unless the search is rooted inside the package. |
| File operations | Native exclusive renames, metadata-preserving staged copies, symbolic links, conflict choices, pause/cancel and verified copy-before-delete for cross-volume moves. Special files, nested mounts and dataless placeholders are rejected where unsafe. Copy progress reports transferred bytes and totals when known; atomic renames remain item-based. |
| Trash and undo | Native Trash operation with durable original-path mapping, per-volume listings, verified restore, an explicit folder picker for unknown origins and safe cross-volume restore. Permissions and disconnected volumes may limit accessible items; incomplete listings display a status notice. |
| Volume identity | Darwin mount and device information, per-volume case policies and cached path identity. A different filesystem mounted at the same path can change its identity policy. |
| Finder integration | Reveal, Get Info, Open With and Quick Look via the macOS adapter; Avalonia file URL clipboard and external drag paths. A native association-change watcher is currently unavailable. |
| Network | Mounted share listing and bounded Bonjour SMB discovery. Finder handles share selection and authentication; Helix resolves the result to a physical mount path. |
| Theme and window attention | System theme/accent/contrast preferences, native window decorations and Command shortcuts. Aggregated Dock badges show file-operation progress and attention states. |
| Icons and previews | Native workspace icons and bounded Quick Look thumbnail jobs. Large, unavailable or dataless items fall back safely. |

## Validation boundaries

The Core, macOS adapter and portable Avalonia tests exercise local file operations, provider behaviour, path identity, dependency lifetimes, preferences, gestures and layouts. The signed application has been launched from a clean ZIP extraction on Apple Silicon with an isolated development profile. A case-sensitive APFS disk image exercises a real cross-volume move and distinct case-only paths (set `HELIX_TEST_CASE_SENSITIVE_VOLUME` to the test mount). Native Finder paste/drag, remote SMB shares and authentication, physical device removal, real Trash permissions and restoration, device-specific metadata, Quick Look and the lowest supported OS require further integration validation. A cross-volume move verifies source snapshots and the destination, but simultaneous external writers cannot be made transactional across filesystems. Treat these scenarios as release validation gates. Run the full Windows test suite on Windows and exercise tag-driven publishing on a scratch fork before relying on it for a public release.
