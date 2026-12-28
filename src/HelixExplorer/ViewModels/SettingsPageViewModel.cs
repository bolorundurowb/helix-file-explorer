using HelixExplorer.Localization;
using System.Collections.ObjectModel;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels;

public sealed partial class SettingsPageViewModel : ObservableObject
{
    private static readonly Assembly AppAssembly = typeof(SettingsPageViewModel).Assembly;
    private static readonly ReleaseMetadataClient DefaultMetadataClient = new(new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders =
        {
            { "User-Agent", "HelixExplorer" },
            { "Accept", "application/vnd.github+json" }
        }
    });
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/bolorundurowb/helix-file-explorer/releases/latest";

    // One page is enough: GitHub returns releases newest-first, and a preview-per-merge
    // cadence would exhaust the unauthenticated 60-requests-per-hour limit if this paginated.
    private const string AllReleasesUrl =
        "https://api.github.com/repos/bolorundurowb/helix-file-explorer/releases?per_page=100";

    private static readonly HttpClient DefaultDownloadClient = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly ReleaseMetadataClient _metadataClient;
    private readonly HttpClient _downloadClient;
    private readonly IMessenger _messenger;
    private readonly IUserDialogService _dialogs;
    private readonly string? _downloadsFolder;
    private int _updateGeneration;

    private static readonly Lazy<Task<DistributionKind>> DefaultDistribution = new(() => Task.Run(
        () => DistributionType.Detect(AppContext.BaseDirectory, AppPaths.IsDevelopmentProfile)));
    private readonly Task<DistributionKind> _distributionTask;
    private DistributionKind _distribution;

    public SettingsPageViewModel(MainWindowViewModel main, IMessenger messenger, IUserDialogService dialogs, string? downloadsFolder)
        : this(main, messenger, dialogs, downloadsFolder, DefaultMetadataClient, DefaultDownloadClient)
    {
    }

    internal SettingsPageViewModel(MainWindowViewModel main, IMessenger messenger, IUserDialogService dialogs,
        string? downloadsFolder, ReleaseMetadataClient metadataClient, HttpClient downloadClient, DistributionKind? distribution = null)
    {
        _distribution = distribution.GetValueOrDefault();
        _distributionTask = distribution is { } kind ? Task.FromResult(kind) : DefaultDistribution.Value;
        _metadataClient = metadataClient;
        _downloadClient = downloadClient;
        Main = main;
        _messenger = messenger;
        _dialogs = dialogs;
        _downloadsFolder = downloadsFolder;
        AppVersion = AppAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                     ?? AppAssembly.GetName().Version?.ToString(3)
                     ?? "0.0.0";
        CopyrightNotice = AppAssembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright
                          ?? UiStrings.Get("Copyright2026");

        // Source Link appends a commit SHA after '+'; HelixVersion.TryParse only
        // understands the MAJOR.MINOR.PATCH[-preview.N] part before it.
        _currentVersion = AppVersion;
        var plusIndex = _currentVersion.IndexOf('+');
        if (plusIndex >= 0)
            _currentVersion = _currentVersion[..plusIndex];

        Sections = new ObservableCollection<SettingsSection>
        {
            new("general", UiStrings.Get("TabsStartup"), "M14.95 5a2.5 2.5 0 0 0-4.9 0H2.5a.5.5 0 0 0 0 1h7.55a2.5 2.5 0 0 0 4.9 0h2.55a.5.5 0 0 0 0-1h-2.55ZM12.5 7a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3Zm-2.55 7a2.5 2.5 0 0 0-4.9 0H2.5a.5.5 0 0 0 0 1h2.55a2.5 2.5 0 0 0 4.9 0h7.55a.5.5 0 0 0 0-1H9.95ZM7.5 16a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3Z"),
            new("appearance", UiStrings.Get("Appearance"), "M9.75 6.5a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5Zm3 1a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5Zm2.5 1.5a.75.75 0 1 1-1.5 0 .75.75 0 0 1 1.5 0Zm-.75 3.75a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5ZM13.25 14a.75.75 0 1 1-1.5 0 .75.75 0 0 1 1.5 0Zm.45-11a7.82 7.82 0 0 0-7.93.17 9.6 9.6 0 0 0-3.25 3.89 5.9 5.9 0 0 0-.62 2.43c0 .8.27 1.57.94 2.12.61.5 1.14.74 1.66.77.51.02.92-.19 1.23-.37l.2-.12c.24-.15.44-.27.69-.35.28-.09.64-.12 1.16.04.19.06.3.14.38.24.09.1.16.26.2.47.06.21.09.46.1.76.02.1.02.24.03.37l.04.58c.05.67.17 1.44.57 2.14.42.7 1.1 1.3 2.2 1.68 1.6.54 3.07.1 4.21-.8a7.46 7.46 0 0 0 2.37-3.6C19.2 9.16 17.68 5.04 13.7 3ZM6.3 4.01a6.82 6.82 0 0 1 6.94-.14c3.5 1.8 4.87 5.4 3.69 9.25a6.46 6.46 0 0 1-2.04 3.1 3.33 3.33 0 0 1-3.26.64c-.9-.3-1.38-.76-1.66-1.24a4 4 0 0 1-.44-1.7l-.04-.54-.02-.41c-.03-.31-.06-.63-.13-.93-.07-.3-.2-.6-.4-.86-.22-.26-.5-.46-.87-.57a2.85 2.85 0 0 0-1.75-.03c-.38.12-.7.32-.95.47l-.14.09c-.29.16-.48.24-.68.23-.22-.01-.55-.12-1.08-.55-.38-.31-.57-.76-.57-1.34 0-.6.19-1.29.52-2.01A8.63 8.63 0 0 1 6.3 4.02Z"),
            new("layout", UiStrings.Get("ToolbarSidebar"), "M7.5 11c.83 0 1.5.67 1.5 1.5v4c0 .83-.67 1.5-1.5 1.5h-4A1.5 1.5 0 0 1 2 16.5v-4c0-.83.67-1.5 1.5-1.5h4Zm9 0c.83 0 1.5.67 1.5 1.5v4c0 .83-.67 1.5-1.5 1.5h-4a1.5 1.5 0 0 1-1.5-1.5v-4c0-.83.67-1.5 1.5-1.5h4Zm-9 1h-4a.5.5 0 0 0-.5.5v4c0 .28.22.5.5.5h4a.5.5 0 0 0 .5-.5v-4a.5.5 0 0 0-.5-.5Zm9 0h-4a.5.5 0 0 0-.5.5v4c0 .28.22.5.5.5h4a.5.5 0 0 0 .5-.5v-4a.5.5 0 0 0-.5-.5Zm-9-10C8.33 2 9 2.67 9 3.5v4C9 8.33 8.33 9 7.5 9h-4A1.5 1.5 0 0 1 2 7.5v-4C2 2.67 2.67 2 3.5 2h4Zm9 0c.83 0 1.5.67 1.5 1.5v4c0 .83-.67 1.5-1.5 1.5h-4A1.5 1.5 0 0 1 11 7.5v-4c0-.83.67-1.5 1.5-1.5h4Zm-9 1h-4a.5.5 0 0 0-.5.5v4c0 .28.22.5.5.5h4a.5.5 0 0 0 .5-.5v-4a.5.5 0 0 0-.5-.5Zm9 0h-4a.5.5 0 0 0-.5.5v4c0 .28.22.5.5.5h4a.5.5 0 0 0 .5-.5v-4a.5.5 0 0 0-.5-.5Z"),
            new("files", UiStrings.Get("FilesFolders"), "M4.5 3A2.5 2.5 0 0 0 2 5.5v9A2.5 2.5 0 0 0 4.5 17h11a2.5 2.5 0 0 0 2.5-2.5v-7A2.5 2.5 0 0 0 15.5 5H9.7L8.23 3.51A1.75 1.75 0 0 0 6.98 3H4.5ZM3 5.5C3 4.67 3.67 4 4.5 4h2.48c.2 0 .4.08.53.22L8.8 5.5 7.44 6.85a.5.5 0 0 1-.35.15H3V5.5ZM3 8h4.09c.4 0 .78-.16 1.06-.44L9.7 6h5.79c.83 0 1.5.67 1.5 1.5v7c0 .83-.67 1.5-1.5 1.5h-11A1.5 1.5 0 0 1 3 14.5V8Z"),
            new("keyboard", UiStrings.Get("KeyboardTerminal"), "M3 5h14a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2Zm2 4h2V7H5v2Zm4 0h2V7H9v2Zm4 0h2V7h-2v2Zm-8 4h10v-2H5v2Z"),
            new("search", UiStrings.Get("SearchIndexing"), "M13.73 14.44a6.5 6.5 0 1 1 .7-.7l3.42 3.4a.5.5 0 0 1-.7.71l-3.42-3.41ZM9.5 4a5.5 5.5 0 1 0 0 11 5.5 5.5 0 0 0 0-11Z"),
            new("about", UiStrings.Get("About"), "M10.5 8.91a.5.5 0 0 0-1 .09v4.6a.5.5 0 0 0 1-.1V8.91Zm.3-2.16a.75.75 0 1 0-1.5 0 .75.75 0 0 0 1.5 0ZM18 10a8 8 0 1 0-16 0 8 8 0 0 0 16 0ZM3 10a7 7 0 1 1 14 0 7 7 0 0 1-14 0Z"),
        };
        _selectedSection = Sections[0];
        _selectedSection.IsSelected = true;

        ToolbarItems = [];
        SidebarSectionItems = [];
        RefreshToolbarItems();
        RefreshSidebarSectionItems();
        RefreshShortcutItems();
        Main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainWindowViewModel.KeyboardShortcuts)) { RefreshShortcutItems(); RefreshToolbarItems(); } };
        Main.ToolbarLayoutChanged += (_, _) => RefreshToolbarItems();
    }

    public MainWindowViewModel Main { get; }
    public ObservableCollection<ShortcutEditorItem> ShortcutItems { get; } = [];
    [ObservableProperty] private string _shortcutQuery = string.Empty;
    partial void OnShortcutQueryChanged(string value) => RefreshShortcutItems();

    private void RefreshShortcutItems()
    {
        var matching = CommandRegistry.Palette.Where(definition =>
            definition.Label.Contains(ShortcutQuery, StringComparison.OrdinalIgnoreCase)
            || definition.Category.Contains(ShortcutQuery, StringComparison.OrdinalIgnoreCase)
            || CommandRegistry.ResolveGesture(definition.Id, Main).Contains(ShortcutQuery, StringComparison.OrdinalIgnoreCase))
            .OrderBy(definition => definition.Label).ToArray();
        if (ShortcutItems.Select(item => item.Id).SequenceEqual(matching.Select(definition => definition.Id)))
        {
            foreach (var item in ShortcutItems)
                item.Refresh();
            return;
        }
        ShortcutItems.Clear();
        foreach (var definition in matching)
            ShortcutItems.Add(new ShortcutEditorItem(Main, definition));
    }

    [RelayCommand] private void ResetShortcuts() => Main.ResetKeyboardShortcuts();

    public ObservableCollection<ToolbarCommandEditorItem> ToolbarItems { get; }

    public ObservableCollection<SidebarSectionEditorItem> SidebarSectionItems { get; }

    public string AppVersion { get; }

    public string CopyrightNotice { get; }

    public ObservableCollection<SettingsSection> Sections { get; }

    public IReadOnlyList<UiFontOption> UiFontOptions => UiFontCatalog.Options;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesAndShowDialogCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadUpdateCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadAction))]
    [NotifyPropertyChangedFor(nameof(ShowPackagePicker))]
    private IReadOnlyList<ReleaseDownload> _availableDownloads = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadUpdateCommand))]
    [NotifyPropertyChangedFor(nameof(PackageDetails))]
    [NotifyPropertyChangedFor(nameof(ShowPackageDetails))]
    private ReleaseDownload? _selectedDownload;

    public bool HasUpdate => AvailableDownloads.Count > 0;
    public bool ShowDownloadAction => HasUpdate && !IsDownloading;
    public bool ShowPackagePicker => HasUpdate && _distribution == DistributionKind.Unknown;
    public bool ShowPackageDetails => SelectedDownload is not null && _distribution != DistributionKind.Unknown;
    public string PackageDetails => SelectedDownload is { } download
        ? FormatPackageDetails(download)
        : string.Empty;

    internal static string FormatPackageDetails(ReleaseDownload download)
        => UiStrings.Format("UpdatePackageDetails", GetPackageLabel(download), FileSizeFormatter.FormatBinary(download.Size));

    private static string GetPackageLabel(ReleaseDownload download)
        => UiStrings.Get(download.Name.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase)
            ? "UpdatePortablePackage" : download.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase)
                ? "UpdateDiskImagePackage" : "UpdateInstallerPackage");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    private string _changelog = string.Empty;

    public bool HasReleaseNotes => Changelog.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleasePage))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowUpdateDialogCommand))]
    private string? _releasePage;

    public bool HasReleasePage => ReleasePage is not null;

    [RelayCommand(CanExecute = nameof(HasReleasePage))]
    private void ShowUpdateDialog() => Main.ShowUpdateDialog();

    private bool CanCloseUpdateDialog() => !IsDownloading;

    [RelayCommand(CanExecute = nameof(CanCloseUpdateDialog))]
    private void CloseUpdateDialog()
    {
        if (CanCloseUpdateDialog())
            Main.IsUpdateDialogOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAndShowDialog()
    {
        await CheckForUpdatesCommand.ExecuteAsync(null);
        if (HasReleasePage)
            ShowUpdateDialog();
    }

    [RelayCommand(CanExecute = nameof(HasReleasePage))]
    private void OpenReleasePage()
    {
        if (ReleasePage is { } url)
            _messenger.Send(new OpenUrlRequestMessage(url));
    }

    [ObservableProperty]
    private string _downloadDetails = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesAndShowDialogCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseUpdateDialogCommand))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadAction))]
    private bool _isDownloading;

    [ObservableProperty]
    private int _downloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadStatus))]
    private string _downloadStatus = string.Empty;

    public bool HasDownloadStatus => !string.IsNullOrEmpty(DownloadStatus);

    private readonly string _currentVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTitle))]
    [NotifyPropertyChangedFor(nameof(SelectedSectionIndex))]
    private SettingsSection _selectedSection;

    public string SelectedTitle => SelectedSection.Title;

    /// <summary>
    /// Index into <see cref="Sections"/> and into the settings page section host.
    /// The host keeps every section measured so the frames share one width.
    /// </summary>
    public int SelectedSectionIndex => Math.Max(0, Sections.IndexOf(SelectedSection));

    [RelayCommand]
    public void SelectSection(SettingsSection? section)
    {
        if (section is null)
            return;

        foreach (var item in Sections)
            item.IsSelected = ReferenceEquals(item, section);

        SelectedSection = section;
    }

    private bool CanCheckForUpdates() => !IsCheckingForUpdates && !IsDownloading;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdates()
    {
        if (IsCheckingForUpdates || IsDownloading)
            return;

        IsCheckingForUpdates = true;
        ResetUpdateCheckState();
        UpdateStatus = UiStrings.Get("CheckingForUpdates");
        var generation = _updateGeneration;

        try
        {
            if (!HelixVersion.TryParse(_currentVersion, out var current))
            {
                UpdateStatus = UiStrings.Get("CouldNotDetermineTheCurrentVersion");
                return;
            }

            _distribution = await _distributionTask;
            if (generation != _updateGeneration)
                return;

            var found = Main.UpdateChannel == UpdateChannel.Preview
                ? await FindBestPreviewReleaseAsync().ConfigureAwait(true)
                : await FindLatestStableReleaseAsync().ConfigureAwait(true);

            if (generation != _updateGeneration || found is null)
                return;

            await ApplyReleaseResultAsync(current, found.Value, generation);
        }
        catch (TaskCanceledException)
        {
            if (generation == _updateGeneration)
                UpdateStatus = UiStrings.Get("CouldNotCheckForUpdatesTimedOutTry");
        }
        catch (Exception)
        {
            if (generation == _updateGeneration)
                UpdateStatus = UiStrings.Get("CouldNotCheckForUpdatesTryAgainLater");
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private async Task ApplyReleaseResultAsync(HelixVersion current,
        (HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body) release, int generation)
    {
        var (latest, _, downloads, body) = release;
        if (latest <= current)
        {
            UpdateStatus = UiStrings.Format("YouAreUpToDateV", current);
            return;
        }

        var notes = await FindReleaseNotesAsync(latest, body);
        if (generation != _updateGeneration)
            return;

        Changelog = notes ?? string.Empty;
        ReleasePage = $"https://github.com/bolorundurowb/helix-file-explorer/releases/tag/v{latest}";
        UpdateStatus = UiStrings.Format("UpdateAvailableVCurrentV", latest, current);
        AvailableDownloads = downloads;
        SelectedDownload = downloads.Count == 1 ? downloads[0] : null;
        if (!HasUpdate)
            UpdateStatus += UiStrings.Get("NoCompatibleDownloadFound");
    }

    /// <summary>
    /// Stable channel: GitHub's own "latest" already excludes drafts and prereleases, so a
    /// stable install is never offered a preview build.
    /// </summary>
    private async Task<(HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)?> FindLatestStableReleaseAsync()
        => await FindReleaseAsync(LatestReleaseUrl, json => SelectStableRelease(json, _distribution));

    private async Task<(HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)?> FindReleaseAsync(
        string url,
        Func<string, (HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)?> select)
    {
        var generation = _updateGeneration;
        var (status, json) = await _metadataClient.GetAsync(url);
        if (generation != _updateGeneration)
            return null;
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            // Unauthenticated GitHub API calls are rate limited; this is the usual "at times" failure.
            UpdateStatus = UiStrings.Get("CouldNotCheckForUpdatesRateLimitedTry");
            return null;
        }

        if (status != HttpStatusCode.OK)
        {
            UpdateStatus = UiStrings.Get("CouldNotCheckForUpdatesTryAgainLater");
            return null;
        }

        var selected = select(json);
        if (selected is null)
            UpdateStatus = UiStrings.Get("NoReleaseInformationFound");

        return selected;
    }

    /// <summary>
    /// Pulled out of <see cref="FindLatestStableReleaseAsync"/> so the selection logic is
    /// testable without an HTTP round trip; internal rather than private only for that reason.
    /// </summary>
    internal static (HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)? SelectStableRelease(string releaseJson, DistributionKind distribution = DistributionKind.Unknown)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        var tagName = doc.RootElement.GetProperty("tag_name").GetString();
        var htmlUrl = doc.RootElement.GetProperty("html_url").GetString();

        return HelixVersion.TryParse(tagName, out var version) ? (version, htmlUrl, SelectDownloads(doc.RootElement, version, distribution), ReadReleaseBody(doc.RootElement)) : null;
    }

    /// <summary>
    /// Preview channel: inspects the most recent release page (drafts excluded, since a half-finished
    /// release should never be offered as an update) and picks the greatest version across
    /// both channels, so a newer stable release still supersedes an older preview.
    /// </summary>
    private async Task<(HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)?> FindBestPreviewReleaseAsync()
        => await FindReleaseAsync(AllReleasesUrl, json => SelectBestPreviewRelease(json, _distribution));

    /// <summary>
    /// Pulled out of <see cref="FindBestPreviewReleaseAsync"/> so the selection logic is
    /// testable without an HTTP round trip; internal rather than private only for that reason.
    /// </summary>
    internal static (HelixVersion Version, string? Url, IReadOnlyList<ReleaseDownload> Downloads, string? Body)? SelectBestPreviewRelease(string releasesJson, DistributionKind distribution = DistributionKind.Unknown)
    {
        using var doc = JsonDocument.Parse(releasesJson);

        HelixVersion? best = null;
        string? bestUrl = null;
        string? bestBody = null;
        IReadOnlyList<ReleaseDownload> bestDownloads = [];

        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean())
                continue;

            var tagName = release.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            if (!HelixVersion.TryParse(tagName, out var version))
                continue;

            if (best is null || version > best.Value)
            {
                best = version;
                bestDownloads = SelectDownloads(release, version, distribution);
                bestBody = ReadReleaseBody(release);
                bestUrl = release.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            }
        }

        return best is null ? null : (best.Value, bestUrl, bestDownloads, bestBody);
    }

    private static IReadOnlyList<ReleaseDownload> SelectDownloads(JsonElement release, HelixVersion version, DistributionKind distribution)
        => DistributionType.PackageSuffixes(RuntimeInformation.RuntimeIdentifier, distribution).Select(suffix => ReleaseDownload.Select(release, version, suffix))
            .OfType<ReleaseDownload>().ToArray();

    private static string? ReadReleaseBody(JsonElement release)
        => release.TryGetProperty("body", out var body) ? body.GetString() : null;

    private async Task<string?> FindReleaseNotesAsync(HelixVersion version, string? body)
    {
        try
        {
            var (status, changelog) = await _metadataClient.GetAsync(
                $"https://raw.githubusercontent.com/bolorundurowb/helix-file-explorer/v{version}/CHANGELOG.md");
            if (status == HttpStatusCode.OK && ReleaseNotes.Select(changelog, version) is { } notes)
                return notes;
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }

        return string.IsNullOrWhiteSpace(body) ? null : ReleaseNotes.Format(body);
    }

    private bool CanDownloadUpdate() => SelectedDownload is not null && CanCheckForUpdates();

    [RelayCommand(IncludeCancelCommand = true, CanExecute = nameof(CanDownloadUpdate))]
    private async Task DownloadUpdate(CancellationToken cancellationToken)
    {
        if (SelectedDownload is not { } download || IsCheckingForUpdates || IsDownloading)
            return;

        IsDownloading = true;
        DownloadProgress = 0;
        DownloadStatus = string.Empty;
        DownloadDetails = FormatDownloadDetails(new ReleaseDownloadProgress(0, 0, null), download.Size);
        try
        {
            var folder = await _dialogs.PickFolderAsync(UiStrings.Get("ChooseUpdateDownloadFolder"), _downloadsFolder, cancellationToken);
            if (folder is null)
                return;

            DownloadStatus = UiStrings.Get("DownloadingUpdate");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            var progress = new Progress<ReleaseDownloadProgress>(value =>
            {
                DownloadProgress = value.Percentage;
                DownloadDetails = FormatDownloadDetails(value, download.Size);
            });
            var path = await download.SaveAsync(_downloadClient, folder, progress, timeout.Token);
            DownloadStatus = UiStrings.Format("UpdateSavedTo", path);
        }
        catch (OperationCanceledException)
        {
            DownloadStatus = cancellationToken.IsCancellationRequested ? UiStrings.Get("DownloadCancelled") : UiStrings.Get("DownloadTimedOut");
        }
        catch (Exception)
        {
            DownloadStatus = UiStrings.Get("SaveUpdateFailed");
        }
        finally
        {
            IsDownloading = false;
        }
    }

    internal static string FormatDownloadDetails(ReleaseDownloadProgress progress, long totalBytes)
        => UiStrings.Format("UpdateTransferDetails", progress.Percentage,
            TransferRateCalculator.FormatBytesProgress(progress.ReceivedBytes, totalBytes),
            progress.BytesPerSecond is { } rate ? TransferRateCalculator.FormatSpeed(rate) : UiStrings.Get("UpdateEstimatingSpeed"));

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var directory = AppPaths.GetVersionedLogsDirectory();
        Directory.CreateDirectory(directory);
        _messenger.Send(new GlobalNavigationRequestMessage(directory));
    }

    /// <summary>
    /// Called when the update channel changes so a stale status/package from the previous
    /// channel's check cannot linger and point at the wrong release.
    /// </summary>
    public void ResetUpdateCheckState()
    {
        _updateGeneration++;
        Changelog = string.Empty;
        ReleasePage = null;
        SelectedDownload = null;
        AvailableDownloads = [];
        UpdateStatus = string.Empty;
    }

    public void RefreshToolbarItems()
    {
        var order = Main.GetToolbarCommandOrder();
        ToolbarItems.Clear();
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            ToolbarItems.Add(new ToolbarCommandEditorItem(
                id,
                ToolbarLayoutCatalog.GetLabel(id),
                CommandRegistry.ResolveGesture(id, Main),
                Main.IsToolbarCommandVisible(id),
                canMoveUp: i > 0,
                canMoveDown: i < order.Count - 1,
                onVisibilityChanged: visible => Main.SetToolbarCommandVisible(id, visible),
                onMove: delta => Main.MoveToolbarCommand(id, delta)));
        }
    }

    public void RefreshSidebarSectionItems()
    {
        var order = Main.GetSidebarSectionOrder();
        SidebarSectionItems.Clear();
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            SidebarSectionItems.Add(new SidebarSectionEditorItem(
                id,
                FormatSidebarSectionLabel(id),
                Main.IsSidebarSectionVisible(id),
                canMoveUp: i > 0,
                canMoveDown: i < order.Count - 1,
                onVisibilityChanged: visible =>
                {
                    Main.SetSidebarSectionVisible(id, visible);
                    RefreshSidebarSectionItems();
                },
                onMove: delta =>
                {
                    Main.MoveSidebarSection(id, delta);
                    RefreshSidebarSectionItems();
                }));
        }
    }

    public void ReorderToolbarCommand(string sourceCommandId, string targetCommandId)
        => Main.ReorderToolbarCommand(sourceCommandId, targetCommandId);

    public void ReorderSidebarSection(string sourceSectionId, string targetSectionId)
    {
        Main.ReorderSidebarSection(sourceSectionId, targetSectionId);
        RefreshSidebarSectionItems();
    }

    [RelayCommand]
    private void ResetToolbarLayout()
        => Main.ResetToolbarLayoutCommand.Execute(null);

    [RelayCommand]
    private void ResetSidebarSections()
    {
        Main.ResetSidebarSectionsCommand.Execute(null);
        RefreshSidebarSectionItems();
    }

    private static string FormatSidebarSectionLabel(string sectionId) => sectionId.ToLowerInvariant() switch
    {
        "pinned" or "favourites" or "favorites" => UiStrings.Get("Favourites"),
        "drives" => UiStrings.Get("Drives"),
        "network" => UiStrings.Get("Network"),
        _ => sectionId
    };
}

public sealed partial class ToolbarCommandEditorItem : ObservableObject
{
    private readonly Action<bool> _onVisibilityChanged;
    private readonly Action<int> _onMove;
    private bool _isVisible;

    public ToolbarCommandEditorItem(
        string commandId,
        string label,
        string shortcut,
        bool isVisible,
        bool canMoveUp,
        bool canMoveDown,
        Action<bool> onVisibilityChanged,
        Action<int> onMove)
    {
        CommandId = commandId;
        Label = label;
        Shortcut = HelixExplorer.Input.PlatformGestures.Display(shortcut);
        _isVisible = isVisible;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
        _onVisibilityChanged = onVisibilityChanged;
        _onMove = onMove;
    }

    public string CommandId { get; }
    public string Label { get; }
    public string Shortcut { get; }
    public bool HasShortcut => !string.IsNullOrEmpty(Shortcut);
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }
    public string VisibilityAutomationName => UiStrings.Format("ShowOnToolbar", Label);
    public string MoveUpAutomationName => UiStrings.Format("MoveUp", Label);
    public string MoveDownAutomationName => UiStrings.Format("MoveDown", Label);

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value))
                _onVisibilityChanged(value);
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => _onMove(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => _onMove(1);
}

public sealed partial class SidebarSectionEditorItem : ObservableObject
{
    private readonly Action<bool> _onVisibilityChanged;
    private readonly Action<int> _onMove;
    private bool _isVisible;

    public SidebarSectionEditorItem(
        string sectionId,
        string label,
        bool isVisible,
        bool canMoveUp,
        bool canMoveDown,
        Action<bool> onVisibilityChanged,
        Action<int> onMove)
    {
        SectionId = sectionId;
        Label = label;
        _isVisible = isVisible;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
        _onVisibilityChanged = onVisibilityChanged;
        _onMove = onMove;
    }

    public string SectionId { get; }
    public string Label { get; }
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }
    public string VisibilityAutomationName => UiStrings.Format("ShowInSidebar", Label);
    public string MoveUpAutomationName => UiStrings.Format("MoveUp", Label);
    public string MoveDownAutomationName => UiStrings.Format("MoveDown", Label);

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value))
                _onVisibilityChanged(value);
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => _onMove(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => _onMove(1);
}

public sealed partial class SettingsSection(string key, string title, string iconGeometry) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string IconGeometry { get; } = iconGeometry;

    [ObservableProperty]
    private bool _isSelected;
}
