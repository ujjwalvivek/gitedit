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

/// <summary>
/// A user-level history operation drafted from a selection. These plans are not executable yet.
/// </summary>
public abstract record HistoryPlan
{
    public abstract string Operation { get; }

    public abstract string DisplaySummary { get; }

    protected static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}

public sealed record RewordCommitPlan(string CommitId) : HistoryPlan
{
    public override string Operation => "Reword commit";

    public override string DisplaySummary =>
        $"Draft plan · reword commit {Shorten(CommitId)} · execution is not implemented yet.";
}

public sealed record EditCommitMetadataPlan(string CommitId) : HistoryPlan
{
    public override string Operation => "Edit commit metadata";

    public override string DisplaySummary =>
        $"Draft plan · edit metadata for {Shorten(CommitId)} · execution is not implemented yet.";
}

public sealed record SquashRangePlan(
    IReadOnlyList<string> CommitIds,
    string TargetCommitId) : HistoryPlan
{
    public override string Operation => "Squash selected range";

    public override string DisplaySummary =>
        $"Draft plan · squash {CommitIds.Count} selected commit{(CommitIds.Count == 1 ? string.Empty : "s")} into {Shorten(TargetCommitId)} · execution is not implemented yet.";
}
