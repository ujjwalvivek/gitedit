namespace GitEdit.Core;

public sealed record EditCommitPreview(
    string CurrentSubject,
    string CurrentBody,
    string DraftSubject,
    string DraftBody,
    CommitMetadataDraft CurrentMetadata,
    CommitMetadataDraft DraftMetadata)
{
    public bool MessageChanged =>
        !string.Equals(CurrentSubject, DraftSubject, StringComparison.Ordinal) ||
        !string.Equals(CurrentBody, DraftBody, StringComparison.Ordinal);

    public bool MetadataChanged =>
        !string.Equals(CurrentMetadata.AuthorName, DraftMetadata.AuthorName, StringComparison.Ordinal) ||
        !string.Equals(CurrentMetadata.AuthorEmail, DraftMetadata.AuthorEmail, StringComparison.Ordinal) ||
        !string.Equals(CommitEditRules.FormatDate(CurrentMetadata.AuthorDate), CommitEditRules.FormatDate(DraftMetadata.AuthorDate), StringComparison.Ordinal) ||
        !string.Equals(CurrentMetadata.CommitterName, DraftMetadata.CommitterName, StringComparison.Ordinal) ||
        !string.Equals(CurrentMetadata.CommitterEmail, DraftMetadata.CommitterEmail, StringComparison.Ordinal) ||
        !string.Equals(CommitEditRules.FormatDate(CurrentMetadata.CommitterDate), CommitEditRules.FormatDate(DraftMetadata.CommitterDate), StringComparison.Ordinal);

    public bool HasChanges => MessageChanged || MetadataChanged;
}

public sealed record RewritePreview(
    string Operation,
    string TargetCommitId,
    string? BaseCommitId,
    IReadOnlyList<string> SelectedCommitIds,
    IReadOnlyList<CommitSnapshot> RewriteCommits,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings)
{
    public EditCommitPreview? Edit { get; init; }

    public bool CanProceed => Blockers.Count == 0;

    public string TargetShortId => Shorten(TargetCommitId);

    public string BaseShortId =>
        string.IsNullOrWhiteSpace(BaseCommitId) ? "(root)" : Shorten(BaseCommitId);

    public string HeadShortId =>
        RewriteCommits.Count == 0 ? "(unknown)" : Shorten(RewriteCommits[^1].Id);

    public string DisplayStatus =>
        CanProceed
            ? "Preview is structurally valid for supported local linear apply."
            : $"Preview blocked: {Blockers[0]}";

    public string DisplayRange =>
        $"{TargetShortId} → {HeadShortId} · {RewriteCommits.Count} commit{(RewriteCommits.Count == 1 ? string.Empty : "s")} in the current HEAD path";

    private static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}

public static class RewritePreviewBuilder
{
    public static RewritePreview Build(
        RepositorySnapshot snapshot,
        HistoryPlan plan)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        var commitsById = snapshot.Commits
            .ToDictionary(commit => commit.Id, StringComparer.Ordinal);
        var (targetId, selectedIds) = GetTargets(plan);

        if (snapshot.RepositoryKind == "Bare repository")
        {
            blockers.Add("A bare repository has no work tree for the initial rewrite workflow.");
        }

        if (snapshot.IsDirty)
        {
            blockers.Add("The working tree has changes; commit rewriting requires a clean work tree.");
        }

        if (string.IsNullOrWhiteSpace(snapshot.HeadCommitId))
        {
            blockers.Add("The repository has no committed HEAD.");
        }

        if (!commitsById.ContainsKey(targetId))
        {
            blockers.Add($"Target commit {Shorten(targetId)} is not in the loaded history.");
        }

        var selectedCommits = new List<CommitSnapshot>();
        foreach (var selectedId in selectedIds)
        {
            if (!commitsById.TryGetValue(selectedId, out var selectedCommit))
            {
                blockers.Add($"Selected commit {Shorten(selectedId)} is not in the loaded history.");
                continue;
            }

            selectedCommits.Add(selectedCommit);
        }

        if (blockers.Count > 0 && string.IsNullOrWhiteSpace(snapshot.HeadCommitId))
        {
            return CreateBlockedPreview(
                plan,
                targetId,
                selectedIds,
                blockers,
                warnings);
        }

        if (!commitsById.TryGetValue(targetId, out var targetCommit) ||
            !commitsById.ContainsKey(snapshot.HeadCommitId))
        {
            blockers.Add("The target or current HEAD cannot be resolved from the loaded commit graph.");
            return CreateBlockedPreview(
                plan,
                targetId,
                selectedIds,
                blockers,
                warnings);
        }

        var path = BuildFirstParentPath(
            commitsById,
            snapshot.HeadCommitId,
            targetId);

        if (path is null)
        {
            blockers.Add("The target is not on the current HEAD first-parent path.");
        }

        var rewriteCommits = path ?? Array.Empty<CommitSnapshot>();
        if (rewriteCommits.Any(commit => commit.ParentIds.Count > 1))
        {
            blockers.Add("The current rewrite preview does not yet support merge commits.");
        }

        if (plan is SquashRangePlan squashPlan)
        {
            ValidateSquashRange(
                squashPlan,
                rewriteCommits,
                selectedCommits,
                blockers);
        }
        else if (plan is FixupRangePlan fixupPlan)
        {
            ValidateFoldRange(
                fixupPlan.CommitIds,
                fixupPlan.TargetCommitId,
                rewriteCommits,
                selectedCommits,
                blockers,
                "fixup");
        }
        if (snapshot.HistoryIsTruncated)
        {
            warnings.Add("The initial history window is truncated outside or below this path; local apply still re-checks the current tip and work tree before mutation.");
        }

        if (snapshot.HeadState == "Detached HEAD")
        {
            warnings.Add("HEAD is detached; local apply updates detached HEAD directly and does not move a branch.");
        }

        var namedRefs = rewriteCommits
            .SelectMany(commit => commit.RefNames)
            .Where(name =>
                !string.Equals(name, "HEAD", StringComparison.Ordinal) &&
                !string.Equals(name, snapshot.BranchName, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (namedRefs.Length > 0)
        {
            warnings.Add($"Other named refs point into the rewrite path: {string.Join(", ", namedRefs)}.");
        }

        var baseCommitId = targetCommit.ParentIds.Count == 1
            ? targetCommit.ParentIds[0]
            : null;

        var preview = new RewritePreview(
            plan.Operation,
            targetId,
            baseCommitId,
            selectedIds,
            rewriteCommits,
            blockers,
            warnings);
        if (plan is EditCommitPlan editPlan)
        {
            preview = preview with
            {
                Edit = new EditCommitPreview(
                    targetCommit.Subject,
                    targetCommit.Body,
                    editPlan.Subject,
                    editPlan.Body,
                    new CommitMetadataDraft(
                        targetCommit.AuthorName,
                        targetCommit.AuthorEmail,
                        targetCommit.AuthorDate,
                        targetCommit.CommitterName,
                        targetCommit.CommitterEmail,
                        targetCommit.CommitterDate),
                    editPlan.Metadata)
            };
        }
        else if (plan is SquashRangePlan squashPayload)
        {
            preview = preview with
            {
                Edit = new EditCommitPreview(
                    targetCommit.Subject,
                    targetCommit.Body,
                    squashPayload.Subject,
                    squashPayload.Body,
                    new CommitMetadataDraft(
                        targetCommit.AuthorName,
                        targetCommit.AuthorEmail,
                        targetCommit.AuthorDate,
                        targetCommit.CommitterName,
                        targetCommit.CommitterEmail,
                        targetCommit.CommitterDate),
                    squashPayload.Metadata)
            };
        }

        return preview;
    }

    private static (string TargetId, IReadOnlyList<string> SelectedIds) GetTargets(
        HistoryPlan plan) =>
        plan switch
        {
            EditCommitPlan edit => (edit.CommitId, [edit.CommitId]),
            SquashRangePlan squash => (squash.TargetCommitId, squash.CommitIds),
            FixupRangePlan fixup => (fixup.TargetCommitId, fixup.CommitIds),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unknown history plan.")
        };

    private static IReadOnlyList<CommitSnapshot>? BuildFirstParentPath(
        IReadOnlyDictionary<string, CommitSnapshot> commitsById,
        string headId,
        string targetId)
    {
        var newestToOldest = new List<CommitSnapshot>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = headId;

        while (visited.Add(currentId) &&
               commitsById.TryGetValue(currentId, out var current))
        {
            newestToOldest.Add(current);
            if (string.Equals(current.Id, targetId, StringComparison.Ordinal))
            {
                newestToOldest.Reverse();
                return newestToOldest;
            }

            if (current.ParentIds.Count == 0)
            {
                break;
            }

            currentId = current.ParentIds[0];
        }

        return null;
    }

    private static void ValidateSquashRange(
        SquashRangePlan plan,
        IReadOnlyList<CommitSnapshot> rewriteCommits,
        IReadOnlyList<CommitSnapshot> selectedCommits,
        ICollection<string> blockers)
    {
        ValidateFoldRange(
            plan.CommitIds,
            plan.TargetCommitId,
            rewriteCommits,
            selectedCommits,
            blockers,
            "squash");
    }

    private static void ValidateFoldRange(
        IReadOnlyList<string> selectedIds,
        string targetId,
        IReadOnlyList<CommitSnapshot> rewriteCommits,
        IReadOnlyList<CommitSnapshot> selectedCommits,
        ICollection<string> blockers,
        string operation)
    {
        if (selectedIds.Count == 0)
        {
            blockers.Add($"The {operation} range is empty.");
            return;
        }

        if (rewriteCommits.Count == 0)
        {
            return;
        }

        var rewriteIds = rewriteCommits
            .Select(commit => commit.Id)
            .ToArray();
        var expectedSelectedIds = rewriteIds
            .Skip(1)
            .Take(selectedIds.Count)
            .ToHashSet(StringComparer.Ordinal);
        var actualSelectedIds = selectedIds.ToHashSet(StringComparer.Ordinal);

        if (selectedCommits.Count != selectedIds.Count ||
            expectedSelectedIds.Count != actualSelectedIds.Count ||
            !expectedSelectedIds.SetEquals(actualSelectedIds))
        {
            blockers.Add($"The selected commits are not the contiguous first-parent range immediately above the {operation} target.");
        }

        if (rewriteCommits[0].Id != targetId)
        {
            blockers.Add($"The {operation} target is not the older commit immediately below the selected range.");
        }
    }

    private static RewritePreview CreateBlockedPreview(
        HistoryPlan plan,
        string targetId,
        IReadOnlyList<string> selectedIds,
        IReadOnlyList<string> blockers,
        IReadOnlyList<string> warnings) =>
        new(
            plan.Operation,
            targetId,
            null,
            selectedIds,
            Array.Empty<CommitSnapshot>(),
            blockers,
            warnings);

    private static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}
