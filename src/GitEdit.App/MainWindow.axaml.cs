using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GitEdit.Core;

namespace GitEdit;

public partial class MainWindow : Window
{
    private readonly GitRepository _repository = new();
    private readonly string? _initialPath;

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
        SetActivity($"Local Git ready · {snapshot.GitVersion}");
    }

    private void ClearRepositoryView()
    {
        RepositoryPathText.Text = "No repository opened";
        RepositoryKindText.Text = "—";
        BranchText.Text = "—";
        HeadStateText.Text = "—";
        RepositoryStatusText.Text = "Waiting for a local repository";
        CommitList.ItemsSource = Array.Empty<CommitSnapshot>();
        NoHistoryText.IsVisible = true;
        HistorySummaryText.Text = "No history loaded";
    }

    private void SetActivity(string message)
    {
        ActivityText.Text = message;
    }
}
