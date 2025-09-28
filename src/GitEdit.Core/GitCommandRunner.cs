using System.ComponentModel;
using System.Diagnostics;

namespace GitEdit.Core;

public sealed class GitCommandRunner
{
    private readonly string _gitExecutable;

    public GitCommandRunner(string gitExecutable = "git")
    {
        _gitExecutable = gitExecutable;
    }

    public async Task<GitCommandResult> RunAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(workingDirectory))
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                $"Working directory does not exist: {workingDirectory}");
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _gitExecutable,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        try
        {
            if (!process.Start())
            {
                return new GitCommandResult(-1, string.Empty, "Git process could not be started.");
            }
        }
        catch (Win32Exception exception)
        {
            return new GitCommandResult(
                -1,
                string.Empty,
                $"Git CLI could not be started. Is 'git' available on PATH? {exception.Message}");
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            TryKill(process);
            throw;
        }

        return new GitCommandResult(
            process.ExitCode,
            await standardOutputTask,
            await standardErrorTask);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process may have exited between the check and Kill.
        }
    }
}

