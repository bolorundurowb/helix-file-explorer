using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Localization;

namespace HelixExplorer.ViewModels;

/// <summary>One line in the duplicate results. The list stays flat so every line can be virtualised.</summary>
public abstract class DuplicateRow : ObservableObject
{
    public abstract string AccessibleName { get; }
}

public sealed class DuplicateGroupRow : DuplicateRow
{
    private readonly Action<DuplicateGroupRow> _onSelectionChanged;
    private bool _isUpdatingSelection;

    public DuplicateGroupRow(
        DuplicateGroup group, Func<long, string> formatSize, Action<DuplicateGroupRow> onSelectionChanged)
    {
        Group = group;
        _onSelectionChanged = onSelectionChanged;
        Locations = [.. group.Locations.Select(location => new DuplicateLocationRow(this, location))];

        var copies = group.CopyCount == Locations.Count
            ? UiStrings.Format(group.CopyCount == 1 ? "DuplicateCopiesOne" : "DuplicateCopiesOther", group.CopyCount)
            : UiStrings.Format("DuplicateCopiesInLocations", group.CopyCount, Locations.Count);
        Title = UiStrings.Format("DuplicateGroupTitle", copies, formatSize(group.SizeBytes));
        ReclaimableLabel = group.ReclaimableBytes > 0
            ? UiStrings.Format("DuplicateUpToReclaimable", formatSize(group.ReclaimableBytes))
            : UiStrings.Get("DuplicateNoSpaceToReclaim");
    }

    public DuplicateGroup Group { get; }

    public IReadOnlyList<DuplicateLocationRow> Locations { get; }

    public string Title { get; }

    public string ReclaimableLabel { get; }

    public override string AccessibleName => $"{Title}, {ReclaimableLabel}";

    public IReadOnlySet<string> SelectedPaths { get; private set; } = new HashSet<string>();

    public long SelectedFreedBytes { get; private set; }

    internal bool CanSelectAnother => SelectedPaths.Count < Locations.Count - 1;

    internal void SelectExtras()
    {
        var extras = Group.GetExtraLocations().Select(location => location.FullPath).ToHashSet(StringComparer.Ordinal);
        SetSelection(extras);
    }

    internal void ClearSelection() => SetSelection(new HashSet<string>());

    internal void OnLocationSelectionChanged()
    {
        if (_isUpdatingSelection)
            return;

        SelectedPaths = Locations.Where(row => row.IsSelected)
            .Select(row => row.Location.FullPath)
            .ToHashSet(StringComparer.Ordinal);
        PublishSelection();
    }

    private void SetSelection(HashSet<string> paths)
    {
        _isUpdatingSelection = true;
        SelectedPaths = paths;
        foreach (var row in Locations)
            row.IsSelected = paths.Contains(row.Location.FullPath);
        _isUpdatingSelection = false;
        PublishSelection();
    }

    private void PublishSelection()
    {
        SelectedFreedBytes = Group.GetFreedBytes(SelectedPaths);
        foreach (var row in Locations)
            row.RefreshAvailability();
        _onSelectionChanged(this);
    }
}

public sealed partial class DuplicateLocationRow(DuplicateGroupRow group, DuplicateLocation location) : DuplicateRow
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isSelected;

    public DuplicateLocation Location => location;

    public string NameStem { get; } = Path.GetFileNameWithoutExtension(location.FullPath);

    /// <summary>Shown separately so that shortening a long name never hides the extension.</summary>
    public string Extension { get; } = Path.GetExtension(location.FullPath);

    public string Folder { get; } = Path.GetDirectoryName(location.FullPath) ?? string.Empty;

    public string ModifiedLabel { get; }
        = location.ModifiedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public bool IsHardLink => location.LinkCount > 1;

    public bool CanSelect => IsSelected || group.CanSelectAnother;

    /// <summary>True when every other location is selected, which makes this the one that stays.</summary>
    public bool IsKept => !CanSelect;

    public override string AccessibleName
    {
        get
        {
            var state = IsSelected
                ? UiStrings.Get("DuplicateStateSelected")
                : IsKept ? UiStrings.Get("DuplicateStateKept") : UiStrings.Get("DuplicateStateNotSelected");
            var link = IsHardLink ? UiStrings.Get("DuplicateLocationHardLink") : string.Empty;
            return UiStrings.Format("DuplicateLocationAccessible", NameStem + Extension, Folder, ModifiedLabel, link, state);
        }
    }

    partial void OnIsSelectedChanged(bool value) => group.OnLocationSelectionChanged();

    internal void Toggle()
    {
        if (CanSelect)
            IsSelected = !IsSelected;
    }

    internal void RefreshAvailability()
    {
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(IsKept));
        OnPropertyChanged(nameof(AccessibleName));
    }
}

public sealed class DuplicateIssueRow(DuplicateScanIssue issue) : DuplicateRow
{
    public string Path => issue.Path;

    public string Reason => issue.Kind switch
    {
        DuplicateScanIssueKind.Changed => UiStrings.Get("DuplicateChangedDuringScan"),
        DuplicateScanIssueKind.OnlineOnly => UiStrings.Get("DuplicateOnlineOnly"),
        DuplicateScanIssueKind.UnknownStorage => UiStrings.Get("DuplicateIssueCouldNotCheckHardLinks"),
        _ => UiStrings.Get("DuplicateCouldNotBeRead"),
    };

    public override string AccessibleName => $"{Path}, {Reason}";
}
