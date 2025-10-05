using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GitEdit.Core;

namespace GitEdit;

public partial class MainWindow : Window
{
    private readonly GitRepository _repository = new();
    private readonly string? _initialPath;
    private RepositorySnapshot? _snapshot;
    private IReadOnlyList<CommitSnapshot> _commits = Array.Empty<CommitSnapshot>();
    private CommitSnapshot? _contextCommit;
    private HistoryPlan? _pendingPlan;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(string? initialPath)
    {
        _initialPath = initialPath;
        InitializeComponent();
        Opened += MainWindow_OnOpened;
    }

    private async void MainWindow_OnOpened(object? sender, EventArgs e)
    {
        Opened -= MainWindow_OnOpened;

        if (!string.IsNullOrWhiteSpace(_initialPath))
        {
            await OpenRepositoryAsync(_initialPath);
        }
    }

    private async void OpenRepository_OnClick(object? sender, RoutedEventArgs e)
    {
        await OpenRepositoryAsync(null);
    }

    private async Task OpenRepositoryAsync(string? requestedPath)
    {
        var selectedPath = requestedPath;
        if (selectedPath is null)
        {
            if (!StorageProvider.CanPickFolder)
            {
                SetActivity("This platform does not provide a folder picker.");
                return;
            }

            OpenRepositoryButton.IsEnabled = false;
            SetActivity("Waiting for a local folder selection...");

            try
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions
                    {
                        Title = "Open a Git repository",
                        AllowMultiple = false
                    });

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
                OpenRepositoryButton.IsEnabled = true;
            }
        }

        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            SetActivity("No folder was selected.");
            return;
        }

        OpenRepositoryButton.IsEnabled = false;
        SetActivity("Reading local Git state...");

        try
        {
            var result = await _repository.OpenAsync(selectedPath);

            if (!result.Succeeded || result.Snapshot is null)
            {
                ClearRepositoryView();
                SetActivity(result.Error ?? "Git could not open the selected folder.");
                return;
            }

            ShowSnapshot(result.Snapshot);
        }
        catch (OperationCanceledException)
        {
            SetActivity("Repository opening cancelled.");
        }
        catch (Exception exception)
        {
            ClearRepositoryView();
            SetActivity($"Could not open the repository: {exception.Message}");
        }
        finally
        {
            OpenRepositoryButton.IsEnabled = true;
        }
    }

    private void ShowSnapshot(RepositorySnapshot snapshot)
    {
        ClearSelection();
        _snapshot = snapshot;
        _commits = snapshot.Commits;
        _contextCommit = null;
        _pendingPlan = null;
        RepositoryPathText.Text = snapshot.RootPath;
        RepositoryKindText.Text = snapshot.RepositoryKind;
        BranchText.Text = snapshot.BranchName;
        HeadStateText.Text = $"{snapshot.HeadState} · {snapshot.HeadCommit}";
        RepositoryStatusText.Text = snapshot.IsDirty
            ? $"{snapshot.ChangedEntryCount} changed entr{(snapshot.ChangedEntryCount == 1 ? "y" : "ies")}"
            : snapshot.RepositoryKind == "Bare repository"
                ? "Bare repository has no working tree"
                : "Clean working tree";

        CommitList.ItemsSource = snapshot.Commits;
        NoHistoryText.IsVisible = snapshot.Commits.Count == 0;
        HistorySummaryText.Text = snapshot.HistoryIsTruncated
            ? $"Showing first {snapshot.Commits.Count} commits · history continues"
            : $"{snapshot.Commits.Count} commit{(snapshot.Commits.Count == 1 ? string.Empty : "s")} loaded";
        PreviewPlanButton.IsEnabled = false;
        PendingPlanText.Text = _pendingPlan?.DisplaySummary ?? "No history action drafted.";
        UpdateSelectionState();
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
        _snapshot = null;
        _contextCommit = null;
        _pendingPlan = null;
        CommitList.ItemsSource = Array.Empty<CommitSnapshot>();
        NoHistoryText.IsVisible = true;
        HistorySummaryText.Text = "No history loaded";
        PreviewPlanButton.IsEnabled = false;
        PendingPlanText.Text = _pendingPlan?.DisplaySummary ?? "No history action drafted.";
        UpdateSelectionState();
    }

    private void SetActivity(string message)
    {
        ActivityText.Text = message;
    }

    private void CommitList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionState();
    }

    private void CommitRow_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control row ||
            e.GetCurrentPoint(row).Properties.PointerUpdateKind !=
            PointerUpdateKind.RightButtonPressed)
        {
            return;
        }

        if (row.DataContext is not CommitSnapshot commit)
        {
            return;
        }

        _contextCommit = commit;

        if (!IsCommitSelected(commit.Id))
        {
            SelectOnly(commit);
        }
    }

    private void CommitContextMenu_OnOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu)
        {
            return;
        }

        _contextCommit = contextMenu.Tag as CommitSnapshot;
        if (_contextCommit is not null && !IsCommitSelected(_contextCommit.Id))
        {
            SelectOnly(_contextCommit);
        }

        var selection = GetSelection();
        var squashItem = contextMenu.Items
            .OfType<MenuItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, "squash", StringComparison.Ordinal));

        if (squashItem is not null)
        {
            squashItem.IsEnabled = selection.CanSquash;
        }

        UpdateSelectionState();
    }

    private async void CommitAction_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem || _contextCommit is null)
        {
            return;
        }

        switch (menuItem.Tag as string)
        {
            case "reword":
                await OpenEditDialogAsync(_contextCommit, CommitEditMode.Reword);
                break;
            case "metadata":
                await OpenEditDialogAsync(_contextCommit, CommitEditMode.Metadata);
                break;
            case "squash":
                var plan = CreateSquashPlan();
                if (plan is not null)
                {
                    RoutePlan(plan);
                }

                break;
        }
    }

    private async Task OpenEditDialogAsync(CommitSnapshot commit, CommitEditMode mode)
    {
        var dialog = new CommitEditWindow(commit, mode);
        var plan = await dialog.ShowDialog<HistoryPlan?>(this);

        if (plan is null)
        {
            SetActivity($"{mode} draft cancelled. No Git mutation was started.");
            return;
        }

        RoutePlan(plan);
    }

    private HistoryPlan? CreateSquashPlan()
    {
        var selection = GetSelection();
        if (!selection.CanSquash)
        {
            SetActivity($"Cannot draft squash: {selection.UnavailableReason}");
            return null;
        }

        return new SquashRangePlan(selection.CommitIds, selection.CommitBelow!.Id);
    }

    private void RoutePlan(HistoryPlan plan)
    {
        _pendingPlan = plan;
        PreviewPlanButton.IsEnabled = true;
        PendingPlanText.Text = plan.DisplaySummary;
        SetActivity($"{plan.Operation} drafted from the selected commit state. No Git mutation was started.");
    }

    private async void PreviewPlan_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _pendingPlan is null)
        {
            SetActivity("There is no local draft plan to preview.");
            return;
        }

        var preview = RewritePreviewBuilder.Build(_snapshot, _pendingPlan);
        var dialog = new RewritePreviewWindow(_pendingPlan, preview);
        await dialog.ShowDialog(this);

        SetActivity(preview.CanProceed
            ? "Preview closed. No Git mutation was started."
            : $"Preview closed; operation remains blocked: {preview.Blockers[0]}");
    }

    private CommitSelection GetSelection() =>
        CommitSelectionRules.Analyze(_commits, GetSelectedCommits());

    private IReadOnlyList<CommitSnapshot> GetSelectedCommits() =>
        CommitList.SelectedItems is { } selectedItems
            ? selectedItems.OfType<CommitSnapshot>().ToArray()
            : Array.Empty<CommitSnapshot>();

    private bool IsCommitSelected(string commitId) =>
        GetSelectedCommits().Any(commit => string.Equals(commit.Id, commitId, StringComparison.Ordinal));

    private void UpdateSelectionState()
    {
        var selection = GetSelection();
        SelectionSummaryText.Text = selection.UnavailableReason is null
            ? selection.DisplaySummary
            : $"{selection.DisplaySummary} · {selection.UnavailableReason}";
    }

    private void ClearSelection()
    {
        CommitList.SelectedItems?.Clear();
    }

    private void SelectOnly(CommitSnapshot commit)
    {
        if (CommitList.SelectedItems is not { } selectedItems)
        {
            return;
        }

        selectedItems.Clear();
        selectedItems.Add(commit);
    }
}
