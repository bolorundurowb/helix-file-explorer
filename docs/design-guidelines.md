# Helix Explorer design guidelines

Use this guide when changing a view, command or interaction. The resource table records current defaults. The interaction rules and verification checklist describe design targets, including behaviour that may still need implementation.

## Design for the next file action

Keep the current folder, selection and destination visible. A person copying files between panes should be able to identify the source, destination and outcome without opening another window. Optimise the default layout for frequent keyboard and pointer use. Keep optional tools out of the file area until requested.

## Use shared resources

Start with the existing defaults in `src/HelixExplorer/App.axaml`. Put reusable control styles in `Styles/FilesTheme.axaml` and geometry in `Styles/IconResources.axaml`. Introduce a resource named for its role when a role is missing. Avoid local copies of colours, dimensions and icon paths.

| Role | Resource or baseline | Usage |
| --- | --- | --- |
| Window and navigation | HelixChromeBrush, HelixSidebarBrush | Separate navigation from the working area without a border around every section |
| File surface | HelixFileAreaBrush, HelixContentCardBrush | Keep large listings flat. Reserve cards for independently actionable content such as drives |
| Path and tools | HelixAddressBarBrush, HelixToolbarBrush | Keep the current path readable during search and filtering |
| Selection | HelixSelectionFillBrush, HelixSelectionInactiveFillBrush | Retain selection when focus moves to another pane |
| Keyboard focus | HelixFocusBorderBrush | Draw a visible outline independent of selection and hover |
| Primary text | HelixEntryFontSize and HelixSidebarFontSize, 14 DIP | Filenames, destinations and commands |
| Section labels | HelixSidebarSectionFontSize, 12 DIP | Short grouping labels. Keep secondary text legible |
| Listing rows | HelixRowHeight, 32 DIP | Default listing rhythm |
| Menu rows | HelixContextPrimaryRowHeight, 48 DIP and HelixContextSecondaryRowHeight, 36 DIP | Allow room for labelled primary actions and compact secondary commands |
| Corners | HelixContentCornerRadius and HelixMenuCornerRadius, 8 DIP | Outer surfaces and menus. Avoid nesting decorative rounded containers |

For new layouts start with 4 DIP between an icon and label, 8 between related controls, 12 inside panels and 16 between sections. Adjust for the control template and text scale. Prefer 16 or 20 DIP glyphs within a larger hit area. These are layout defaults, not fixed heights for wrapping text.

## Make state unambiguous

- Reserve the accent for focus, selection and the primary action. Give Git state, transfer failures and comparison results an icon or text equivalent. A tab colour is a personal marker.
- Check light, dark and live System theme changes. Bind theme-sensitive converters to `HelixThemeRevision`, a runtime resource maintained by `AvaloniaThemeService`. Aim for at least 4.5:1 contrast for ordinary text and 3:1 for large text and essential control boundaries.
- Distinguish hover, keyboard focus, selected, inactive selection, disabled and busy. Hover must never change the selection. Keep the focused row visible after sorting or refreshing.
- Honour reduced motion. Avoid continuous decoration or redraws while idle. Provide a static indication of progress when motion is reduced.

## Arrange the window

- Keep horizontal tabs by default. Preserve the active tab and both pane paths when switching layouts. Disambiguate identical folder names with the nearest useful ancestor.
- Group navigation, file operations and view controls separately. Put lower-frequency actions in overflow as width shrinks. Keep the active folder and primary navigation visible. Never silently drop a command.
- Give the active pane a visible boundary and an accessible name. When an operation crosses panes, name its destination. A shared preview follows the active pane.
- On Home, prioritise resuming work. Omit empty optional sections unless they provide a useful first action. Keep section preferences reversible.
- Preserve extensions when shortening filenames. Show the full name and path on demand. Test long names, non-Latin filenames and duplicate names in different locations.

## Keep input predictable

- Route menu, palette, toolbar and shortcut invocations through one command and availability rule. Show the configured shortcut in menus and tooltips. Give icon-only controls an accessible name describing the action.
- Use F6 and Shift+F6 for regions, Tab within a region and arrows within lists. Return focus to the invoking control after cancelling a menu, preview or dialogue. Escape closes the innermost transient surface first.
- Text editing takes precedence over file commands. Space in a rename box inserts a space. Pasting into a search box edits the query. Provide a keyboard route for every drag operation.
- Use sentence case and concise Nigerian English. Name the action and object, such as **Move 12 files**. Use **Cancel** for abandoning a change. Put shared strings in `Localization/UiStrings.cs`.

## Show progress and recovery

| State | Expected response |
| --- | --- |
| Loading | Keep navigation responsive. Show which location is loading. Discard late results from a previous location |
| Empty folder | Explain that the folder is empty and offer a relevant action where permitted |
| No matches | Keep the query visible and offer to clear filters |
| Offline or unavailable | Identify the affected location, label cached results and offer Retry |
| Permission denied | Explain which action failed without exposing raw exception text |
| Conflict | Show source and destination details and make the scope of any bulk decision explicit |
| Partial success | Give counts for completed, failed and skipped items. Retry only eligible failures |
| Completed | Offer the destination and Undo where safe. Never promise an unavailable reversal |

Do not start expensive scans, fetch online-only content or run file content merely because the selection changed. Cancel obsolete work. Keep rendering virtualised and move I/O off the UI thread.

## Verify a change

1. Exercise the production command or coordinator in xUnit with OmniAssert. Include a failure, cancellation or stale-result case appropriate to the change.
2. For UI work, use `HeadlessSession.RunOnUiThread` with the real view and app styles. Create, show, arrange and close the window on that thread. Drive keyboard and pointer input and assert observable focus, selection, command results and accessible names.
3. Render through Skia with `UseHeadlessDrawing = false`. Save `CaptureRenderedFrame()` PNGs for the changed states. Inspect the images for clipping, contrast, alignment and stale content. Embed representative captures in the pull request. Use synthetic names and paths.
4. Check a compact and wide window, light and dark themes, and enlarged text. Include a split view when the feature acts on a pane. Use deterministic fixtures and await state changes instead of sleeping.
5. Verify native behaviour separately on Windows where needed, including shell extensions, external drag, taskbar integration, real screen-reader announcements and display scaling. Record what was exercised and what remains unverified.

Use isolated settings, database and network discovery services in composition tests. Keep performance measurements in a separate benchmark run. A screenshot complements behavioural assertions and cannot establish keyboard access or performance.

## Walk through two common tasks

Use disposable folders named `left` and `right`. Put `sample.txt` containing `hello` in the left folder and leave the right folder empty. Open both folders in a split tab.

| Task | Interaction | Expected result |
| --- | --- | --- |
| Cancel an inline rename | Select `sample.txt`, press F2, type `draft.txt` and press Escape | The editor closes, the original row stays selected and keyboard focus returns to the file list. The original file remains unchanged and no draft appears |
| Copy between panes | With the left pane active, invoke **Copy to other pane** | Both paths remain visible. The right pane shows the copy, both files contain `hello` and the Status Centre reports the outcome |

### Coverage at adoption

A headless command walkthrough with the real filesystem verified that cancellation cleared rename mode, retained the original selection and created no draft. Copying that selection produced identical contents in both folders. The walkthrough used temporary fixtures. The permanent tests in `RenameKeyGestureTests` and `TabViewModelTransferToOtherPaneTests` cover Escape mapping, command availability and transfer requests.

The command walkthrough did not exercise physical key routing through the editor, focus restoration, visible destination refresh or Status Centre presentation. Verify those through the real views and capture the editing, cancelled and completed states. The existing `HeadlessSession` loads the application styles. [Issue #68](https://github.com/bolorundurowb/helix-file-explorer/issues/68) tracks reusable Skia frame capture.
