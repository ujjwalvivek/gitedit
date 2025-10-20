using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GitEdit.Core;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GitEdit;

public sealed record KeyboardShortcutEntry(string Gesture, string Action);

public partial class MainWindow : Window
{
    private readonly GitRepository _repository = new();
    private readonly GitRewriteExecutor _rewriteExecutor = new();
    private readonly GitRemotePublisher _remotePublisher = new();
    private readonly RecentRepositoryStore _recentRepositoryStore = new();
    private readonly RepositoryOperationGate _repositoryOperations = new();
    private readonly string? _initialPath;
    private static readonly IReadOnlyList<KeyboardShortcutEntry> KeyboardShortcuts =
    [
        new("Ctrl+O", "Open a local repository folder"),
        new("Ctrl+P", "Open the recent-folder palette"),
        new("Ctrl+R", "Rescan the current repository"),
        new("Ctrl+Shift+P", "Open keyboard controls"),
        new("F2 / Enter", "Edit the single selected commit inline"),
        new("Escape", "Cancel edit, close preview/palette, or clear selection"),
        new("Up / Down", "Move the commit selection"),
        new("Shift + Up / Down", "Extend a contiguous selection range"),
        new("Home / End", "Jump to the oldest or newest visible commit")
    ];
    private RepositorySnapshot? _snapshot;
    private IReadOnlyList<CommitSnapshot> _commits = Array.Empty<CommitSnapshot>();
    private IReadOnlyList<CommitRowState> _rows = Array.Empty<CommitRowState>();
    private IReadOnlyList<string> _recentRepositoryPaths = Array.Empty<string>();
    private CommitSnapshot? _contextCommit;
    private CommitRowState? _inlineEditState;
    private HistoryPlan? _pendingPlan;
    private RewritePreview? _sidebarPreview;
    private bool _sidebarApplyConfirmationRequested;
    private int? _keyboardSelectionAnchor;
    private bool _updatingKeyboardSelection;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(string? initialPath)
    {
        _initialPath = initialPath;
        InitializeComponent();
        Opened += MainWindow_OnOpened;
        Closed += (_, _) => _repositoryOperations.Dispose();
    }

    private async void MainWindow_OnOpened(object? sender, EventArgs e)
    {
        Opened -= MainWindow_OnOpened;

        if (!string.IsNullOrWhiteSpace(_initialPath))
        {
            await OpenRepositoryAsync(_initialPath);
            return;
        }

        var recentRepositories = await _recentRepositoryStore.LoadAsync();
        SetRecentRepositoryPaths(recentRepositories);
        if (_recentRepositoryPaths.Count > 0)
        {
            await OpenRepositoryAsync(_recentRepositoryPaths[0]);
        }
        else
        {
            SetActivity("Open a local Git repository to begin.");
        }
    }

    private async void OpenRepository_OnClick(object? sender, RoutedEventArgs e)
    {
        await OpenRepositoryAsync(null);
    }

    private async void RefreshRepository_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null)
        {
            SetActivity("Open a local Git repository before rescanning.");
            return;
        }

        await OpenRepositoryAsync(_snapshot.RootPath);
    }

    private async void ForcePush_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is not { } snapshot)
        {
            SetActivity("Open a local Git repository before force-pushing.");
            return;
        }

        if (string.IsNullOrWhiteSpace(snapshot.UpstreamName))
        {
            SetActivity("The current branch has no configured upstream.");
            return;
        }

        var operation = _repositoryOperations.Begin();
        SetRepositoryButtonsEnabled(false);
        SetActivity($"Force-pushing {snapshot.BranchName} with lease to {snapshot.UpstreamName}...");

        try
        {
            var result = await _remotePublisher.PushWithLeaseAsync(
                snapshot,
                operation.CancellationToken);
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            SetActivity(result.Summary);
        }
        catch (OperationCanceledException)
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                SetActivity("Force push cancelled.");
            }
        }
        catch (Exception exception)
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                SetActivity($"Force push failed: {exception.Message}");
            }
        }
        finally
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                SetRepositoryButtonsEnabled(true);
            }
        }
    }

    private async void RecentRepository_OnClick(object? sender, RoutedEventArgs e)
    {
        await LoadRecentRepositoriesAsync();
        RecentSearchBox.Text = string.Empty;
        UpdateRecentRepositoryFilter();
        KeyboardPalettePanel.IsVisible = false;
        RecentPalettePanel.IsVisible = true;
        RecentSearchBox.Focus();
    }

    private void KeyboardShortcuts_OnClick(object? sender, RoutedEventArgs e)
    {
        KeyboardSearchBox.Text = string.Empty;
        UpdateKeyboardShortcutFilter();
        RecentPalettePanel.IsVisible = false;
        KeyboardPalettePanel.IsVisible = true;
        KeyboardSearchBox.Focus();
    }

    private void CloseRecentPalette_OnClick(object? sender, RoutedEventArgs e)
    {
        RecentPalettePanel.IsVisible = false;
    }

    private void CloseKeyboardPalette_OnClick(object? sender, RoutedEventArgs e)
    {
        KeyboardPalettePanel.IsVisible = false;
    }

    private void UpdateKeyboardShortcutFilter()
    {
        if (KeyboardSearchBox is null || KeyboardShortcutList is null)
        {
            return;
        }

        var query = KeyboardSearchBox.Text?.Trim();
        var filtered = string.IsNullOrWhiteSpace(query)
            ? KeyboardShortcuts
            : KeyboardShortcuts
                .Where(shortcut =>
                    shortcut.Gesture.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    shortcut.Action.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        KeyboardShortcutList.ItemsSource = filtered;
        KeyboardShortcutList.SelectedIndex = -1;
        KeyboardShortcutEmptyText.IsVisible = filtered.Count == 0;
    }

    private void KeyboardSearch_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateKeyboardShortcutFilter();
    }

    private void KeyboardSearch_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            KeyboardPalettePanel.IsVisible = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && KeyboardShortcutList.ItemCount > 0)
        {
            KeyboardShortcutList.Focus();
            KeyboardShortcutList.SelectedIndex = KeyboardShortcutList.SelectedIndex < 0
                ? 0
                : KeyboardShortcutList.SelectedIndex;
            e.Handled = true;
        }
    }

    private void KeyboardShortcutList_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            KeyboardPalettePanel.IsVisible = false;
            e.Handled = true;
        }
    }

    private async Task LoadRecentRepositoriesAsync()
    {
        var recentRepositories = await _recentRepositoryStore.LoadAsync();
        SetRecentRepositoryPaths(recentRepositories);
    }

    private void SetRecentRepositoryPaths(IEnumerable<string> paths)
    {
        _recentRepositoryPaths = paths
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(RecentRepositoryStore.MaxEntries)
            .ToArray();
        UpdateRecentRepositoryFilter();
    }

    private void RememberRecentRepository(string path)
    {
        var normalizedPath = Path.GetFullPath(path);
        SetRecentRepositoryPaths(
            new[] { normalizedPath }
                .Concat(_recentRepositoryPaths.Where(existing =>
                    !string.Equals(existing, normalizedPath, StringComparison.OrdinalIgnoreCase))));
    }

    private void UpdateRecentRepositoryFilter()
    {
        if (RecentSearchBox is null || RecentRepositoryList is null)
        {
            return;
        }

        var query = RecentSearchBox.Text?.Trim();
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _recentRepositoryPaths
            : _recentRepositoryPaths
                .Where(path => path.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        RecentRepositoryList.ItemsSource = filtered;
        RecentRepositoryList.SelectedIndex = -1;
        RecentEmptyText.IsVisible = filtered.Count == 0;
    }

    private void RecentSearch_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateRecentRepositoryFilter();
    }

    private async void RecentSearch_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RecentPalettePanel.IsVisible = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && RecentRepositoryList.ItemCount > 0)
        {
            RecentRepositoryList.Focus();
            RecentRepositoryList.SelectedIndex = RecentRepositoryList.SelectedIndex < 0
                ? 0
                : RecentRepositoryList.SelectedIndex;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            await OpenSelectedRecentRepositoryAsync();
            e.Handled = true;
        }
    }

    private async void RecentRepositoryList_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RecentPalettePanel.IsVisible = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            await OpenSelectedRecentRepositoryAsync();
            e.Handled = true;
        }
    }

    private async void RecentRepositoryList_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        await OpenSelectedRecentRepositoryAsync();
    }

    private async Task OpenSelectedRecentRepositoryAsync()
    {
        if (RecentRepositoryList.SelectedItem is not string path)
        {
            return;
        }

        RecentPalettePanel.IsVisible = false;
        await OpenRepositoryAsync(path);
    }

    private async Task OpenRepositoryAsync(string? requestedPath)
    {
        var operation = _repositoryOperations.Begin();
        var selectedPath = requestedPath;
        if (selectedPath is null)
        {
            if (!StorageProvider.CanPickFolder)
            {
                SetActivity("This platform does not provide a folder picker.");
                return;
            }

            SetRepositoryButtonsEnabled(false);
            SetActivity("Waiting for a local folder selection...");

            try
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions
                    {
                        Title = "Open a Git repository",
                        AllowMultiple = false
                    });

                if (!_repositoryOperations.IsCurrent(operation))
                {
                    return;
                }

                if (folders.Count == 0)
                {
                    SetActivity("Folder selection cancelled.");
                    return;
                }

                var selectedFolder = folders[0];
                selectedPath = selectedFolder.Path.LocalPath;
                selectedFolder.Dispose();
            }
            catch (OperationCanceledException)
            {
                SetActivity("Repository opening cancelled.");
                return;
            }
            finally
            {
                if (_repositoryOperations.IsCurrent(operation))
                {
                    SetRepositoryButtonsEnabled(true);
                }
            }
        }

        if (!_repositoryOperations.IsCurrent(operation))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            SetActivity("No folder was selected.");
            return;
        }

        SetRepositoryButtonsEnabled(false);
        SetActivity("Reading local Git state...");

        try
        {
            var result = await _repository.OpenAsync(selectedPath, operation.CancellationToken);

            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            if (!result.Succeeded || result.Snapshot is null)
            {
                ClearRepositoryView();
                SetActivity(result.Error ?? "Git could not open the selected folder.");
                return;
            }

            await _recentRepositoryStore.RememberAsync(
                result.Snapshot.RootPath,
                operation.CancellationToken);
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            RememberRecentRepository(result.Snapshot.RootPath);
            ShowSnapshot(result.Snapshot);
        }
        catch (OperationCanceledException)
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                SetActivity("Repository opening cancelled.");
            }
        }
        catch (Exception exception)
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                ClearRepositoryView();
                SetActivity($"Could not open the repository: {exception.Message}");
            }
        }
        finally
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                SetRepositoryButtonsEnabled(true);
            }
        }
    }

    private void SetRepositoryButtonsEnabled(bool enabled)
    {
        KeyboardShortcutsButton.IsEnabled = enabled;
        RecentRepositoryButton.IsEnabled = enabled;
        OpenRepositoryButton.IsEnabled = enabled;
        RefreshRepositoryButton.IsEnabled = enabled && _snapshot is not null;
        ForcePushButton.IsEnabled = enabled &&
            _snapshot is { HeadState: "Branch" } snapshot &&
            !string.IsNullOrWhiteSpace(snapshot.UpstreamName);
    }

    private void ShowSnapshot(RepositorySnapshot snapshot)
    {
        ClearSelection();
        _keyboardSelectionAnchor = null;
        _snapshot = snapshot;
        _commits = snapshot.Commits;
        var graphLayouts = CommitGraphLayoutBuilder.Build(snapshot.Commits);
        _rows = snapshot.Commits
            .Select(commit => new CommitRowState(commit, graphLayouts[commit.Id]))
            .ToArray();
        _contextCommit = null;
        _inlineEditState = null;
        _pendingPlan = null;
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        RepositoryPathText.Text = snapshot.RootPath;
        RepositoryKindText.Text = snapshot.RepositoryKind;
        BranchText.Text = snapshot.BranchName;
        HeadStateText.Text = $"{snapshot.HeadState} · {snapshot.HeadCommit}";
        RepositoryStatusText.Text = snapshot.IsDirty
            ? $"{snapshot.ChangedEntryCount} changed entr{(snapshot.ChangedEntryCount == 1 ? "y" : "ies")}"
            : snapshot.RepositoryKind == "Bare repository"
                ? "Bare repository has no working tree"
                : "Clean working tree";

        CommitList.ItemsSource = _rows;
        NoHistoryText.IsVisible = snapshot.Commits.Count == 0;
        HistorySummaryText.Text = snapshot.HistoryIsTruncated
            ? $"{snapshot.Commits.Count}+"
            : snapshot.Commits.Count.ToString();
        PreviewPlanButton.IsEnabled = false;
        PendingPlanText.Text = _pendingPlan?.DisplaySummary ?? "No history action drafted.";
        UpdateSidebar();
        SetActivity($"Local Git ready · {snapshot.GitVersion}");
    }

    private void ClearRepositoryView()
    {
        RepositoryPathText.Text = "No repository opened";
        RepositoryKindText.Text = "—";
        BranchText.Text = "—";
        HeadStateText.Text = "—";
        RepositoryStatusText.Text = "Waiting for a local repository";
        _commits = Array.Empty<CommitSnapshot>();
        _rows = Array.Empty<CommitRowState>();
        _snapshot = null;
        _contextCommit = null;
        _inlineEditState = null;
        _pendingPlan = null;
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        _keyboardSelectionAnchor = null;
        CommitList.ItemsSource = Array.Empty<CommitRowState>();
        NoHistoryText.IsVisible = true;
        HistorySummaryText.Text = "No history loaded";
        PreviewPlanButton.IsEnabled = false;
        PendingPlanText.Text = _pendingPlan?.DisplaySummary ?? "No history action drafted.";
        UpdateSidebar();
    }

    private void SetActivity(string message)
    {
        ActivityText.Text = message;
    }

    private async void MainWindow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (KeyboardPalettePanel.IsVisible)
            {
                KeyboardPalettePanel.IsVisible = false;
                SetActivity("Keyboard controls palette closed.");
            }
            else if (RecentPalettePanel.IsVisible)
            {
                RecentPalettePanel.IsVisible = false;
                SetActivity("Recent repository palette closed.");
            }
            else if (_inlineEditState is { } rowState)
            {
                rowState.CancelEdit();
                _inlineEditState = null;
                _pendingPlan = null;
                _sidebarPreview = null;
                _sidebarApplyConfirmationRequested = false;
                UpdateSidebar();
                SetActivity("Inline edit cancelled. No Git mutation was started.");
            }
            else if (_sidebarPreview is not null)
            {
                ClosePreview_OnClick(null, new RoutedEventArgs());
            }
            else
            {
                ClearSelection();
                SetActivity("Selection cleared.");
            }

            e.Handled = true;
            return;
        }

        if (e.Source is TextBox)
        {
            return;
        }

        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (control && e.Key == Key.O)
        {
            e.Handled = true;
            await OpenRepositoryAsync(null);
            return;
        }

        if (control && e.Key == Key.R)
        {
            e.Handled = true;
            if (_snapshot is null)
            {
                SetActivity("Open a local Git repository before rescanning.");
            }
            else
            {
                await OpenRepositoryAsync(_snapshot.RootPath);
            }

            return;
        }

        if (control && shift && e.Key == Key.P)
        {
            e.Handled = true;
            KeyboardShortcuts_OnClick(null, new RoutedEventArgs());
            return;
        }

        if (control && e.Key == Key.P)
        {
            e.Handled = true;
            RecentRepository_OnClick(null, new RoutedEventArgs());
            return;
        }

        if (e.Key is Key.F2 or Key.Enter)
        {
            var selected = GetSelectedCommits();
            if (selected.Count == 1)
            {
                e.Handled = true;
                BeginInlineEdit(selected[0]);
            }

            return;
        }

        var extendSelection = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        switch (e.Key)
        {
            case Key.Up:
                MoveKeyboardSelection(-1, extendSelection);
                e.Handled = true;
                break;
            case Key.Down:
                MoveKeyboardSelection(1, extendSelection);
                e.Handled = true;
                break;
            case Key.Home:
                MoveKeyboardSelectionTo(0, extendSelection);
                e.Handled = true;
                break;
            case Key.End:
                MoveKeyboardSelectionTo(_rows.Count - 1, extendSelection);
                e.Handled = true;
                break;
        }
    }

    private void MoveKeyboardSelection(int delta, bool extend)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        var selectedIndexes = GetSelectedIndexes();
        var targetIndex = selectedIndexes.Count == 0
            ? delta < 0 ? _rows.Count - 1 : 0
            : delta < 0
                ? selectedIndexes[0] - 1
                : selectedIndexes[^1] + 1;
        targetIndex = Math.Clamp(targetIndex, 0, _rows.Count - 1);
        MoveKeyboardSelectionTo(targetIndex, extend);
    }

    private void MoveKeyboardSelectionTo(int targetIndex, bool extend)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        targetIndex = Math.Clamp(targetIndex, 0, _rows.Count - 1);
        var selectedIndexes = GetSelectedIndexes();
        var anchor = _keyboardSelectionAnchor ??
            (selectedIndexes.Count == 0 ? targetIndex : selectedIndexes[0]);

        var first = extend ? Math.Min(anchor, targetIndex) : targetIndex;
        var last = extend ? Math.Max(anchor, targetIndex) : targetIndex;

        _updatingKeyboardSelection = true;
        try
        {
            CommitList.SelectedItems?.Clear();
            for (var index = first; index <= last; index++)
            {
                CommitList.SelectedItems?.Add(_rows[index]);
            }
        }
        finally
        {
            _updatingKeyboardSelection = false;
        }

        _keyboardSelectionAnchor = anchor;
        CommitList.Focus();
        UpdateSidebar();
    }

    private IReadOnlyList<int> GetSelectedIndexes() =>
        _rows
            .Select((row, index) => (row, index))
            .Where(pair => IsCommitSelected(pair.row.Commit.Id))
            .Select(pair => pair.index)
            .ToArray();

    private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button)
        {
            return;
        }

        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void ChromeMinimize_OnClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void ChromeMaximize_OnClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
    }

    private void ChromeClose_OnClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CommitList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingKeyboardSelection)
        {
            _keyboardSelectionAnchor = null;
        }

        if (_sidebarPreview is null)
        {
            UpdateSidebar();
        }
    }

    private void CommitRow_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control row ||
            e.GetCurrentPoint(row).Properties.PointerUpdateKind !=
            PointerUpdateKind.RightButtonPressed)
        {
            return;
        }

        if (row.DataContext is not CommitRowState rowState)
        {
            return;
        }

        _contextCommit = rowState.Commit;

        if (!IsCommitSelected(rowState.Commit.Id))
        {
            SelectOnly(rowState.Commit);
        }
    }

    private void CommitContextMenu_OnOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu)
        {
            return;
        }

        _contextCommit = (contextMenu.Tag as CommitRowState)?.Commit;
        if (_contextCommit is not null && !IsCommitSelected(_contextCommit.Id))
        {
            SelectOnly(_contextCommit);
        }

        var selection = GetSelection();
        foreach (var item in contextMenu.Items.OfType<MenuItem>())
        {
            item.IsEnabled = (item.Tag as string) switch
            {
                "squash" => selection.CanSquash,
                "fixup" => selection.CanFixup,
                _ => true
            };
        }

    }

    private void CommitAction_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem || _contextCommit is null)
        {
            return;
        }

        switch (menuItem.Tag as string)
        {
            case "edit":
                BeginInlineEdit(_contextCommit);
                break;
            case "squash":
                var selection = GetSelection();
                if (!selection.CanSquash || selection.CommitBelow is null)
                {
                    SetActivity($"Cannot draft squash: {selection.UnavailableReason}");
                    break;
                }

                BeginSquashEdit(selection.CommitBelow, selection.Commits);
                break;
            case "fixup":
                var fixupSelection = GetSelection();
                if (!fixupSelection.CanFixup || fixupSelection.CommitBelow is null)
                {
                    SetActivity($"Cannot draft fixup: {fixupSelection.UnavailableReason}");
                    break;
                }

                RoutePlan(new FixupRangePlan(
                    fixupSelection.CommitIds,
                    fixupSelection.CommitBelow.Id));
                break;
        }
    }

    private void BeginInlineEdit(CommitSnapshot commit)
    {
        if (_snapshot is null || GetRowState(commit.Id) is not { } rowState)
        {
            SetActivity("The selected commit is no longer in the loaded history.");
            return;
        }

        if (_inlineEditState is not null && !ReferenceEquals(_inlineEditState, rowState))
        {
            _inlineEditState.CancelEdit();
        }

        _pendingPlan = null;
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        _inlineEditState = rowState;
        SelectOnly(commit);
        rowState.BeginEdit();
        UpdateSidebar();
        SetActivity($"Editing {commit.ShortId} inline. No Git mutation has started.");
    }

    private void BeginSquashEdit(
        CommitSnapshot target,
        IReadOnlyList<CommitSnapshot> selectedCommits)
    {
        if (_snapshot is null || GetRowState(target.Id) is not { } rowState)
        {
            SetActivity("The squash target is no longer in the loaded history.");
            return;
        }

        if (_inlineEditState is not null && !ReferenceEquals(_inlineEditState, rowState))
        {
            _inlineEditState.CancelEdit();
        }

        _pendingPlan = null;
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        _contextCommit = target;
        _inlineEditState = rowState;
        rowState.BeginSquashEdit(selectedCommits);
        UpdateSidebar();
        SetActivity($"Editing the squash result into {target.ShortId} inline. No Git mutation has started.");
    }

    private void InlineEditCancel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CommitRowState rowState })
        {
            return;
        }

        rowState.CancelEdit();
        if (ReferenceEquals(_inlineEditState, rowState))
        {
            _inlineEditState = null;
            _pendingPlan = null;
            _sidebarPreview = null;
            _sidebarApplyConfirmationRequested = false;
        }

        UpdateSidebar();
        SetActivity("Inline edit cancelled. No Git mutation was started.");
    }

    private void InlineMetadata_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CommitRowState rowState })
        {
            return;
        }

        rowState.ToggleMetadata();
        SetActivity(rowState.IsMetadataExpanded
            ? "Commit metadata editing expanded inline."
            : "Commit metadata editing collapsed.");
    }

    private async void InlineEditSubmit_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CommitRowState rowState } ||
            _snapshot is null ||
            rowState.IsBusy)
        {
            return;
        }

        var plan = rowState.CreatePlan(out var validationError);
        if (plan is null)
        {
            rowState.SetError(validationError ?? "The inline edit is not valid.");
            return;
        }

        var snapshot = _snapshot;
        var preview = RewritePreviewBuilder.Build(snapshot, plan);
        _pendingPlan = plan;
        _sidebarPreview = preview;
        _sidebarApplyConfirmationRequested = false;
        ConfigurePreviewSidebar(plan, preview);

        if (!preview.CanProceed)
        {
            rowState.SetError(preview.DisplayStatus);
            SetActivity("Inline edit is blocked. Review the inspector for the reason.");
            return;
        }

        if (!rowState.IsConfirming)
        {
            rowState.SetConfirming();
            SetActivity(plan is SquashRangePlan
                ? "Squash draft loaded in the inspector. Press Confirm in the target row to rewrite local history."
                : "Draft loaded in the inspector. Press Confirm in the row to rewrite local history.");
            return;
        }

        rowState.SetBusy();
        await ApplyPlanAsync(snapshot, plan, preview, rowState);
    }

    private void RoutePlan(HistoryPlan plan)
    {
        if (_inlineEditState is not null)
        {
            _inlineEditState.CancelEdit();
            _inlineEditState = null;
        }

        _pendingPlan = plan;
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        PreviewPlanButton.IsEnabled = true;
        PendingPlanText.Text = plan.DisplaySummary;
        UpdateSidebar();
        SetActivity($"{plan.Operation} drafted from the selected commit state. No Git mutation was started.");
    }

    private async void PreviewPlan_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _pendingPlan is null)
        {
            SetActivity("There is no local draft plan to preview.");
            return;
        }

        var snapshot = _snapshot;
        var plan = _pendingPlan;
        var preview = RewritePreviewBuilder.Build(snapshot, plan);
        _sidebarPreview = preview;
        _sidebarApplyConfirmationRequested = false;
        ConfigurePreviewSidebar(plan, preview);
        SetActivity("Preview loaded in the inspector. No Git mutation was started.");
    }

    private async void PreviewApply_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _pendingPlan is null || _sidebarPreview is null || !_sidebarPreview.CanProceed)
        {
            return;
        }

        if (!_sidebarApplyConfirmationRequested)
        {
            _sidebarApplyConfirmationRequested = true;
            _inlineEditState?.SetConfirming();
            PreviewApplyButton.Content = "Confirm local apply";
            PreviewStatusText.Text = "This will rewrite local commit IDs and move the current local HEAD. Confirm to continue.";
            PreviewFooterText.Text = "No Git command has started. Confirmation is required.";
            return;
        }

        _inlineEditState?.SetBusy();
        await ApplyPlanAsync(_snapshot, _pendingPlan, _sidebarPreview, _inlineEditState);
    }

    private void ClosePreview_OnClick(object? sender, RoutedEventArgs e)
    {
        var preview = _sidebarPreview;
        _inlineEditState?.SetConfirming(false);
        _sidebarPreview = null;
        _sidebarApplyConfirmationRequested = false;
        UpdateSidebar();
        SetActivity(preview is null
            ? "No preview is open."
            : preview.CanProceed
                ? "Preview closed. No Git mutation was started."
                : $"Preview closed; operation remains blocked: {preview.Blockers[0]}");
    }

    private async Task ApplyPlanAsync(
        RepositorySnapshot snapshot,
        HistoryPlan plan,
        RewritePreview preview,
        CommitRowState? inlineEditState = null)
    {
        var operation = _repositoryOperations.Begin();
        SetRepositoryButtonsEnabled(false);
        PreviewPlanButton.IsEnabled = false;
        SetActivity("Verifying the local repository and creating a recovery ref...");

        try
        {
            var result = await _rewriteExecutor.ApplyAsync(
                snapshot,
                plan,
                preview,
                operation.CancellationToken);
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            if (!result.Succeeded)
            {
                inlineEditState?.SetConfirming(false);
                inlineEditState?.SetBusy(false);
                _sidebarApplyConfirmationRequested = false;
                ConfigurePreviewSidebar(plan, preview);
                SetActivity(result.Summary);
                return;
            }

            SetActivity($"{result.Summary} Refreshing the local read model...");
            var refreshed = await _repository.OpenAsync(
                snapshot.RootPath,
                operation.CancellationToken);
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            if (!refreshed.Succeeded || refreshed.Snapshot is null)
            {
                SetActivity(
                    $"{result.Summary} The rewrite completed, but refresh failed: {refreshed.Error ?? "unknown Git error"}");
                return;
            }

            ShowSnapshot(refreshed.Snapshot);
            SetActivity(result.Summary);
        }
        catch (OperationCanceledException)
        {
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            inlineEditState?.SetConfirming(false);
            inlineEditState?.SetBusy(false);
            _sidebarApplyConfirmationRequested = false;
            ConfigurePreviewSidebar(plan, preview);
            SetActivity("Local rewrite cancelled. Check the recovery ref and repository state before retrying.");
        }
        catch (Exception exception)
        {
            if (!_repositoryOperations.IsCurrent(operation))
            {
                return;
            }

            inlineEditState?.SetConfirming(false);
            inlineEditState?.SetBusy(false);
            _sidebarApplyConfirmationRequested = false;
            ConfigurePreviewSidebar(plan, preview);
            SetActivity($"Local rewrite failed: {exception.Message}");
        }
        finally
        {
            if (_repositoryOperations.IsCurrent(operation))
            {
                inlineEditState?.SetBusy(false);
                SetRepositoryButtonsEnabled(true);
                if (_pendingPlan is not null)
                {
                    PreviewPlanButton.IsEnabled = true;
                }
            }
        }
    }

    private CommitSelection GetSelection() =>
        CommitSelectionRules.Analyze(_commits, GetSelectedCommits());

    private IReadOnlyList<CommitSnapshot> GetSelectedCommits() =>
        CommitList.SelectedItems is { } selectedItems
            ? selectedItems.OfType<CommitRowState>().Select(row => row.Commit).ToArray()
            : Array.Empty<CommitSnapshot>();

    private CommitRowState? GetRowState(string commitId) =>
        _rows.FirstOrDefault(row => string.Equals(row.Commit.Id, commitId, StringComparison.Ordinal));

    private bool IsCommitSelected(string commitId) =>
        GetSelectedCommits().Any(commit => string.Equals(commit.Id, commitId, StringComparison.Ordinal));

    private void UpdateSidebar()
    {
        if (_sidebarPreview is not null && _pendingPlan is not null)
        {
            ConfigurePreviewSidebar(_pendingPlan, _sidebarPreview);
            return;
        }

        var commit = GetDetailCommit();
        NoSelectionPanel.IsVisible = commit is null;
        SelectedCommitPanel.IsVisible = commit is not null;
        PendingPlanPanel.IsVisible = _pendingPlan is not null;
        PreviewPanel.IsVisible = false;
        PreviewPlanButton.IsEnabled = _pendingPlan is not null;

        if (commit is null)
        {
            return;
        }

        SelectedCommitSubjectText.Text = commit.DisplaySubject;
        SelectedCommitRefText.Text = commit.DisplayRefNames;
        SelectedCommitIdText.Text = commit.Id;
        SelectedCommitAuthorText.Text = $"author {commit.AuthorName} <{commit.AuthorEmail}>";
        SelectedCommitCommitterText.Text = $"committer {commit.CommitterName} <{commit.CommitterEmail}>";
        SelectedCommitDatesText.Text =
            $"author date {CommitEditRules.FormatDate(commit.AuthorDate)}\n" +
            $"committer date {CommitEditRules.FormatDate(commit.CommitterDate)}";
        SelectedCommitParentsText.Text = commit.DisplayParents;
        SelectedCommitMessageText.Text = string.IsNullOrEmpty(commit.Message)
            ? "(empty commit message)"
            : commit.Message;
    }

    private void ConfigurePreviewSidebar(HistoryPlan plan, RewritePreview preview)
    {
        NoSelectionPanel.IsVisible = false;
        SelectedCommitPanel.IsVisible = GetDetailCommit() is not null;
        PendingPlanPanel.IsVisible = false;
        PreviewPanel.IsVisible = true;
        PreviewStatusText.Text = preview.DisplayStatus;
        PreviewTargetText.Text = $"{preview.TargetShortId} ({preview.TargetCommitId})";
        PreviewBaseText.Text = preview.BaseShortId;
        PreviewRangeText.Text = plan switch
        {
            SquashRangePlan squashPlan => $"{preview.TargetShortId} + {squashPlan.CommitIds.Count} selected commit{(squashPlan.CommitIds.Count == 1 ? string.Empty : "s")} → one commit · {preview.HeadShortId}",
            FixupRangePlan fixupPlan => $"{preview.TargetShortId} + {fixupPlan.CommitIds.Count} selected commit{(fixupPlan.CommitIds.Count == 1 ? string.Empty : "s")} → target message retained · {preview.HeadShortId}",
            _ => preview.DisplayRange
        };
        PreviewImpactText.Text = preview.RewriteCommits.Count == 0
            ? "No affected commits resolved"
            : plan switch
            {
                SquashRangePlan squashPreview => $"{preview.RewriteCommits.Count} path commit IDs will be regenerated; {squashPreview.CommitIds.Count} selected commits fold into the target",
                FixupRangePlan fixupPreview => $"{preview.RewriteCommits.Count} path commit IDs will be regenerated; {fixupPreview.CommitIds.Count} selected commits fold into the target without changing its message",
                _ => $"{preview.RewriteCommits.Count} commit IDs will be regenerated"
            };
        PreviewCommitsList.ItemsSource = preview.RewriteCommits;

        PreviewBlockersBorder.IsVisible = preview.Blockers.Count > 0;
        PreviewBlockersText.Text = string.Join(Environment.NewLine, preview.Blockers.Select(blocker => $"• {blocker}"));
        PreviewWarningsBorder.IsVisible = preview.Warnings.Count > 0;
        PreviewWarningsText.Text = string.Join(Environment.NewLine, preview.Warnings.Select(warning => $"• {warning}"));

        if (preview.Edit is { } edit)
        {
            PreviewPayloadSummaryText.Text = plan is SquashRangePlan squash
                ? $"Squash payload · {squash.CommitIds.Count} selected commit{(squash.CommitIds.Count == 1 ? string.Empty : "s")} folded into {preview.TargetShortId} · final message editable"
                : edit.HasChanges
                    ? $"{(edit.MessageChanged ? "message" : string.Empty)}{(edit.MessageChanged && edit.MetadataChanged ? " + " : string.Empty)}{(edit.MetadataChanged ? "metadata" : string.Empty)} changed"
                    : "No payload values changed";
            PreviewCurrentMessageText.Text = $"CURRENT MESSAGE\n{FormatMessage(edit.CurrentSubject, edit.CurrentBody)}";
            PreviewDraftMessageText.Text = $"DRAFT MESSAGE\n{FormatMessage(edit.DraftSubject, edit.DraftBody)}";
            PreviewCurrentMetadataText.Text = $"CURRENT METADATA\n{FormatMetadata(edit.CurrentMetadata)}";
            PreviewDraftMetadataText.Text = $"DRAFT METADATA\n{FormatMetadata(edit.DraftMetadata)}";
        }
        else
        {
            PreviewPayloadSummaryText.Text = plan switch
            {
                FixupRangePlan => "Fixup payload · target message and metadata are retained; selected changes fold into its tree.",
                _ => "Range structure only; no single-commit payload delta is available."
            };
            PreviewCurrentMessageText.Text = string.Empty;
            PreviewDraftMessageText.Text = string.Empty;
            PreviewCurrentMetadataText.Text = string.Empty;
            PreviewDraftMetadataText.Text = string.Empty;
        }

        PreviewApplyButton.IsEnabled = preview.CanProceed;
        PreviewApplyButton.Content = preview.CanProceed
            ? _sidebarApplyConfirmationRequested ? "Confirm local apply" : "Apply locally..."
            : "Apply unavailable";
        PreviewFooterText.Text = preview.CanProceed
            ? _sidebarApplyConfirmationRequested
                ? "No Git command has started. Confirmation is required."
                : "Review the payload and affected IDs before applying."
            : "Preview is blocked. No Git command was started.";
    }

    private CommitSnapshot? GetDetailCommit()
    {
        if (_inlineEditState is { IsEditing: true })
        {
            return _inlineEditState.Commit;
        }

        if (_contextCommit is not null && IsCommitSelected(_contextCommit.Id))
        {
            return _contextCommit;
        }

        return GetSelectedCommits().FirstOrDefault();
    }

    private static string FormatMessage(string subject, string body) =>
        string.IsNullOrEmpty(body) ? subject : $"{subject}\n{body}";

    private static string FormatMetadata(CommitMetadataDraft metadata) =>
        $"author {metadata.AuthorName} <{metadata.AuthorEmail}>\n" +
        $"committer {metadata.CommitterName} <{metadata.CommitterEmail}>\n" +
        $"dates {CommitEditRules.FormatDate(metadata.AuthorDate)} / {CommitEditRules.FormatDate(metadata.CommitterDate)}";

    private void ClearSelection()
    {
        _keyboardSelectionAnchor = null;
        CommitList.SelectedItems?.Clear();
    }

    private void SelectOnly(CommitSnapshot commit)
    {
        if (CommitList.SelectedItems is not { } selectedItems)
        {
            return;
        }

        selectedItems.Clear();
        if (GetRowState(commit.Id) is { } rowState)
        {
            selectedItems.Add(rowState);
        }
    }

}

public sealed class CommitRowState : INotifyPropertyChanged
{
    private bool _isEditing;
    private bool _isConfirming;
    private bool _isBusy;
    private bool _isSquashEditing;
    private bool _metadataExpanded;
    private bool _committerLinked;
    private IReadOnlyList<string> _squashCommitIds = Array.Empty<string>();
    private string _draftSubject = string.Empty;
    private string _draftBody = string.Empty;
    private string _draftAuthorName = string.Empty;
    private string _draftAuthorEmail = string.Empty;
    private string _draftAuthorDate = string.Empty;
    private string _draftCommitterName = string.Empty;
    private string _draftCommitterEmail = string.Empty;
    private string _draftCommitterDate = string.Empty;
    private string _inlineError = string.Empty;

    public CommitRowState(CommitSnapshot commit, CommitGraphLayout? graph = null)
    {
        Commit = commit;
        Graph = graph;
    }

    public CommitSnapshot Commit { get; }

    public CommitGraphLayout? Graph { get; }

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (_isEditing == value)
            {
                return;
            }

            _isEditing = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDisplayMode));
        }
    }

    public bool IsDisplayMode => !IsEditing;

    public bool IsSquashEditing => _isSquashEditing;

    public bool IsMetadataExpanded
    {
        get => _metadataExpanded;
        private set
        {
            if (_metadataExpanded == value)
            {
                return;
            }

            _metadataExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MetadataButtonText));
        }
    }

    public string MetadataButtonText => IsMetadataExpanded ? "Hide metadata" : "Metadata";

    public bool IsConfirming
    {
        get => _isConfirming;
        private set
        {
            if (_isConfirming == value)
            {
                return;
            }

            _isConfirming = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubmitButtonText));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value)
            {
                return;
            }

            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubmitButtonText));
            OnPropertyChanged(nameof(IsSubmitEnabled));
            OnPropertyChanged(nameof(CommitterFieldsEnabled));
        }
    }

    public bool IsSubmitEnabled => !IsBusy;

    public bool CommitterFieldsEnabled => !_committerLinked && !IsBusy;

    public string SubmitButtonText => IsBusy
        ? "…"
        : IsConfirming
            ? "Confirm"
            : IsSquashEditing
                ? "Preview"
                : "Submit";

    public bool HasInlineError => !string.IsNullOrWhiteSpace(_inlineError);

    public string InlineError
    {
        get => _inlineError;
        private set
        {
            if (_inlineError == value)
            {
                return;
            }

            _inlineError = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasInlineError));
        }
    }

    public string DraftSubject
    {
        get => _draftSubject;
        set
        {
            if (_draftSubject == value)
            {
                return;
            }

            _draftSubject = value ?? string.Empty;
            OnPropertyChanged();
            ClearError();
        }
    }

    public string DraftBody
    {
        get => _draftBody;
        set
        {
            if (_draftBody == value)
            {
                return;
            }

            _draftBody = value ?? string.Empty;
            OnPropertyChanged();
            ClearError();
        }
    }

    public string DraftAuthorName
    {
        get => _draftAuthorName;
        set
        {
            var next = value ?? string.Empty;
            if (_draftAuthorName == next)
            {
                return;
            }

            _draftAuthorName = next;
            OnPropertyChanged();
            if (_committerLinked)
            {
                _draftCommitterName = next;
                OnPropertyChanged(nameof(DraftCommitterName));
            }

            ClearError();
        }
    }

    public string DraftAuthorEmail
    {
        get => _draftAuthorEmail;
        set
        {
            var next = value ?? string.Empty;
            if (_draftAuthorEmail == next)
            {
                return;
            }

            _draftAuthorEmail = next;
            OnPropertyChanged();
            if (_committerLinked)
            {
                _draftCommitterEmail = next;
                OnPropertyChanged(nameof(DraftCommitterEmail));
            }

            ClearError();
        }
    }

    public string DraftAuthorDate
    {
        get => _draftAuthorDate;
        set
        {
            var next = value ?? string.Empty;
            if (_draftAuthorDate == next)
            {
                return;
            }

            _draftAuthorDate = next;
            OnPropertyChanged();
            if (_committerLinked)
            {
                _draftCommitterDate = next;
                OnPropertyChanged(nameof(DraftCommitterDate));
            }

            ClearError();
        }
    }

    public string DraftCommitterName
    {
        get => _draftCommitterName;
        set
        {
            var next = value ?? string.Empty;
            if (_draftCommitterName == next)
            {
                return;
            }

            _draftCommitterName = next;
            OnPropertyChanged();
            ClearError();
        }
    }

    public string DraftCommitterEmail
    {
        get => _draftCommitterEmail;
        set
        {
            var next = value ?? string.Empty;
            if (_draftCommitterEmail == next)
            {
                return;
            }

            _draftCommitterEmail = next;
            OnPropertyChanged();
            ClearError();
        }
    }

    public string DraftCommitterDate
    {
        get => _draftCommitterDate;
        set
        {
            var next = value ?? string.Empty;
            if (_draftCommitterDate == next)
            {
                return;
            }

            _draftCommitterDate = next;
            OnPropertyChanged();
            ClearError();
        }
    }

    public bool CommitterLinked
    {
        get => _committerLinked;
        set
        {
            if (_committerLinked == value)
            {
                return;
            }

            _committerLinked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CommitterFieldsEnabled));

            if (_committerLinked)
            {
                _draftCommitterName = _draftAuthorName;
                _draftCommitterEmail = _draftAuthorEmail;
                _draftCommitterDate = _draftAuthorDate;
                OnPropertyChanged(nameof(DraftCommitterName));
                OnPropertyChanged(nameof(DraftCommitterEmail));
                OnPropertyChanged(nameof(DraftCommitterDate));
            }

            ClearError();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void BeginEdit()
    {
        _isSquashEditing = false;
        _squashCommitIds = Array.Empty<string>();
        _draftSubject = Commit.Subject;
        _draftBody = Commit.Body;
        _draftAuthorName = Commit.AuthorName;
        _draftAuthorEmail = Commit.AuthorEmail;
        _draftAuthorDate = CommitEditRules.FormatDate(Commit.AuthorDate);
        _draftCommitterName = Commit.CommitterName;
        _draftCommitterEmail = Commit.CommitterEmail;
        _draftCommitterDate = CommitEditRules.FormatDate(Commit.CommitterDate);
        _committerLinked = string.Equals(_draftAuthorName, _draftCommitterName, StringComparison.Ordinal) &&
            string.Equals(_draftAuthorEmail, _draftCommitterEmail, StringComparison.Ordinal) &&
            string.Equals(_draftAuthorDate, _draftCommitterDate, StringComparison.Ordinal);
        _isConfirming = false;
        _isBusy = false;
        _metadataExpanded = false;
        _inlineError = string.Empty;
        IsEditing = true;
        NotifyDraftFields();
        OnPropertyChanged(nameof(CommitterLinked));
        OnPropertyChanged(nameof(CommitterFieldsEnabled));
        OnPropertyChanged(nameof(SubmitButtonText));
        OnPropertyChanged(nameof(IsSubmitEnabled));
        OnPropertyChanged(nameof(HasInlineError));
        OnPropertyChanged(nameof(IsMetadataExpanded));
        OnPropertyChanged(nameof(MetadataButtonText));
        OnPropertyChanged(nameof(IsSquashEditing));
    }

    public void BeginSquashEdit(IReadOnlyList<CommitSnapshot> selectedCommits)
    {
        _isSquashEditing = true;
        _squashCommitIds = selectedCommits
            .Select(commit => commit.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var composedMessage = CommitMessageComposer.Compose(
            new[] { Commit }.Concat(selectedCommits.Reverse()));
        var (subject, body) = CommitMessageComposer.SplitForEditor(composedMessage);
        _draftSubject = subject;
        _draftBody = body;
        _draftAuthorName = Commit.AuthorName;
        _draftAuthorEmail = Commit.AuthorEmail;
        _draftAuthorDate = CommitEditRules.FormatDate(Commit.AuthorDate);
        _draftCommitterName = Commit.CommitterName;
        _draftCommitterEmail = Commit.CommitterEmail;
        _draftCommitterDate = CommitEditRules.FormatDate(Commit.CommitterDate);
        _committerLinked = string.Equals(_draftAuthorName, _draftCommitterName, StringComparison.Ordinal) &&
            string.Equals(_draftAuthorEmail, _draftCommitterEmail, StringComparison.Ordinal) &&
            string.Equals(_draftAuthorDate, _draftCommitterDate, StringComparison.Ordinal);
        _isConfirming = false;
        _isBusy = false;
        _metadataExpanded = false;
        _inlineError = string.Empty;
        IsEditing = true;
        NotifyDraftFields();
        OnPropertyChanged(nameof(CommitterLinked));
        OnPropertyChanged(nameof(CommitterFieldsEnabled));
        OnPropertyChanged(nameof(SubmitButtonText));
        OnPropertyChanged(nameof(IsSubmitEnabled));
        OnPropertyChanged(nameof(HasInlineError));
        OnPropertyChanged(nameof(IsMetadataExpanded));
        OnPropertyChanged(nameof(MetadataButtonText));
        OnPropertyChanged(nameof(IsSquashEditing));
    }

    public void CancelEdit()
    {
        _isSquashEditing = false;
        _squashCommitIds = Array.Empty<string>();
        IsEditing = false;
        IsConfirming = false;
        IsBusy = false;
        IsMetadataExpanded = false;
        InlineError = string.Empty;
        OnPropertyChanged(nameof(IsSquashEditing));
        OnPropertyChanged(nameof(SubmitButtonText));
    }

    public void SetConfirming(bool value = true)
    {
        IsConfirming = value;
        ClearError();
    }

    public void SetBusy(bool value = true)
    {
        IsBusy = value;
    }

    public void ToggleMetadata()
    {
        IsMetadataExpanded = !IsMetadataExpanded;
    }

    public void SetError(string message)
    {
        InlineError = message;
        IsConfirming = false;
        IsBusy = false;
        if (message.Contains("author", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("committer", StringComparison.OrdinalIgnoreCase))
        {
            IsMetadataExpanded = true;
        }
    }

    public HistoryPlan? CreatePlan(out string? error)
    {
        error = CommitEditRules.ValidateMessage(_draftSubject, _draftBody);
        if (error is not null)
        {
            return null;
        }

        if (!CommitEditRules.TryParseDate(_draftAuthorDate, out var authorDate))
        {
            error = $"Author date must use {CommitEditRules.DateFormat}.";
            return null;
        }

        if (!CommitEditRules.TryParseDate(_draftCommitterDate, out var committerDate))
        {
            error = $"Committer date must use {CommitEditRules.DateFormat}.";
            return null;
        }

        var metadata = new CommitMetadataDraft(
            _draftAuthorName.Trim(),
            _draftAuthorEmail.Trim(),
            authorDate,
            _draftCommitterName.Trim(),
            _draftCommitterEmail.Trim(),
            committerDate);
        error = CommitEditRules.ValidateMetadata(metadata);
        if (error is not null)
        {
            return null;
        }

        return _isSquashEditing
            ? new SquashRangePlan(_squashCommitIds, Commit.Id, _draftSubject, _draftBody, metadata)
            : new EditCommitPlan(Commit.Id, _draftSubject, _draftBody, metadata);
    }

    private void NotifyDraftFields()
    {
        OnPropertyChanged(nameof(DraftSubject));
        OnPropertyChanged(nameof(DraftBody));
        OnPropertyChanged(nameof(DraftAuthorName));
        OnPropertyChanged(nameof(DraftAuthorEmail));
        OnPropertyChanged(nameof(DraftAuthorDate));
        OnPropertyChanged(nameof(DraftCommitterName));
        OnPropertyChanged(nameof(DraftCommitterEmail));
        OnPropertyChanged(nameof(DraftCommitterDate));
    }

    private void ClearError()
    {
        if (!string.IsNullOrEmpty(_inlineError))
        {
            InlineError = string.Empty;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
