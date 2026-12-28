using HelixExplorer.Localization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    private readonly IFileSystemProvider _batchFileSystem;
    private readonly IFileOperationService _batchOperations;
    private readonly IFileOperationHistory _batchHistory;
    private FileSystemEntry[] _batchSources = [];
    private PaneViewModel? _batchPane;
    private BatchRenamePreset? _previewedRule;
    private readonly ILogger<MainWindowViewModel> _batchLogger;
    private readonly CancellationTokenScope _batchPreviewScope = new();
    internal Task PendingBatchPreview { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    private bool _canApplyBatchPreview;

    public IReadOnlyList<BatchRenameRule> BatchRules { get; } = Enum.GetValues<BatchRenameRule>();

    [ObservableProperty]
    private BatchRenamePreset? _selectedBatchPreset;

    [ObservableProperty]
    private IReadOnlyList<BatchRenamePreset> _batchPresets = [];

    [ObservableProperty]
    private string _batchPresetName = string.Empty;

    [ObservableProperty]
    private string _batchPattern = string.Empty;

    [ObservableProperty]
    private string _batchValue = string.Empty;

    [ObservableProperty]
    private bool _batchPreserveExtension = true;

    [ObservableProperty]
    private BatchRenameRule _batchRule;

    [ObservableProperty]
    private IReadOnlyList<BatchRenameRow> _batchRows = [];

    [ObservableProperty]
    private string _batchRenameMessage = string.Empty;

    [ObservableProperty]
    private bool _isBatchRenameOpen;

    partial void OnBatchRuleChanged(BatchRenameRule value) => QueueBatchPreview();
    partial void OnBatchPatternChanged(string value) => QueueBatchPreview();
    partial void OnBatchValueChanged(string value) => QueueBatchPreview();
    partial void OnBatchPreserveExtensionChanged(bool value) => QueueBatchPreview();

    partial void OnIsBatchRenameOpenChanged(bool value)
    {
        if (!value)
            _batchPreviewScope.Cancel();
    }

    private void QueueBatchPreview()
    {
        if (!IsBatchRenameOpen)
            return;

        PendingBatchPreview = UpdateBatchPreviewAsync(debounce: true);
        FireAndForgetSafe.Run(PendingBatchPreview, _batchLogger);
    }

    partial void OnSelectedBatchPresetChanged(BatchRenamePreset? value)
    {
        if (value is null)
            return;

        BatchRule = value.Rule;
        BatchPattern = value.Pattern;
        BatchValue = value.Value;
        BatchPreserveExtension = value.PreserveExtension;
        BatchPresetName = value.Name;
    }

    internal bool TryBeginBatchRename()
    {
        if (ActivePane is not { HasSelectionForOps: true, SelectedCount: > 1, IsSearchMode: false } pane
            || !CanUseGlobalFileShortcuts())
            return false;

        _batchPane = pane;
        _batchSources = pane.SelectedEntries.Select(entry => entry.Entry).ToArray();
        _previewedRule = null;
        BatchRows = [];
        IsBatchRenameOpen = true;
        QueueBatchPreview();
        LoadBatchPresetsCommand.Execute(null);
        return true;
    }

    [RelayCommand]
    private async Task LoadBatchPresetsAsync()
        => BatchPresets = (await Task.Run(_workspaceSettings.Load)).BatchRenamePresets;

    [RelayCommand]
    private async Task SaveBatchPresetAsync()
    {
        var name = BatchPresetName.Trim();
        if (name.Length == 0)
        {
            BatchRenameMessage = UiStrings.Get("EnterAPresetName");
            return;
        }

        var preset = CurrentBatchRule() with { Name = name };
        try
        {
            await Task.Run(() => _workspaceSettings.Update(settings =>
            {
                settings.BatchRenamePresets.RemoveAll(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                settings.BatchRenamePresets.Add(preset);
            }));
            await LoadBatchPresetsAsync();
            BatchRenameMessage = UiStrings.Get("PresetSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BatchRenameMessage = UiStrings.Get("ThePresetCouldNotBeSaved");
        }
    }

    [RelayCommand]
    private void CloseBatchRename()
    {
        if (ApplyBatchRenameCommand.IsRunning)
        {
            ApplyBatchRenameCommand.Cancel();
            return;
        }

        IsBatchRenameOpen = false;
    }

    private BatchRenamePreset CurrentBatchRule()
        => new(string.Empty, BatchRule, BatchPattern, BatchValue, BatchPreserveExtension);

    private Task<IReadOnlyList<BatchRenameRow>> PlanBatchAsync(FileSystemEntry[] sources, BatchRenamePreset rule)
        => Task.Run(() => BatchRenamePlanner.Plan(sources, rule, _batchFileSystem.PathComparer,
            _batchFileSystem.IsValidFileName, path => _batchFileSystem.FileExists(path) || _batchFileSystem.DirectoryExists(path)));

    private async Task UpdateBatchPreviewAsync(bool debounce)
    {
        var token = _batchPreviewScope.Renew();
        var sources = _batchSources;
        var rule = CurrentBatchRule();
        _previewedRule = null;
        CanApplyBatchPreview = false;
        BatchRenameMessage = UiStrings.Get("UpdatingPreview");
        try
        {
            if (debounce)
                await Task.Delay(250, token);

            var rows = await PlanBatchAsync(sources, rule);
            if (token.IsCancellationRequested || !IsBatchRenameOpen)
                return;

            BatchRows = rows;
            _previewedRule = rule;
            var hasErrors = rows.Any(row => row.Error is not null);
            var changeCount = rows.Count(row => row.OriginalName != row.ProposedName);
            CanApplyBatchPreview = !hasErrors && changeCount > 0;
            BatchRenameMessage = hasErrors
                ? UiStrings.Get("ResolveTheErrorsBeforeApplyingThisRule")
                : UiStrings.Format("NamesWillChange", changeCount);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            if (token.IsCancellationRequested)
                return;

            BatchRows = [];
            BatchRenameMessage = UiStrings.Get("ThisRenameRuleIsInvalidOrTooComplex");
        }
    }

    [RelayCommand]
    private async Task ApplyBatchRenameAsync(CancellationToken cancellationToken)
    {
        var rule = CurrentBatchRule();
        if (_batchPane is not { } pane || _previewedRule != rule || _operationReporter.HasActive)
        {
            BatchRenameMessage = UiStrings.Get("PreviewTheCurrentRuleBeforeApplyingIt");
            return;
        }

        var rows = await PlanBatchAsync(_batchSources, rule);
        if (!IsBatchRenameOpen || CurrentBatchRule() != rule || rows.Any(row => row.Error is not null) || !rows.SequenceEqual(BatchRows))
        {
            await UpdateBatchPreviewAsync(debounce: false);
            return;
        }

        var changed = rows.Where(row => row.OriginalName != row.ProposedName).ToArray();
        if (changed.Length == 0 || cancellationToken.IsCancellationRequested)
            return;

        // Staging all sources first makes swaps and case-only renames use the same non-overwriting path.
        var stages = changed.Select(row => new FileOperationChange(row.Change.SourcePath,
            Path.Combine(Path.GetDirectoryName(row.Change.SourcePath)!, $".helix-rename-{Guid.NewGuid():N}"))).ToArray();
        var steps = stages.Concat(changed.Select((row, index) =>
            new FileOperationChange(stages[index].DestinationPath, row.Change.DestinationPath))).ToArray();

        _operationReporter.Begin(FileOperationKind.Move, totalItems: 0, UiStrings.Get("RenamingFiles"));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _operationReporter.CancellationToken);
        var completed = await BatchRenameExecutor.RunStepsAsync(_batchOperations, steps, linked.Token);
        ReportBatchRename(completed, steps.Length, changed.Length);
        await pane.RefreshAsync(showLoading: false);
    }

    private void ReportBatchRename(IReadOnlyList<FileOperationChange> completed, int stepCount, int changedCount)
    {
        if (completed.Count > 0)
            _batchHistory.Push(new FileOperationBatch(UndoableOperationKind.BatchRename, UiStrings.Get("BatchRename"), completed));

        if (completed.Count == stepCount)
        {
            _operationReporter.Complete(FileOperationKind.Move, changedCount, UiStrings.Format("RenamedItems", changedCount));
            IsBatchRenameOpen = false;
        }
        else
        {
            BatchRenameMessage = completed.Count > 0
                ? UiStrings.Get("TheRenameWasInterruptedUndoCanRecoverThe")
                : UiStrings.Get("TheRenameWasInterruptedAndTheOriginalNames");
            _operationReporter.Fail(BatchRenameMessage);
        }
    }
}
