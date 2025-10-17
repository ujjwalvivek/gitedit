using System.Globalization;

namespace GitEdit.Core;

public sealed record RewriteExecutionResult(
    bool Succeeded,
    string Summary,
    string? RecoveryRefName,
    string? OldHeadId,
    string? NewHeadId,
    IReadOnlyDictionary<string, string> RewrittenCommitIds)
{
    public static RewriteExecutionResult Failure(
        string summary,
        string? recoveryRefName = null,
        string? oldHeadId = null,
        IReadOnlyDictionary<string, string>? rewrittenCommitIds = null) =>
        new(
            false,
            summary,
            recoveryRefName,
            oldHeadId,
            null,
            rewrittenCommitIds ?? new Dictionary<string, string>(StringComparer.Ordinal));
}

public sealed class GitRewriteExecutor
{
    private readonly GitCommandRunner _runner;

    public GitRewriteExecutor(GitCommandRunner? runner = null)
    {
        _runner = runner ?? new GitCommandRunner();
    }

    public async Task<RewriteExecutionResult> ApplyAsync(
        RepositorySnapshot snapshot,
        HistoryPlan plan,
        RewritePreview preview,
        CancellationToken cancellationToken = default)
    {
        if (!preview.CanProceed)
        {
            return RewriteExecutionResult.Failure(
                $"The rewrite is blocked: {preview.Blockers[0]}",
                oldHeadId: snapshot.HeadCommitId);
        }

        if (plan is not EditCommitPlan &&
            plan is not SquashRangePlan &&
            plan is not FixupRangePlan)
        {
            return RewriteExecutionResult.Failure(
                "This operation is currently unsupported by the local executor.",
                oldHeadId: snapshot.HeadCommitId);
        }

        var currentHead = await _runner.RunAsync(
            snapshot.RootPath,
            ["rev-parse", "--verify", "HEAD^{commit}"],
            cancellationToken);
        if (!currentHead.Succeeded)
        {
            return RewriteExecutionResult.Failure(
                FormatFailure("Could not verify the current HEAD before applying.", currentHead),
                oldHeadId: snapshot.HeadCommitId);
        }

        var currentHeadId = currentHead.StandardOutput.Trim();
        if (!string.Equals(currentHeadId, snapshot.HeadCommitId, StringComparison.Ordinal))
        {
            return RewriteExecutionResult.Failure(
                "The repository changed after the preview. Refresh and preview the plan again.",
                oldHeadId: snapshot.HeadCommitId);
        }

        var status = await _runner.RunAsync(
            snapshot.RootPath,
            ["status", "--porcelain=v1"],
            cancellationToken);
        if (!status.Succeeded)
        {
            return RewriteExecutionResult.Failure(
                FormatFailure("Could not verify the working tree before applying.", status),
                oldHeadId: snapshot.HeadCommitId);
        }

        if (!string.IsNullOrWhiteSpace(status.StandardOutput))
        {
            return RewriteExecutionResult.Failure(
                "The working tree is no longer clean. Refresh and preview the plan again.",
                oldHeadId: snapshot.HeadCommitId);
        }

        var recoveryRef = BuildRecoveryRef(snapshot.HeadCommitId);
        var recovery = await _runner.RunAsync(
            snapshot.RootPath,
            ["update-ref", recoveryRef, snapshot.HeadCommitId, ZeroObjectId],
            cancellationToken);
        if (!recovery.Succeeded)
        {
            return RewriteExecutionResult.Failure(
                FormatFailure("Could not create the local recovery ref.", recovery),
                oldHeadId: snapshot.HeadCommitId);
        }

        var rewrittenCommitIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var foldPlan = plan switch
        {
            SquashRangePlan squash => (IReadOnlyList<string>)squash.CommitIds,
            FixupRangePlan fixup => fixup.CommitIds,
            _ => null
        };
        var foldTargetId = plan switch
        {
            SquashRangePlan squash => squash.TargetCommitId,
            FixupRangePlan fixup => fixup.TargetCommitId,
            _ => null
        };
        var foldIds = foldPlan?.ToHashSet(StringComparer.Ordinal);
        var foldFinalCommit = foldIds is null
            ? null
            : preview.RewriteCommits.LastOrDefault(commit => foldIds.Contains(commit.Id));

        if (foldIds is not null && foldFinalCommit is null)
        {
            return RewriteExecutionResult.Failure(
                $"The {plan.Operation.ToLowerInvariant()} range could not resolve its final selected tree. Recovery was not created.",
                oldHeadId: snapshot.HeadCommitId);
        }

        string? previousNewId = null;
        foreach (var commit in preview.RewriteCommits)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (foldIds is not null &&
                foldIds.Contains(commit.Id) &&
                !string.Equals(commit.Id, foldTargetId, StringComparison.Ordinal))
            {
                continue;
            }

            var treeId = foldTargetId is not null && string.Equals(commit.Id, foldTargetId, StringComparison.Ordinal)
                ? foldFinalCommit!.TreeId
                : commit.TreeId;
            var arguments = new List<string> { "commit-tree", treeId };

            if (previousNewId is not null)
            {
                arguments.Add("-p");
                arguments.Add(previousNewId);
            }
            else if (!string.IsNullOrWhiteSpace(preview.BaseCommitId))
            {
                arguments.Add("-p");
                arguments.Add(preview.BaseCommitId);
            }

            var metadata = GetMetadata(commit, plan);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GIT_AUTHOR_NAME"] = metadata.AuthorName,
                ["GIT_AUTHOR_EMAIL"] = metadata.AuthorEmail,
                ["GIT_AUTHOR_DATE"] = CommitEditRules.FormatDate(metadata.AuthorDate),
                ["GIT_COMMITTER_NAME"] = metadata.CommitterName,
                ["GIT_COMMITTER_EMAIL"] = metadata.CommitterEmail,
                ["GIT_COMMITTER_DATE"] = CommitEditRules.FormatDate(metadata.CommitterDate)
            };
            var message = GetMessage(commit, plan);

            var created = await _runner.RunAsync(
                snapshot.RootPath,
                arguments,
                message,
                environment,
                cancellationToken);
            if (!created.Succeeded)
            {
                return RewriteExecutionResult.Failure(
                    FormatFailure(
                        $"Git could not rebuild commit {Shorten(commit.Id)}.",
                        created) +
                    $" Recovery ref: {recoveryRef}.",
                    recoveryRef,
                    snapshot.HeadCommitId,
                    rewrittenCommitIds);
            }

            var newId = created.StandardOutput.Trim();
            if (newId.Length < 40)
            {
                return RewriteExecutionResult.Failure(
                    $"Git returned an invalid commit ID while rebuilding {Shorten(commit.Id)}. Recovery ref: {recoveryRef}.",
                    recoveryRef,
                    snapshot.HeadCommitId,
                    rewrittenCommitIds);
            }

            if (foldIds is not null &&
                string.Equals(commit.Id, foldTargetId, StringComparison.Ordinal))
            {
                rewrittenCommitIds[commit.Id] = newId;
                foreach (var selectedId in foldPlan!)
                {
                    rewrittenCommitIds[selectedId] = newId;
                }
            }
            else
            {
                rewrittenCommitIds[commit.Id] = newId;
            }
            previousNewId = newId;
        }

        if (previousNewId is null)
        {
            return RewriteExecutionResult.Failure(
                $"The preview contained no commits to rewrite. Recovery ref: {recoveryRef}.",
                recoveryRef,
                snapshot.HeadCommitId,
                rewrittenCommitIds);
        }

        var headRef = await ResolveHeadRefAsync(snapshot.RootPath, cancellationToken);
        var update = await _runner.RunAsync(
            snapshot.RootPath,
            ["update-ref", headRef, previousNewId, snapshot.HeadCommitId],
            cancellationToken);
        if (!update.Succeeded)
        {
            return RewriteExecutionResult.Failure(
                FormatFailure(
                    $"Git rebuilt the commits but could not update {headRef}.",
                    update) +
                $" Recovery ref: {recoveryRef}.",
                recoveryRef,
                snapshot.HeadCommitId,
                rewrittenCommitIds);
        }

        return new RewriteExecutionResult(
            true,
            $"Applied {plan.Operation}. {rewrittenCommitIds.Count} commit{(rewrittenCommitIds.Count == 1 ? string.Empty : "s")} rebuilt. Recovery ref: {recoveryRef}.",
            recoveryRef,
            snapshot.HeadCommitId,
            previousNewId,
            rewrittenCommitIds);
    }

    private async Task<string> ResolveHeadRefAsync(
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var symbolicHead = await _runner.RunAsync(
            workingDirectory,
            ["symbolic-ref", "--quiet", "HEAD"],
            cancellationToken);

        return symbolicHead.Succeeded &&
               !string.IsNullOrWhiteSpace(symbolicHead.StandardOutput)
            ? symbolicHead.StandardOutput.Trim()
            : "HEAD";
    }

    private static CommitMetadataDraft GetMetadata(
        CommitSnapshot commit,
        HistoryPlan plan)
    {
        if (plan is EditCommitPlan editPlan &&
            string.Equals(commit.Id, editPlan.CommitId, StringComparison.Ordinal))
        {
            return editPlan.Metadata;
        }

        if (plan is SquashRangePlan squashPlan &&
            string.Equals(commit.Id, squashPlan.TargetCommitId, StringComparison.Ordinal))
        {
            return squashPlan.Metadata;
        }

        return new CommitMetadataDraft(
            commit.AuthorName,
            commit.AuthorEmail,
            commit.AuthorDate,
            commit.CommitterName,
            commit.CommitterEmail,
            commit.CommitterDate);
    }

    private static string GetMessage(
        CommitSnapshot commit,
        HistoryPlan plan)
    {
        if (plan is EditCommitPlan editPlan &&
            string.Equals(commit.Id, editPlan.CommitId, StringComparison.Ordinal))
        {
            return string.IsNullOrEmpty(editPlan.Body)
                ? editPlan.Subject
                : $"{editPlan.Subject}\n\n{editPlan.Body}";
        }

        if (plan is SquashRangePlan squashPlan &&
            string.Equals(commit.Id, squashPlan.TargetCommitId, StringComparison.Ordinal))
        {
            return string.IsNullOrEmpty(squashPlan.Body)
                ? squashPlan.Subject
                : $"{squashPlan.Subject}\n\n{squashPlan.Body}";
        }

        return commit.Message;
    }

    private static string BuildRecoveryRef(string headId)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMdd'T'HHmmssfff'Z'",
            CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N")[..8];
        return $"refs/git-edit/recovery/{timestamp}-{Shorten(headId)}-{nonce}";
    }

    private static string ZeroObjectId => new('0', 40);

    private static string FormatFailure(string prefix, GitCommandResult result)
    {
        var detail = result.StandardError.Trim();
        return string.IsNullOrWhiteSpace(detail)
            ? $"{prefix} (exit code {result.ExitCode})."
            : $"{prefix} {detail}";
    }

    private static string Shorten(string id) =>
        id.Length <= 12 ? id : id[..12];
}
