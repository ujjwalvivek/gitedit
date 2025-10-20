namespace GitEdit.Core;

public sealed record RepositorySnapshot(
    string RootPath,
    string RepositoryKind,
    string BranchName,
    string UpstreamName,
    string HeadState,
    string HeadCommitId,
    string HeadCommit,
    string GitVersion,
    bool IsDirty,
    int ChangedEntryCount,
    IReadOnlyList<CommitSnapshot> Commits,
    IReadOnlyList<RepositoryRef> Refs,
    bool HistoryIsTruncated);

public sealed record RepositoryOpenResult(
    RepositorySnapshot? Snapshot,
    string? Error)
{
    public bool Succeeded => Snapshot is not null && Error is null;

    public static RepositoryOpenResult Success(RepositorySnapshot snapshot) =>
        new(snapshot, null);

    public static RepositoryOpenResult Failure(string error) =>
        new(null, error);
}

public sealed class GitRepository
{
    private const int HistoryLimit = 500;
    private readonly GitCommandRunner _runner;

    public GitRepository(GitCommandRunner? runner = null)
    {
        _runner = runner ?? new GitCommandRunner();
    }

    public async Task<RepositoryOpenResult> OpenAsync(
        string selectedPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return RepositoryOpenResult.Failure("No folder was selected.");
        }

        var fullPath = Path.GetFullPath(selectedPath);
        if (!Directory.Exists(fullPath))
        {
            return RepositoryOpenResult.Failure($"Folder does not exist: {fullPath}");
        }

        var version = await _runner.RunAsync(
            fullPath,
            ["--version"],
            cancellationToken);

        if (!version.Succeeded)
        {
            return RepositoryOpenResult.Failure(version.StandardError.Trim());
        }

        var bare = await _runner.RunAsync(
            fullPath,
            ["rev-parse", "--is-bare-repository"],
            cancellationToken);

        if (!bare.Succeeded)
        {
            return RepositoryOpenResult.Failure(
                FormatGitFailure("The selected folder is not a Git repository.", bare));
        }

        var isBare = string.Equals(
            bare.StandardOutput.Trim(),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var rootPath = fullPath;
        if (!isBare)
        {
            var root = await _runner.RunAsync(
                fullPath,
                ["rev-parse", "--show-toplevel"],
                cancellationToken);

            if (!root.Succeeded)
            {
                return RepositoryOpenResult.Failure(
                    FormatGitFailure("Git could not resolve the work-tree root.", root));
            }

            rootPath = root.StandardOutput.Trim();
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                return RepositoryOpenResult.Failure("Git returned an empty work-tree root.");
            }
        }

        var repositoryKind = await ResolveRepositoryKindAsync(
            fullPath,
            isBare,
            cancellationToken);

        var branch = await _runner.RunAsync(
            rootPath,
            ["symbolic-ref", "--quiet", "--short", "HEAD"],
            cancellationToken);

        var upstream = await _runner.RunAsync(
            rootPath,
            ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"],
            cancellationToken);
        var upstreamName = upstream.Succeeded
            ? upstream.StandardOutput.Trim()
            : string.Empty;

        var isDirty = false;
        var changedEntries = 0;
        if (!isBare)
        {
            var status = await _runner.RunAsync(
                rootPath,
                ["status", "--porcelain=v1"],
                cancellationToken);

            if (!status.Succeeded)
            {
                return RepositoryOpenResult.Failure(
                    FormatGitFailure("Git could not read the working-tree status.", status));
            }

            changedEntries = status.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Length;
            isDirty = changedEntries > 0;
        }

        var head = await _runner.RunAsync(
            rootPath,
            ["rev-parse", "--verify", "HEAD^{commit}"],
            cancellationToken);
        var headId = head.Succeeded ? head.StandardOutput.Trim() : string.Empty;

        var shortHead = await _runner.RunAsync(
            rootPath,
            ["rev-parse", "--short", "--verify", "HEAD^{commit}"],
            cancellationToken);

        var branchName = branch.Succeeded ? branch.StandardOutput.Trim() : string.Empty;
        var headState = !string.IsNullOrWhiteSpace(branchName)
            ? head.Succeeded ? "Branch" : "Unborn branch"
            : head.Succeeded ? "Detached HEAD" : "No HEAD";

        var displayBranch = !string.IsNullOrWhiteSpace(branchName)
            ? branchName
            : headState;
        var headCommit = shortHead.Succeeded && !string.IsNullOrWhiteSpace(shortHead.StandardOutput)
            ? shortHead.StandardOutput.Trim()
            : "(no commit yet)";

        var refsResult = await _runner.RunAsync(
            rootPath,
            [
                "for-each-ref",
                "--format=%(refname)\t%(refname:short)\t%(objectname)\t%(objecttype)\t%(*objectname)",
                "refs/heads",
                "refs/remotes",
                "refs/tags"
            ],
            cancellationToken);

        if (!refsResult.Succeeded)
        {
            return RepositoryOpenResult.Failure(
                FormatGitFailure("Git could not read repository refs.", refsResult));
        }

        IReadOnlyList<RepositoryRef> refs;
        try
        {
            refs = GitHistoryParser.ParseRefs(refsResult.StandardOutput);
        }
        catch (FormatException exception)
        {
            return RepositoryOpenResult.Failure(exception.Message);
        }

        var historyArguments = new List<string>
        {
            "log",
            "--topo-order",
            "--branches",
            "--remotes",
            "--tags",
            $"--max-count={HistoryLimit + 1}",
            "--date=iso-strict",
            "--pretty=format:%x1e%H%x00%P%x00%T%x00%an%x00%ae%x00%aI%x00%cn%x00%ce%x00%cI%x00%s%x00%b%x00%B%x00"
        };

        if (head.Succeeded)
        {
            historyArguments.Add("HEAD");
        }

        var historyResult = await _runner.RunAsync(
            rootPath,
            historyArguments,
            cancellationToken);

        if (!historyResult.Succeeded)
        {
            return RepositoryOpenResult.Failure(
                FormatGitFailure("Git could not read commit history.", historyResult));
        }

        IReadOnlyList<CommitSnapshot> commits;
        try
        {
            var refNamesByCommit = GitHistoryParser.BuildRefMap(refs, headId);
            commits = GitHistoryParser.ParseCommits(historyResult.StandardOutput, refNamesByCommit);
        }
        catch (FormatException exception)
        {
            return RepositoryOpenResult.Failure(exception.Message);
        }

        var historyIsTruncated = commits.Count > HistoryLimit;
        if (historyIsTruncated)
        {
            commits = commits.Take(HistoryLimit).ToArray();
        }

        var snapshot = new RepositorySnapshot(
            rootPath,
            repositoryKind,
            displayBranch,
            upstreamName,
            headState,
            headId,
            headCommit,
            version.StandardOutput.Trim(),
            isDirty,
            changedEntries,
            commits,
            refs,
            historyIsTruncated);

        return RepositoryOpenResult.Success(snapshot);
    }

    private async Task<string> ResolveRepositoryKindAsync(
        string workingDirectory,
        bool isBare,
        CancellationToken cancellationToken)
    {
        if (isBare)
        {
            return "Bare repository";
        }

        var gitDirectory = await _runner.RunAsync(
            workingDirectory,
            ["rev-parse", "--git-dir"],
            cancellationToken);
        var commonDirectory = await _runner.RunAsync(
            workingDirectory,
            ["rev-parse", "--git-common-dir"],
            cancellationToken);

        if (!gitDirectory.Succeeded || !commonDirectory.Succeeded)
        {
            return "Work tree";
        }

        var gitPath = NormalizePath(gitDirectory.StandardOutput, workingDirectory);
        var commonPath = NormalizePath(commonDirectory.StandardOutput, workingDirectory);
        return string.Equals(gitPath, commonPath, StringComparison.OrdinalIgnoreCase)
            ? "Work tree"
            : "Linked worktree";
    }

    private static string NormalizePath(string value, string workingDirectory)
    {
        var path = value.Trim();
        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(workingDirectory, path);
        }

        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string FormatGitFailure(string prefix, GitCommandResult result)
    {
        var detail = result.StandardError.Trim();
        return string.IsNullOrWhiteSpace(detail)
            ? $"{prefix} (exit code {result.ExitCode})."
            : $"{prefix} {detail}";
    }
}
