using Avalonia.Controls;
using Avalonia.Interactivity;
using GitEdit.Core;

namespace GitEdit;

public partial class MainWindow : Window
{
    private readonly GitRepository _repository = new();

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OpenRepository_OnClick(object? sender, RoutedEventArgs e)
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
                new Avalonia.Platform.Storage.FolderPickerOpenOptions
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
            var selectedPath = selectedFolder.Path.LocalPath;
            selectedFolder.Dispose();

            SetActivity("Reading local Git state...");
            var result = await _repository.OpenAsync(selectedPath);

            if (!result.Succeeded || result.Snapshot is null)
            {
                RepositoryPathText.Text = "No repository opened";
                BranchText.Text = "—";
                RepositoryStatusText.Text = "The selected folder is not open";
                SetActivity(result.Error ?? "Git could not open the selected folder.");
                return;
            }

            var snapshot = result.Snapshot;
            RepositoryPathText.Text = snapshot.RootPath;
            BranchText.Text = $"{snapshot.BranchName} · {snapshot.HeadCommit}";
            RepositoryStatusText.Text = snapshot.IsDirty
                ? $"{snapshot.ChangedEntryCount} changed entr{(snapshot.ChangedEntryCount == 1 ? "y" : "ies")}"
                : "Clean working tree";
            SetActivity($"Local Git ready · {snapshot.GitVersion}");
        }
        catch (OperationCanceledException)
        {
            SetActivity("Repository opening cancelled.");
        }
        catch (Exception exception)
        {
            SetActivity($"Could not open the repository: {exception.Message}");
        }
        finally
        {
            OpenRepositoryButton.IsEnabled = true;
        }
    }

    private void SetActivity(string message)
    {
        ActivityText.Text = message;
    }
}

