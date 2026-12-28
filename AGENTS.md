# AGENTS.md

Instructions for coding agents working in **Helix Explorer** — a fast, modern file manager built with Avalonia + .NET 11 (Windows and Apple Silicon macOS, designed to be portable across desktop OSes). Prefer this file over inventing project conventions. Humans should still use `README.md` and `CONTRIBUTING.md`.

**Speed and performance are the priority.** Prefer efficient enumeration, allocation-conscious code, and UI that stays responsive under large folders and heavy file ops. Do not trade away responsiveness for convenience abstractions.

**Portability is a design goal.** Helix Explorer targets all major desktop OSes (Windows, macOS, Linux); Windows and Apple Silicon macOS have platform adapters; write every change as if another platform adapter is coming. Keep OS-specific behavior behind Core `I*` contracts and platform adapters (`Win*`, `Mac*`, `Avalonia*`), and do not let Windows assumptions (paths, separators, drive letters, shell semantics, P/Invoke, `System.Windows.Forms`) leak outside `HelixExplorer.Windows`. New Core/ViewModel code should be reusable unchanged by a future platform project.

## Setup and commands

Requires Windows 10/11 or Apple Silicon macOS 15 or later and the .NET 11 SDK. The solution is `HelixExplorer.slnx` (the XML solution format — there is no `.sln`).

```powershell
dotnet restore HelixExplorer.slnx
dotnet build HelixExplorer.slnx -c Release
dotnet test HelixExplorer.slnx -c Release
dotnet run --project src/HelixExplorer
dotnet run --project src/HelixExplorer -- --path "C:\Users"
```

Release installer publish (matches CI):

```powershell
dotnet publish src/HelixExplorer/HelixExplorer.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o publish/win-x64
```

Bump the product version only in `Directory.Build.props`. A push to `master` does not publish. Push a `v*` tag to release that version; if `Directory.Build.props` on `master` is strictly behind the tag, the tag workflow commits the tag version into it. See "Releases".

On macOS, build `src/HelixExplorer/HelixExplorer.csproj` and run the Core, MacOS and ViewModels test projects individually. The full solution includes Windows-only projects.

## Architecture (keep boundaries)

| Project | Role |
|---------|------|
| `src/HelixExplorer.Core` | Domain, models, interfaces, and **cross-platform** concrete implementations (settings/session JSON, SQLite app DB, SharpCompress archives, `git` CLI, rolling file logging, undo history, formatting/sorting/filtering/search). **No** Avalonia/WinForms/COM. |
| `src/HelixExplorer.Windows` | `Win*` implementations of Core contracts; shell, filesystem, COM, P/Invoke, STA threading. `net11.0-windows`, `UseWindowsForms=true`. |
| `src/HelixExplorer.MacOS` | `Mac*` implementations of Core contracts; filesystem, native shell and AppKit interop. `net11.0`. |
| `src/HelixExplorer` | Avalonia UI, ViewModels, UI adapters (`Avalonia*`), DI composition root. |
| `tests/HelixExplorer.Core.Tests` | Core logic tests (`net11.0`). |
| `tests/HelixExplorer.ViewModels.Tests` | DI/ViewModel/UI regression tests (platform-conditional TFM, Avalonia.Headless); Windows target also exercises Windows internals via `InternalsVisibleTo`. |
| `tests/HelixExplorer.MacOS.Tests` | macOS provider and native-platform regression tests (`net11.0`). |

- **Composition root:** `AddHelixApplicationServices()` (`Services/HelixServiceRegistration.cs`) wires *everything*, including the compile-time-selected `AddHelixWindowsServices()` or `AddHelixMacServices()` at the top. Call only `AddHelixApplicationServices()`; do not register platform services separately. Tests share this exact method.
- **Lifetimes matter.** Singletons for process-wide services (`ISettingsStore`, `IAppDatabase`, `CliGitProvider`, `IArchiveProvider`, `FileVisualService`, `IFileOperationHistory`, `IWindowHostService`). Scoped per window for the window graph (`MainWindowViewModel`, `HomePageViewModel`, `IMessenger`, `IWindowOwnerContext`, `IUiHost`, `IUserDialogService`, `FileOperationReporter`, window/app coordinators). Transient for per-pane coordinators. Pass a scoped dependency into a factory record rather than resolving it from the root.
- **Per-window scopes:** `WindowHostService` creates one `IServiceScope` per window. On window close, use the **captured** VM instance; never re-resolve `MainWindowViewModel` from the scope. Only the last closing window saves the session.
- **Pane VMs are not DI-registered.** Build them with `IPaneViewModelFactory`; build their coordinators with `IPaneCoordinatorFactory`. Each pane gets its own watcher via the scoped `Func<IFileChangeWatcher>` factory — do not inject `IFileChangeWatcher` directly into a pane.
- Prefer Core `I*` interfaces from UI/ViewModels. The only platform type allowed to surface in a Core contract is an opaque `nint` window handle (`IShellContextMenuService`, `IUiHost`); never reference Avalonia, WinForms, or COM types from Core.
- **Platform services should implement a Core `I*` contract.** Theme watchers and pointer-screen position sources are platform services exposed through Core contracts.
- **Keep it portable.** OS-specific behavior belongs behind a Core `I*` contract with a `Win*` or `Mac*` adapter (a future platform gets its own adapter). Do not encode Windows-only assumptions (path separators, drive letters, reserved names, registry, shell) in Core or the ViewModels — they must compile and run unchanged on another platform once that project exists.

## Threading and platform boundaries

- **Shell/COM work runs on one process-wide STA thread** via `IStaTaskScheduler` (`Win*` implementations call `Shell/StaTaskScheduler.cs` / `STATask.cs`). Shell COM objects are apartment-bound; hop onto the STA scheduler instead of spawning threads.
- **UI work goes through `IUiThreadDispatcher`** (Core abstraction). In the UI project, inject `IUiThreadDispatcher` rather than touching `Dispatcher.UIThread` directly — `NetworkLocationCoordinator` is the reference pattern. Direct `Dispatcher.UIThread` use in `PaneRefreshCoordinator`, `PaneViewModel` (archive-overlay ordering), and `FileVisualService` is a legacy deviation: do not add new call sites, and migrate to the abstraction when you touch those files. Never block the UI thread on I/O or shell work; offload long walks (`Task.Run`) and marshal results back.
- **Never block on async** (`.Result` / `.GetAwaiter().GetResult()`) in UI code or anything that captured a `SynchronizationContext`. The legacy exceptions — `IFileConflictResolver.ResolveSync`, `App.axaml.cs` startup window open, and `WinFileVisualProvider`'s icon fallback — are only defensible because they run off the UI thread; do not add new ones, and prefer a genuinely synchronous path or an await.
- **No `async void` except required Avalonia event-handler signatures.** Any `async void` handler must catch and report through an injected `ILogger` — never `Debug.WriteLine`. The legacy `Debug.WriteLine` handlers in `TabViewModel`, `PaneViewModel`, and the `PaneView` / `MainWindow` / `Omnibar` code-behind are what not to copy.
- **ViewModels must not spawn processes directly.** Launch terminals/editors through Core abstractions (`ITerminalLauncher`, shell services); do not `Process.Start` from a VM (`TabViewModel` does today — route it through a launcher instead).
- **Watchers** raise events on background threads — subscribers must marshal to the UI thread. Debounce with a gate + `CancellationTokenSource` swap, and re-check a disposed flag after awaiting (see `WinVolumeChangeWatcher`, `FileChangeWatcherService`).
- **`CancellationTokenScope`** (Core) is the pattern for debounced/superseding work (browse, filter, search, settings persist). Use it rather than ad-hoc CTS churn.
- Fire-and-forget must go through `FireAndForgetSafe.Run` (logs and swallows cancellation) — not `async void`.

## Coding conventions

- **Performance first:** optimize hot paths (directory listing, filtering, sorting, thumbnails, watchers, file ops). Reuse the existing allocation-conscious primitives — `ArrayPoolList<T>` for pooled enumeration, `SearchValues<char>` for first-char probes, precomputed comparer permutations in `FileSystemEntryComparer`, cached grouping buckets in `FileGrouping`. Avoid unnecessary allocations, sync-over-async on the UI thread, and work that blocks browsing. Measure before micro-optimizing cold paths.
- **Comments explain why, not what or how.** Comment non-obvious intent, trade-offs, invariants, and constraints (e.g. why WinForms is required for drag-out). Do not narrate the code (`// increment i`, `// call Save`). If the “why” is already clear from naming and structure, skip the comment.
- **Language: English (Nigeria), `en-NG`.** All human-readable text — code comments, XML docs, markdown (including this file), user-facing strings, commit messages, and issue/PR text — is written in Nigerian English. Keep code identifiers (type, member, and parameter names) in standard English.
- **Localisable UI text.** Every user-facing string must be localisable. That includes labels, menus, tooltips, automation names, dialogs, status text, errors, empty states, and command names. Do not hard-code UI text in AXAML, code-behind, ViewModels, Core, or platform adapters. Put Avalonia and ViewModel text in `src/HelixExplorer/Localization/Messages.resx` and resolve it through `UiStrings`. Put Core and platform-adapter messages in `src/HelixExplorer.Core/Localization/Messages.resx` and resolve them through `DomainStrings`. Add the same key to every `Messages.<culture>.resx` catalogue, preserving numbered placeholders. Product names, file extensions, keyboard gestures, command identifiers, and settings values stay untranslated. See CONTRIBUTING.md for how to localise Helix Explorer.
- `TreatWarningsAsErrors` is on in `Directory.Build.props` — fix warnings; do not disable it.
- Nullable + `ImplicitUsings` enabled; `LangVersion latest`. Prefer current C# features — file-scoped namespaces, primary constructors for services/stores, collection expressions `[]`, immutable `readonly record struct`/`sealed` models, and the like — except where the newer form is harder to read than the code around it. Prefer `var` when the type is apparent from the right-hand side.
- **ViewModels:** CommunityToolkit.Mvvm (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]`, `partial`). Split cross-cutting pane behavior into coordinators under `ViewModels/Pane/` (`.cs`), not into the large VMs. Keep new pane behavior out of `PaneViewModel`/`MainWindowViewModel` where a coordinator fits; coordinators read/mutate VM state through a host interface (see `IPaneRefreshHost`). Extract pure decision logic into testable helper classes (`PaneNavigationController`, `PaneSelectionModel`, `ListingPipeline`, `Input/RenameKeyGesture`).
- **Messaging:** `IMessenger` is scoped per window and is a `WeakReferenceMessenger`. Define messages as `record` types in `ViewModels/Messages.cs`.
- **Settings persistence:** `AppSettingsCoordinator.ScheduleSave` is debounced and applies only mutated fields through `ISettingsStore.Update` (field-level last-write-wins across windows). Do not overwrite the whole settings document from a window.
- **Avalonia:** compiled bindings by default (`AvaloniaUseCompiledBindingsByDefault`). Every view/control root declares `x:DataType`. `x:CompileBindings="False"` is only for `ComboBox` `SelectedValueBinding` over untyped `Tag`; reflection `Binding` is reserved for programmatically built Miller-column visuals.
- **Converters** live in `Converters/`, are `sealed`, expose a static `Instance` when used from code-behind, and throw `NotSupportedException` from `ConvertBack`. Theme-sensitive converters bind the `HelixThemeRevision` resource so they re-run on System theme flips. The two converters in `Views/SettingsPageChoices.cs` (`AccentSwatchSelectedConverter`, `TerminalGestureConflictConverter`) are misplaced — move them here when touched.
- **UI styling:** Before using the framework’s default style for any component, check that its appearance and interaction states fit the established Helix design ethos. Prefer shared Helix styles and theme resources. Use default styling only when it fits the overall design, including both light and dark themes and compact layouts.
- **Custom controls** are `sealed`, register styled properties with `AvaloniaProperty.Register`, set `StyleKeyOverride` when deriving, and unsubscribe in `OnDetachedFromVisualTree`. Styles live in `Styles/FilesTheme.axaml`, icon geometries in `Styles/IconResources.axaml`, theme brushes/layout constants in `App.axaml` (`Helix*` resource keys).
- **User-facing strings** are resolved through `UiStrings` in the UI project or `DomainStrings` in Core. Do not add a second string table, and do not leave English literals in views or ViewModels.
- **Settings/session files:** `System.Text.Json` with atomic save — write a unique `*.tmp` then `File.Move(tmp, path, overwrite: true)` — under an in-process lock plus a cross-process named mutex, and expose read-modify-write `Update` rather than blind overwrite. Preserve that pattern.
- **SQLite (`IAppDatabase`):** one shared connection, a single `ConnectionGate` lock for all store commands, WAL mode, and schema versioning via `PRAGMA user_version` (no silent schema drift). Stores own their SQL under that gate.
- Keep fonts embedded (`Assets/Fonts/**`, `Avalonia.Fonts.Inter`, and the bundled Figtree, IBM Plex Sans, and Geist Sans TTFs in Regular, Medium, and SemiBold only) unless explicitly asked to change packaging.
- **WinForms exists only for native file drag-out** (`WinFormsExternalFileDragService` / `CF_HDROP`). Because the Windows project sets `UseWindowsForms=true`, `System.Windows.Forms` is a project-wide implicit using — do not let WinForms types leak anywhere else.
- **Shell file ops:** delete-to-recycle, elevated permanent delete, and Recycle Bin restore go through Vanara `IFileOperation` (`ShellFileOperationsHelper`); copy, move, rename, and create-folder use `System.IO`. Surface failures as HRESULTs (`FileSystemErrorMessages`), not raw exception text. Archives use SharpCompress; Git uses the `git` CLI (`CliGitProvider`).
- Keep custom-control/view code-behind to interaction only; put behavior in ViewModels/coordinators.

## Runtime paths

On macOS, application data lives in `~/Library/Application Support/HelixExplorer`, logs in `~/Library/Logs/HelixExplorer`, and scratch in the system temp directory. Debug/development profiles use `HelixExplorer.Dev`. To isolate a development smoke test, set `HELIX_DEV_PROFILE=1` and `HELIX_DEV_PROFILE_ROOT` to a temporary directory; settings, logs and scratch then use its separate `data`, `logs` and `scratch` children. The following table describes Windows locations.

| Data | Location |
|------|----------|
| Settings / session | `%AppData%\HelixExplorer\` (`settings.json`, `session.json`) |
| App database | `%AppData%\HelixExplorer\` (`helix.db` — per-folder view preferences and colors via `IAppDatabase`) |
| Logs | `%TEMP%\HelixExplorer\logs\{version}\` (rolling, versioned) |
| Archive/scratch temp | `%TEMP%\HelixExplorer\scratch\` (`AppPaths.TempRoot`; cleaned on shutdown) |

Debug builds (F5 / `dotnet run`) and any process with `HELIX_DEV_PROFILE=1` use the sibling `HelixExplorer.Dev` folder for AppData, logs, and archive temp so they cannot overwrite an installed Release profile. Installed Release builds keep `%AppData%\HelixExplorer\`. A Windows portable extract is marked by `helix-distribution.txt` containing `portable` beside `HelixExplorer.exe`; that Release run keeps settings, session, database and logs in `data` and `logs` next to the executable, with scratch in `scratch`. Development profile detection wins over the portable marker.

Use `AppPaths` / `AppVersion` instead of hard-coding paths. Do not write anything durable under `AppPaths.TempRoot` — it is wiped on shutdown.

## Releases

The tag publisher builds both Windows installers and the Apple Silicon macOS `.app` ZIP before publishing a shared release. Build the macOS artefact with `dotnet publish src/HelixExplorer/HelixExplorer.csproj -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64`, then run `bash scripts/package-macos.sh <version> publish/osx-arm64 dist`. Validate the bundle and signatures before release.

- Every feature must add one user-facing bullet to the `Unreleased` section of [CHANGELOG.md](CHANGELOG.md) in the same pull request. Use a separate bullet for each feature and describe what users can do or see. When preparing a release, move the entries it includes under a heading with the version and release date, and keep `Unreleased` at the top for future changes.
- A push to `master` does not publish. `release-on-tag.yml` runs on a `v*` tag push and decides *what* to publish (`prerelease`, `make_latest`); `release-installers.yml` is a `workflow_call`-only publisher that *builds and ships* the version it is told. The tag caller uses `scripts/Resolve-ReleaseVersion.ps1` for parsing, `make_latest`, and the props-sync decision — do not duplicate that logic inline in the workflow. The props commit/push/retry loop lives in `release-on-tag.yml`.
- A tag that is already a non-draft release is a no-op, so re-running the same tag does not publish twice. `make_latest` is false for a preview and for a stable tag that is not newer than the highest published stable release, so a hotfix does not become the in-app updater's latest.
- After a successful publish, the tag workflow commits the tag version into `Directory.Build.props` on `master` only when that file is strictly behind the tag. Preview tags sync the same way. If the file is already at that version or ahead of it, nothing is committed.
- `build-and-test.yml` runs on **every** push/PR to `master`; it is not path-filtered. Tag releases are not exercised by a push to `master` — test the tag workflow on a scratch fork.
- To force a republish: delete the GitHub release for that tag, then re-run the tag workflow (or delete the tag and push it again). The workflow no-ops while that tag is still a non-draft release.
- Releases are **not** gated on `build-and-test.yml`; a published release does not imply tests passed. `build-and-test.yml` triggers only on `master` pushes/PRs, so a tag release never runs it.
- Release packaging runs only in the tag-triggered publish workflow, including PolyInstall manifest validation and installer generation, Windows portable ZIP packaging and macOS release packaging. Validate release-script and manifest changes manually or on a scratch fork. `Resolve-ReleaseVersion.ps1` has no Pester tests.

## Installer

- Manifest: `installer/helix-explorer.install.yaml` (PolyInstall). Validate changes with `polyinstall validate installer/helix-explorer.install.yaml --base .` before release (CI validates the manifest only during release publishing).
- Install scope is **user** (`install_scope: user`) under `{LocalAppData}/Helix Explorer`. Changing scope/path is an intentional manifest update.
- Payload comes from `publish/win-x64`; `version` defaults to `0.1.0` unless `HELIX_VERSION` is set (CI always sets it). Do not commit `publish/`, `dist/`, `bin/`, or `obj/`.

## Testing

- Core logic: `tests/HelixExplorer.Core.Tests` (`net11.0`). DI/ViewModel/UI regressions: `tests/HelixExplorer.ViewModels.Tests` (`net11.0-windows`, Avalonia.Headless). CI runs Windows and macOS; macOS selects the platform-compatible application and test projects explicitly.
- Stack is xUnit + **OmniAssert** (both projects have `global using OmniAssert;`). Prefer `.Must()…` assertions; use `Ensure.ThrowsAsync<T>` for async throws. Avoid introducing other assertion libraries, and never write a no-op assertion (`true.Must().BeTrue()` — see `SqliteAppDatabaseTests`).
- Structure a test the way idiomatic C# and xUnit expect:
  - One `public sealed` class per production type, named `{Type}Tests`, in a file of the same name. Mirror a production subfolder when the type already has one (`Persistence/SqliteAppDatabaseTests`).
  - One method per behaviour. It is `public`, returns `void` or `Task`, and does not branch or loop to decide the result. Tests stay independent of each other.
  - Body is Arrange, Act, Assert, with a blank line between the three. Assert the observable result of the production method. Several assertions are fine when they describe that one result.
  - Name it `<Method>_should<ExpectedOutcome>_when<Condition>`, for example `Classify_shouldReturnPhysical_whenThePathIsADrivePath`. `Method` is the production member under test. Omit `_when<Condition>` when the case is the ordinary path and needs no qualifier. Use `[Theory]`/`[InlineData]` when one rule is checked across inputs; the name states the rule and the data carries the cases. Model shared provider behaviour as an abstract contract class (`IFileSystemProviderContractTests`).
  - Apply this name to new tests and to any test you are already changing. Leave the rest of the suite on its current names.
- **Exercise the real composition root** via `AddHelixApplicationServices()`; build providers with `validateScopes: true`. Do not fork registration. For graph tests, override *boundary* services with last-registration-wins — and always override **both** `IAppDatabase` **and** `ISettingsStore` (plus network discovery) so tests never read/write the developer's real `%AppData%\HelixExplorer`. Tests that override only `IAppDatabase` (`CommandRegistryTests`, `PaneSortPublishTests`, `TabCloseRangeCommandTests`) still leak reads of the real profile — do not copy that. Unit tests may construct VMs/coordinators directly.
- **Exercise the production type/method under test, not BCL mechanics or an unrelated class.** Counter-examples to avoid in `DiAndRefreshRegressionTests.cs`: `PaneRefreshCoordinatorTests` actually drives `PaneListingCoordinator`/`PathUtilities`/`CancellationTokenSource` rather than `PaneRefreshCoordinator`; `PublishGate_*` only calls `PathUtilities.PathsEqual`; `AppSettingsTests` "atomic save" cases never call `JsonSettingsStore`. Assert observable behavior of the real subject.
- **Do not reach into production internals with reflection.** `GetInjectedReporter` reflects over a private field of `PaneFileOperationCoordinator`; use an `InternalsVisibleTo` seam or assert through public behavior instead.
- Anything touching Avalonia objects or `Dispatcher.UIThread` must build/show/measure/arrange/dispose on the headless UI thread (`HeadlessSession.RunOnUiThread`). The real `HelixExplorer.App` is loaded via `HeadlessAppBuilder`.
- For every pull request that changes UI elements, capture screenshots of both the old UI and the updated UI using Avalonia Headless with the real view and app styles, and attach the before-and-after comparison to the pull request description. Run the scenario on the headless UI thread, use Skia with `UseHeadlessDrawing = false`, and save the PNGs with `CaptureRenderedFrame()`. Save the PNGs under `assets/screenshots/pr-<number>/`, named `<Scenario>-<width>-<before|after>.png` (as in `assets/screenshots/pr-139/`), commit them with the change, and embed them in the pull request description with raw GitHub URLs pinned to the commit SHA. Check that the screenshots visibly demonstrate the change, and capture each relevant state when a single comparison cannot show the behaviour.
- Prefer injected clocks (`Func<DateTime>`) and schedulers (`ManualStatusCentreScheduler`) over wall-clock `Task.Delay`. Do not add timing-based performance assertions to the normal suite (`FilterAndSessionTests`' 10k-filter `<500 ms` case is the counter-example to avoid).
- When changing DI lifetimes, pane refresh, or window close behavior, update or add regression tests (`DiAndRefreshRegressionTests.cs`) and run `dotnet test`.

## Branches and commits

Start every new branch name and every commit subject with one of these prefixes:

- `ft/` for features
- `bg/` for bug fixes
- `ch/` for other code changes
- `tst/` for test-only changes
- `doc/` for documentation

Use a short, hyphen-separated branch name after the prefix, such as `bg/HELIX-14-crash-log`. Do not use `codex/` or any other AI tool, model, or agent name as a prefix.

Write a one-line commit subject with the prefix and a short summary. If the branch contains a Jira ID or GitHub issue number, include it after the prefix, as in `bg/HELIX-14 handle crash logging failures` or `bg/#123 handle crash logging failures`.

Name branches as `<prefix>/<issue>-<short-hyphenated-summary>` when they map to a GitHub issue, for example `ft/91-folder-comparison` for issue #91. Keep the issue number in the branch name without `#`.

Title every pull request with the same prefix and issue reference as its commit subject, with no colon, for example `ft/#91 compare two open folders using metadata`. The pull request body must include `Closes #<issue>` so the issue closes on merge.

Make each commit a logical, independently reviewable chunk. Keep code and the tests that verify it together when they form one change. Split unrelated fixes, refactors, tests, or documentation into separate commits so each can be reviewed or reverted on its own.

Leave a blank line after the subject, then list each change in the commit on its own line:

```
doc/describe how commit messages are written

- define the branch and commit prefixes
- retain Jira and GitHub issue references in commit subjects
- require independently reviewable commits
```

## Do not

- Commit secrets (`.env`, `secrets.json`, `*.local.json`) or build artifacts.
- Put Avalonia, WinForms, or COM interop into `HelixExplorer.Core`.
- Use WinForms types outside `WinFormsExternalFileDragService` — `UseWindowsForms=true` makes `System.Windows.Forms` implicitly visible project-wide, so this is easy to do by accident.
- Add new direct `Dispatcher.UIThread`, `Process.Start`, or blocking `.Result`/`.GetAwaiter().GetResult()` call sites; route through `IUiThreadDispatcher`, a Core launcher, or an await instead (see "Threading and platform boundaries").
- Add projects outside `HelixExplorer.slnx` or invent alternate build/solution files.
- Add dependencies with licenses incompatible with **GPL-3.0-or-later** without explicit discussion.
- Drive-by refactors, unrelated formatting, or docs the user did not ask for.
- Invent new versioning schemes outside `Directory.Build.props`.
- Weaken trimming/AOT experiments into mainline without thorough soak testing (reflection/COM/WinForms make this fragile).

## Definition of done

Before finishing a change:

1. `dotnet build HelixExplorer.slnx -c Release` succeeds with zero warnings.
2. `dotnet test HelixExplorer.slnx -c Release` passes for touched areas (full suite when DI/architecture changes).
3. Boundaries above still hold (Core stays UI-free; Windows stays behind interfaces; no new WinForms beyond drag-out).
4. User-facing behavior matches the request; no unrelated files modified.
5. No obvious performance regression on listing, filtering, or UI responsiveness for the touched paths.
6. New comments (if any) document *why*, not *what*/*how*.
