using Avalonia.Controls;
using Avalonia.Interactivity;
using GitEdit.Core;

namespace GitEdit;

public enum CommitEditMode
{
    Reword,
    Metadata
}

public partial class CommitEditWindow : Window
{
    private CommitSnapshot? _commit;
    private CommitEditMode _mode;

    public CommitEditWindow()
    {
        InitializeComponent();
    }

    public CommitEditWindow(CommitSnapshot commit, CommitEditMode mode)
        : this()
    {
        _commit = commit;
        _mode = mode;
        Configure();
    }

    private void Configure()
    {
        if (_commit is null)
        {
            return;
        }

        var isReword = _mode == CommitEditMode.Reword;
        DialogTitleText.Text = isReword ? "Reword commit" : "Edit commit metadata";
        TargetText.Text = $"{_commit.ShortId} · {_commit.DisplaySubject}";
        InstructionText.Text = isReword
            ? "Edit the subject, body, or trailers. This creates a draft plan only; the repository is not changed."
            : "Edit author and committer values independently. Dates use an explicit timezone-bearing format and create a draft plan only.";
        MessageEditorPanel.IsVisible = isReword;
        MetadataEditorPanel.IsVisible = !isReword;

        SubjectTextBox.Text = _commit.Subject;
        BodyTextBox.Text = _commit.Body;
        AuthorNameTextBox.Text = _commit.AuthorName;
        AuthorEmailTextBox.Text = _commit.AuthorEmail;
        AuthorDateTextBox.Text = CommitEditRules.FormatDate(_commit.AuthorDate);
        CommitterNameTextBox.Text = _commit.CommitterName;
        CommitterEmailTextBox.Text = _commit.CommitterEmail;
        CommitterDateTextBox.Text = CommitEditRules.FormatDate(_commit.CommitterDate);
    }

    private void Cancel_OnClick(object? sender, RoutedEventArgs e)
    {
        Close((HistoryPlan?)null);
    }

    private void CreatePlan_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_commit is null)
        {
            Close((HistoryPlan?)null);
            return;
        }

        if (_mode == CommitEditMode.Reword)
        {
            CreateRewordPlan();
            return;
        }

        CreateMetadataPlan();
    }

    private void CreateRewordPlan()
    {
        var subject = SubjectTextBox.Text ?? string.Empty;
        var body = BodyTextBox.Text ?? string.Empty;
        var validationError = CommitEditRules.ValidateMessage(subject, body);

        if (validationError is not null)
        {
            ShowValidationError(validationError);
            return;
        }

        Close(new RewordCommitPlan(_commit!.Id, subject, body));
    }

    private void CreateMetadataPlan()
    {
        var authorName = AuthorNameTextBox.Text?.Trim() ?? string.Empty;
        var authorEmail = AuthorEmailTextBox.Text?.Trim() ?? string.Empty;
        var committerName = CommitterNameTextBox.Text?.Trim() ?? string.Empty;
        var committerEmail = CommitterEmailTextBox.Text?.Trim() ?? string.Empty;

        if (!CommitEditRules.TryParseDate(AuthorDateTextBox.Text, out var authorDate))
        {
            ShowValidationError($"Author date must use {CommitEditRules.DateFormat}.");
            return;
        }

        if (!CommitEditRules.TryParseDate(CommitterDateTextBox.Text, out var committerDate))
        {
            ShowValidationError($"Committer date must use {CommitEditRules.DateFormat}.");
            return;
        }

        var metadata = new CommitMetadataDraft(
            authorName,
            authorEmail,
            authorDate,
            committerName,
            committerEmail,
            committerDate);
        var validationError = CommitEditRules.ValidateMetadata(metadata);

        if (validationError is not null)
        {
            ShowValidationError(validationError);
            return;
        }

        Close(new EditCommitMetadataPlan(_commit!.Id, metadata));
    }

    private void ShowValidationError(string message)
    {
        ValidationText.Text = message;
    }
}
