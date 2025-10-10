using Avalonia.Controls;
using Avalonia.Interactivity;
using GitEdit.Core;

namespace GitEdit;

public partial class CommitEditWindow : Window
{
    private CommitSnapshot? _commit;

    public CommitEditWindow()
    {
        InitializeComponent();
    }

    public CommitEditWindow(CommitSnapshot commit)
        : this()
    {
        _commit = commit;
        Configure();
    }

    private void Configure()
    {
        if (_commit is null)
        {
            return;
        }

        DialogTitleText.Text = "Edit commit";
        TargetText.Text = $"{_commit.ShortId} · {_commit.DisplaySubject}";
        InstructionText.Text = "Edit the commit message and identity together as one coherent rewrite. This creates a draft plan only; the repository is not changed.";

        SubjectTextBox.Text = _commit.Subject;
        BodyTextBox.Text = _commit.Body;
        AuthorNameTextBox.Text = _commit.AuthorName;
        AuthorEmailTextBox.Text = _commit.AuthorEmail;
        AuthorDateTextBox.Text = CommitEditRules.FormatDate(_commit.AuthorDate);
        CommitterNameTextBox.Text = _commit.CommitterName;
        CommitterEmailTextBox.Text = _commit.CommitterEmail;
        CommitterDateTextBox.Text = CommitEditRules.FormatDate(_commit.CommitterDate);
        SameIdentityCheckBox.IsChecked = string.Equals(
            _commit.AuthorName,
            _commit.CommitterName,
            StringComparison.Ordinal) &&
            string.Equals(
                _commit.AuthorEmail,
                _commit.CommitterEmail,
                StringComparison.Ordinal) &&
            string.Equals(
                CommitEditRules.FormatDate(_commit.AuthorDate),
                CommitEditRules.FormatDate(_commit.CommitterDate),
                StringComparison.Ordinal);
        UpdateCommitterIdentityState();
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

        var subject = SubjectTextBox.Text ?? string.Empty;
        var body = BodyTextBox.Text ?? string.Empty;
        var messageError = CommitEditRules.ValidateMessage(subject, body);

        if (messageError is not null)
        {
            ShowValidationError(messageError);
            return;
        }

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
        var metadataError = CommitEditRules.ValidateMetadata(metadata);

        if (metadataError is not null)
        {
            ShowValidationError(metadataError);
            return;
        }

        Close(new EditCommitPlan(_commit!.Id, subject, body, metadata));
    }

    private void AuthorField_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (SameIdentityCheckBox.IsChecked == true)
        {
            UpdateCommitterIdentityState();
        }
    }

    private void SameIdentity_OnChanged(object? sender, RoutedEventArgs e)
    {
        UpdateCommitterIdentityState();
    }

    private void UpdateCommitterIdentityState()
    {
        var sameAsAuthor = SameIdentityCheckBox.IsChecked == true;
        CommitterNameTextBox.IsEnabled = !sameAsAuthor;
        CommitterEmailTextBox.IsEnabled = !sameAsAuthor;
        CommitterDateTextBox.IsEnabled = !sameAsAuthor;

        if (sameAsAuthor)
        {
            CommitterNameTextBox.Text = AuthorNameTextBox.Text;
            CommitterEmailTextBox.Text = AuthorEmailTextBox.Text;
            CommitterDateTextBox.Text = AuthorDateTextBox.Text;
        }
    }

    private void ShowValidationError(string message)
    {
        ValidationText.Text = message;
    }
}
