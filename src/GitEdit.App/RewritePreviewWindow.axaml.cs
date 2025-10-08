using Avalonia.Controls;
using Avalonia.Interactivity;
using GitEdit.Core;

namespace GitEdit;

public partial class RewritePreviewWindow : Window
{
    private bool _applyConfirmationRequested;

    public RewritePreviewWindow()
    {
        InitializeComponent();
    }

    public RewritePreviewWindow(HistoryPlan plan, RewritePreview preview)
        : this()
    {
        Configure(plan, preview);
    }

    private void Configure(HistoryPlan plan, RewritePreview preview)
    {
        Title = $"{plan.Operation} preview";
        OperationText.Text = $"{plan.Operation} · draft review";
        StatusText.Text = preview.DisplayStatus;
        TargetText.Text = $"{preview.TargetShortId} ({preview.TargetCommitId})";
        BaseText.Text = preview.BaseShortId;
        RangeText.Text = preview.DisplayRange;
        SelectedText.Text = preview.SelectedCommitIds.Count == 0
            ? "(none)"
            : string.Join(", ", preview.SelectedCommitIds.Select(Shorten));
        RewriteCommitsList.ItemsSource = preview.RewriteCommits;

        BlockersBorder.IsVisible = preview.Blockers.Count > 0;
        BlockersText.Text = string.Join(
            Environment.NewLine,
            preview.Blockers.Select(blocker => $"• {blocker}"));

        WarningsBorder.IsVisible = preview.Warnings.Count > 0;
        WarningsText.Text = string.Join(
            Environment.NewLine,
            preview.Warnings.Select(warning => $"• {warning}"));

        _applyConfirmationRequested = false;
        ApplyButton.IsEnabled = preview.CanProceed;
        ApplyButton.Content = preview.CanProceed
            ? "Apply locally..."
            : "Apply unavailable";
        FooterText.Text = preview.CanProceed
            ? "Informational preview only. No Git command was started."
            : "Preview is blocked. No Git command was started.";
    }

    private void Apply_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!_applyConfirmationRequested)
        {
            _applyConfirmationRequested = true;
            ApplyButton.Content = "Confirm local apply";
            StatusText.Text = "This will rewrite local commit IDs and move the current local HEAD. Click Confirm local apply to continue, or Close to leave the repository unchanged.";
            FooterText.Text = "No Git command has started. Confirmation is required.";
            return;
        }

        Close(true);
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}
