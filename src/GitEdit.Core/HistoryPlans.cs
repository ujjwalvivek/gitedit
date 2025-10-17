using System.Globalization;

namespace GitEdit.Core;

/// <summary>
/// Describes the current commit selection in the order shown by the read model.
/// The visible order is not treated as a Git identity; commit IDs remain the targets.
/// </summary>
public sealed record CommitSelection(
    IReadOnlyList<CommitSnapshot> Commits,
    int FirstIndex,
    int LastIndex,
    bool IsContiguous,
    CommitSnapshot? CommitBelow,
    string? UnavailableReason)
{
    public bool HasSelection => Commits.Count > 0;

    public bool CanSquash =>
        HasSelection &&
        IsContiguous &&
        CommitBelow is not null;

    public bool CanFixup => CanSquash;

    public IReadOnlyList<string> CommitIds =>
        Commits.Select(commit => commit.Id).ToArray();

    public string DisplaySummary
    {
        get
        {
            if (!HasSelection)
            {
                return "No commit selected";
            }

            var shape = IsContiguous ? "contiguous range" : "non-contiguous selection";
            return $"{Commits.Count} commit{(Commits.Count == 1 ? string.Empty : "s")} selected · {shape}";
        }
    }
}

public static class CommitSelectionRules
{
    public static CommitSelection Analyze(
        IReadOnlyList<CommitSnapshot> visibleCommits,
        IEnumerable<CommitSnapshot> selectedCommits)
    {
        var selectedIds = selectedCommits
            .Select(commit => commit.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (selectedIds.Length == 0)
        {
            return new CommitSelection(
                Array.Empty<CommitSnapshot>(),
                -1,
                -1,
                false,
                null,
                "Select at least one commit.");
        }

        var indexById = visibleCommits
            .Select((commit, index) => (commit.Id, index))
            .ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);

        var missingId = selectedIds.FirstOrDefault(id => !indexById.ContainsKey(id));
        if (missingId is not null)
        {
            return new CommitSelection(
                Array.Empty<CommitSnapshot>(),
                -1,
                -1,
                false,
                null,
                $"The selected commit {Shorten(missingId)} is no longer in the loaded history.");
        }

        var selectedIndexes = selectedIds
            .Select(id => indexById[id])
            .OrderBy(index => index)
            .ToArray();
        var firstIndex = selectedIndexes[0];
        var lastIndex = selectedIndexes[^1];
        var isContiguous = lastIndex - firstIndex + 1 == selectedIndexes.Length;
        var commits = visibleCommits
            .Skip(firstIndex)
            .Take(lastIndex - firstIndex + 1)
            .Where(commit => selectedIds.Contains(commit.Id, StringComparer.Ordinal))
            .ToArray();
        var commitBelow = lastIndex + 1 < visibleCommits.Count
            ? visibleCommits[lastIndex + 1]
            : null;

        var unavailableReason = !isContiguous
            ? "Squash requires a contiguous range in the loaded history."
            : commitBelow is null
                ? "Squash needs an older target commit below the selected range."
                : null;

        return new CommitSelection(
            commits,
            firstIndex,
            lastIndex,
            isContiguous,
            commitBelow,
            unavailableReason);
    }

    private static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}

public sealed record CommitMetadataDraft(
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string CommitterName,
    string CommitterEmail,
    DateTimeOffset CommitterDate)
{
    public string DisplaySummary =>
        $"author {AuthorName} <{AuthorEmail}> at {CommitEditRules.FormatDate(AuthorDate)}; " +
        $"committer {CommitterName} <{CommitterEmail}> at {CommitEditRules.FormatDate(CommitterDate)}";
}

public static class CommitEditRules
{
    public const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz";

    public static string FormatDate(DateTimeOffset value) =>
        value.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static bool TryParseDate(string? value, out DateTimeOffset result) =>
        DateTimeOffset.TryParseExact(
            value?.Trim(),
            DateFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out result);

    public static string? ValidateMessage(string subject, string body)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return "A commit subject is required.";
        }

        if (subject.Contains('\r') || subject.Contains('\n'))
        {
            return "The commit subject must stay on one line.";
        }

        if (subject.Contains('\0') || body.Contains('\0'))
        {
            return "Commit messages cannot contain a NUL character.";
        }

        return null;
    }

    public static string? ValidateMetadata(CommitMetadataDraft metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata.AuthorName) ||
            string.IsNullOrWhiteSpace(metadata.AuthorEmail))
        {
            return "Author name and email are required.";
        }

        if (string.IsNullOrWhiteSpace(metadata.CommitterName) ||
            string.IsNullOrWhiteSpace(metadata.CommitterEmail))
        {
            return "Committer name and email are required.";
        }

        if (ContainsLineBreakOrNul(metadata.AuthorName) ||
            ContainsLineBreakOrNul(metadata.AuthorEmail) ||
            ContainsLineBreakOrNul(metadata.CommitterName) ||
            ContainsLineBreakOrNul(metadata.CommitterEmail))
        {
            return "Identity fields cannot contain line breaks or NUL characters.";
        }

        return null;
    }

    private static bool ContainsLineBreakOrNul(string value) =>
        value.Contains('\r') || value.Contains('\n') || value.Contains('\0');
}

/// <summary>
/// A user-level history operation drafted from a selection. Execution remains a separate executor boundary.
/// </summary>
public abstract record HistoryPlan
{
    public abstract string Operation { get; }

    public abstract string DisplaySummary { get; }

    protected static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}

public sealed record EditCommitPlan(
    string CommitId,
    string Subject,
    string Body,
    CommitMetadataDraft Metadata) : HistoryPlan
{
    public override string Operation => "Edit commit";

    public override string DisplaySummary =>
        $"Draft plan · edit commit {Shorten(CommitId)} · subject: {Subject} · " +
        $"body: {(string.IsNullOrEmpty(Body) ? "empty" : $"{Body.Length} characters")} · {Metadata.DisplaySummary} · " +
        "supported for clean linear local apply.";
}

public sealed record SquashRangePlan(
    IReadOnlyList<string> CommitIds,
    string TargetCommitId,
    string Subject,
    string Body,
    CommitMetadataDraft Metadata) : HistoryPlan
{
    public override string Operation => "Squash selected range";

    public override string DisplaySummary =>
        $"Draft plan · squash {CommitIds.Count} selected commit{(CommitIds.Count == 1 ? string.Empty : "s")} into {Shorten(TargetCommitId)} · final subject: {Subject} · {Metadata.DisplaySummary}.";
}

public sealed record FixupRangePlan(
    IReadOnlyList<string> CommitIds,
    string TargetCommitId) : HistoryPlan
{
    public override string Operation => "Fixup selected range";

    public override string DisplaySummary =>
        $"Draft plan · fixup {CommitIds.Count} selected commit{(CommitIds.Count == 1 ? string.Empty : "s")} into {Shorten(TargetCommitId)} · keep the target message and metadata.";
}

public static class CommitMessageComposer
{
    public static string Compose(IEnumerable<CommitSnapshot> commits)
    {
        var messages = commits
            .Select(commit => commit.Message.Trim())
            .Where(message => !string.IsNullOrWhiteSpace(message));
        return string.Join("\n\n", messages);
    }

    public static (string Subject, string Body) SplitForEditor(string message)
    {
        var normalized = message.Replace("\r\n", "\n").TrimEnd('\n');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return (string.Empty, string.Empty);
        }

        var separator = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator >= 0)
        {
            return (
                normalized[..separator].TrimEnd(),
                normalized[(separator + 2)..].TrimStart('\n'));
        }

        var lineBreak = normalized.IndexOf('\n');
        return lineBreak < 0
            ? (normalized, string.Empty)
            : (normalized[..lineBreak].TrimEnd(), normalized[(lineBreak + 1)..].TrimStart('\n'));
    }
}
