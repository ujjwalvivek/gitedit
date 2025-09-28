namespace GitEdit.Core;

public sealed record RepositorySnapshot(
    string RootPath,
    string BranchName,
    string HeadCommit,
    string GitVersion,
    bool IsDirty,
    int ChangedEntryCount);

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

        var root = await _runner.RunAsync(
            fullPath,
            ["rev-parse", "--show-toplevel"],
            cancellationToken);

        if (!root.Succeeded)
        {
            return RepositoryOpenResult.Failure(
                FormatGitFailure("The selected folder is not a Git work tree.", root));
        }

        var rootPath = root.StandardOutput.Trim();
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return RepositoryOpenResult.Failure("Git returned an empty work-tree root.");
        }

        var branch = await _runner.RunAsync(
            rootPath,
            ["branch", "--show-current"],
            cancellationToken);

        var status = await _runner.RunAsync(
            rootPath,
            ["status", "--porcelain=v1"],
            cancellationToken);

        if (!status.Succeeded)
        {
            return RepositoryOpenResult.Failure(
                FormatGitFailure("Git could not read the working-tree status.", status));
        }

        var head = await _runner.RunAsync(
            rootPath,
            ["rev-parse", "--short", "HEAD"],
            cancellationToken);

        var changedEntries = status.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Length;

        var branchName = branch.Succeeded && !string.IsNullOrWhiteSpace(branch.StandardOutput)
            ? branch.StandardOutput.Trim()
            : "Detached or unborn HEAD";

        var headCommit = head.Succeeded && !string.IsNullOrWhiteSpace(head.StandardOutput)
            ? head.StandardOutput.Trim()
            : "(no commit yet)";

        var snapshot = new RepositorySnapshot(
            rootPath,
            branchName,
            headCommit,
            version.StandardOutput.Trim(),
            changedEntries > 0,
            changedEntries);

        return RepositoryOpenResult.Success(snapshot);
    }

    private static string FormatGitFailure(string prefix, GitCommandResult result)
    {
        var detail = result.StandardError.Trim();
        return string.IsNullOrWhiteSpace(detail)
            ? $"{prefix} (exit code {result.ExitCode})."
            : $"{prefix} {detail}";
    }
}

