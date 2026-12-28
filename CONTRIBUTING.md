# Contributing to Helix Explorer

Thanks for your interest in contributing. This guide covers how to report issues and submit changes.

For changes to layouts, commands or interactions, follow the [Helix Explorer design guidelines](docs/design-guidelines.md), including the headless verification checklist.

## Reporting issues

- Search [existing issues](https://github.com/bolorundurowb/helix-file-explorer/issues) before opening a new one.
- Use the bug report or feature request template when it fits.
- For bugs, include steps to reproduce, expected vs actual behavior, Helix Explorer version and operating system version.

## Development setup

Requirements:

- Windows 10 or 11, or Apple Silicon macOS 15 or later
- [.NET 11 SDK](https://dot.net)

Clone the repository, then from the repository root on Windows:

```powershell
dotnet restore HelixExplorer.slnx
dotnet build HelixExplorer.slnx
dotnet run --project src/HelixExplorer
```

Open a folder in a new window:

```powershell
dotnet run --project src/HelixExplorer -- --path "C:\Users"
```

Run tests:

```powershell
dotnet test HelixExplorer.slnx
```

On macOS, build and test the compatible projects individually:

```sh
dotnet build src/HelixExplorer/HelixExplorer.csproj -c Release
dotnet run --project src/HelixExplorer -- --path /Users
dotnet test tests/HelixExplorer.Core.Tests -c Release
dotnet test tests/HelixExplorer.MacOS.Tests -c Release
dotnet test tests/HelixExplorer.ViewModels.Tests -c Release
```

The full solution includes Windows-native projects. For macOS packaging and additional native integration checks, see the [macOS platform notes](src/HelixExplorer.MacOS/README.md).

## Localising Helix Explorer

All UI text must be localisable. Do not hard-code labels, menus, tooltips, automation names, dialogs, status text, errors, empty states, or command names in AXAML, code-behind, ViewModels, Core, or platform adapters. Keep Nigerian English in the base catalogues. Use `src/HelixExplorer/Localization/Messages.resx` for Avalonia and ViewModel text, and `src/HelixExplorer.Core/Localization/Messages.resx` for messages shared by Core and the platform adapters. Use `UiStrings` or `DomainStrings` to resolve text. For Avalonia markup, expose a property on `UiStrings` and reference it with `{x:Static loc:UiStrings.MainSettings}`. When you add a string, add the same key to every `Messages.<culture>.resx` catalogue. Product names, file extensions, keyboard gestures, command identifiers, and settings values stay untranslated.

Keep command identifiers, keyboard gestures, file extensions and settings values stable. Translate complete messages, preserving the numbered placeholders and their format specifiers. Placeholders can move within a sentence. The current count helpers distinguish one from other counts. Extend those rules for languages with additional plural forms.

To add an approved language, place a `Messages.<culture>.resx` file beside each base catalogue and register its culture name in `UiLanguage.Choices`. The SDK builds the satellite assemblies. Missing messages use the parent culture and then Nigerian English. Verify both the explicit language and System default in Settings under Appearance. Restart the app between choices because some labels are initialised when views and command lists are created.

## Capture headless screenshots

On Windows, run this command from the repository root to capture Home at 800 × 650 and split panes at 1360 × 640 in light and dark themes.

```powershell
dotnet test tests/HelixExplorer.ViewModels.Tests -c Release --filter FullyQualifiedName~HeadlessScreenshotTests --logger "console;verbosity=detailed"
```

On macOS, run `dotnet test tests/HelixExplorer.ViewModels.Tests -c Release --filter FullyQualifiedName~MacWindowChromeTests --logger "console;verbosity=detailed"` to capture horizontal and vertical tab layouts. The test log prints each PNG path under the platform temporary directory in `HelixScreenshots`. Each run uses unique filenames. Inspect the frames and embed the relevant images in the pull request.

For another scenario, call `HeadlessScreenshot.Capture` from a test with a filename stem, pixel size, theme, service overrides and an asynchronous interaction callback. Use synthetic locations, await the expected state and assert the effect of the input in the callback. The helper already runs the callback on the shared headless UI thread, closes the window and restores the theme. See `HeadlessScreenshotTests.cs` for examples.

## Pull requests

1. Open an issue first for larger changes so the approach can be discussed.
2. Keep PRs focused on one change.
3. Match the style of nearby code.
4. Add or update tests when you change behavior.
5. Ensure `dotnet build` and `dotnet test` succeed before you open the PR.
6. Include one bullet per feature under `Unreleased` in [CHANGELOG.md](CHANGELOG.md) in the same PR. Describe what changes for users.

## License

By contributing, you agree that your contributions are licensed under the project's [GPL-3.0](LICENSE) license.
