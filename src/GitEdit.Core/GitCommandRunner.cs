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
        return await RunAsync(
            workingDirectory,
            arguments,
            standardInput: null,
            environment: null,
            cancellationToken);
    }

    public async Task<GitCommandResult> RunAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        string? standardInput,
        IReadOnlyDictionary<string, string>? environment,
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
                RedirectStandardInput = standardInput is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                process.StartInfo.Environment[pair.Key] = pair.Value;
            }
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
            if (standardInput is not null)
            {
                await process.StandardInput.WriteAsync(
                    standardInput.AsMemory(),
                    cancellationToken);
                await process.StandardInput.FlushAsync(cancellationToken);
                process.StandardInput.Close();
            }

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
