# Headless screenshots

Store Avalonia Headless captures for pull requests in this directory.

Each user-interface change needs before-and-after PNGs captured with the real view and app styles. Run the scenario on the headless UI thread, render through Skia with `UseHeadlessDrawing = false`, and save the frames with `CaptureRenderedFrame()`.

Save new captures under `docs/screenshots/pr-<number>/`, named `<Scenario>-<width>-<before|after>.png`. Commit the files with the change and embed them in the pull request description with raw GitHub URLs pinned to the commit SHA.

Earlier captures remain under `assets/screenshots/`. Use `docs/screenshots/` for new pull requests.

See [CONTRIBUTING.md](../../CONTRIBUTING.md) for the capture commands.
