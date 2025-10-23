namespace GitEdit.Core;

public sealed record GitPushResult(
    bool Succeeded,
    string Summary,
    string? UpstreamName);

public sealed class GitRemotePublisher
{
    private readonly GitCommandRunner _runner;

    public GitRemotePublisher(GitCommandRunner? runner = null)
    {
        _runner = runner ?? new GitCommandRunner();
    }

    public async Task<GitPushResult> PushWithLeaseAsync(
        RepositorySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        if (snapshot.HeadState != "Branch" || string.IsNullOrWhiteSpace(snapshot.BranchName))
        {
            return Failure("Force push requires a checked-out local branch.");
        }

        if (string.IsNullOrWhiteSpace(snapshot.UpstreamName))
        {
            return Failure("The current branch has no configured upstream.");
        }

        var currentBranch = await _runner.RunAsync(
            snapshot.RootPath,
            ["symbolic-ref", "--quiet", "--short", "HEAD"],
            cancellationToken);
        if (!currentBranch.Succeeded ||
            !string.Equals(currentBranch.StandardOutput.Trim(), snapshot.BranchName, StringComparison.Ordinal))
        {
            return Failure("The checked-out branch changed. Refresh before force-pushing.", snapshot.UpstreamName);
        }

        var separator = snapshot.UpstreamName.IndexOf('/');
        if (separator <= 0 || separator == snapshot.UpstreamName.Length - 1)
        {
            return Failure($"The configured upstream '{snapshot.UpstreamName}' is not a valid remote branch.", snapshot.UpstreamName);
        }

        var remoteName = snapshot.UpstreamName[..separator];
        var remoteBranch = snapshot.UpstreamName[(separator + 1)..];

        var push = await _runner.RunAsync(
            snapshot.RootPath,
            ["push", "--force-with-lease", remoteName, $"HEAD:refs/heads/{remoteBranch}"],
            cancellationToken);
        if (!push.Succeeded)
        {
            return Failure(FormatFailure("Force push with lease failed.", push), snapshot.UpstreamName);
        }

        var output = string.Join(
            Environment.NewLine,
            new[] { push.StandardOutput.Trim(), push.StandardError.Trim() }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
        var summary = string.IsNullOrWhiteSpace(output)
            ? $"Force-pushed {snapshot.BranchName} with lease to {snapshot.UpstreamName}."
            : output;
        return new GitPushResult(true, summary, snapshot.UpstreamName);
    }

    private static GitPushResult Failure(string summary, string? upstreamName = null) =>
        new(false, summary, upstreamName);

    private static string FormatFailure(string prefix, GitCommandResult result)
    {
        var detail = result.StandardError.Trim();
        return string.IsNullOrWhiteSpace(detail)
            ? $"{prefix} (exit code {result.ExitCode})."
            : $"{prefix} {detail}";
    }
}
