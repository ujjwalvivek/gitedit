using System.Text.Json;

namespace GitEdit.Core;

/// <summary>
/// Persists a small, user-level list of recently opened repository folders.
/// It never writes inside a repository and silently degrades when the host
/// does not allow the application configuration directory to be written.
/// </summary>
public sealed class RecentRepositoryStore
{
    private const int MaximumEntries = 8;
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RecentRepositoryStore(string? filePath = null)
    {
        _filePath = filePath ?? GetDefaultFilePath();
    }

    public async Task<IReadOnlyList<string>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadEntriesAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return Array.Empty<string>();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RememberAsync(
        string repositoryPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(repositoryPath))
        {
            return;
        }

        var fullPath = Path.GetFullPath(repositoryPath);
        if (!Directory.Exists(fullPath))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var entries = (await ReadEntriesAsync(cancellationToken))
                .Where(path => !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            entries.Insert(0, fullPath);

            var trimmed = entries
                .Take(MaximumEntries)
                .ToArray();
            var json = JsonSerializer.Serialize(trimmed, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            var directory = Path.GetDirectoryName(_filePath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            Directory.CreateDirectory(directory);
            var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
                File.Move(temporaryPath, _filePath, overwrite: true);
            }
            finally
            {
                TryDelete(temporaryPath);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Recent-folder state is convenience state. A read-only profile
            // must never make opening a Git repository fail.
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<string>> ReadEntriesAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return Array.Empty<string>();
        }

        var json = await File.ReadAllTextAsync(_filePath, cancellationToken);
        var entries = JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
        return entries
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumEntries)
            .ToArray();
    }

    private static string GetDefaultFilePath()
    {
        var configRoot = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");

        if (string.IsNullOrWhiteSpace(configRoot))
        {
            configRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config");
        }

        return Path.Combine(configRoot, "GitEdit", "recent.json");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup only.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }
}
