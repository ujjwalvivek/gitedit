using System.Globalization;

namespace GitEdit.Core;

public sealed record CommitSnapshot(
    string Id,
    string ShortId,
    IReadOnlyList<string> ParentIds,
    string TreeId,
    string Subject,
    string Body,
    string Message,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string CommitterName,
    string CommitterEmail,
    DateTimeOffset CommitterDate,
    IReadOnlyList<string> RefNames)
{
    public string DisplaySubject =>
        string.IsNullOrWhiteSpace(Subject) ? "(no subject)" : Subject;

    public string DisplayRefNames => string.Join("  ", RefNames);

    public string DisplayDate =>
        AuthorDate.ToLocalTime().ToString("dd MMM yyyy HH:mm");

    public string DisplayAuthorName => AuthorName;

    public bool IsMerge => ParentIds.Count > 1;

    public string DisplayAuthor =>
        $"{AuthorName} <{AuthorEmail}> · {AuthorDate.ToLocalTime():yyyy-MM-dd HH:mm zzz}";

    public string DisplayCommitter =>
        $"committed by {CommitterName} · {CommitterDate.ToLocalTime():yyyy-MM-dd HH:mm zzz}";

    public string DisplayParents => ParentIds.Count switch
    {
        0 => "root commit",
        1 => $"parent {Shorten(ParentIds[0])}",
        _ => $"{ParentIds.Count} parents · {string.Join(", ", ParentIds.Select(Shorten))}"
    };

    private static string Shorten(string id) =>
        id.Length <= 10 ? id : id[..10];
}

public sealed record RepositoryRef(
    string FullName,
    string ShortName,
    string TargetId,
    string Kind,
    bool IsRemote,
    bool IsAnnotatedTag);

internal static class GitHistoryParser
{
    private const int CommitFieldCount = 12;
    private const int RefFieldCount = 5;

    public static IReadOnlyList<CommitSnapshot> ParseCommits(
        string output,
        IReadOnlyDictionary<string, IReadOnlyList<string>> refNamesByCommit)
    {
        var commits = new List<CommitSnapshot>();
        var records = output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries);

        foreach (var record in records)
        {
            var fields = record.Split('\0');
            if (fields.Length < CommitFieldCount)
            {
                throw new FormatException(
                    $"Git log record contained {fields.Length} fields; expected at least {CommitFieldCount}.");
            }

            var id = fields[0].Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var parentIds = fields[1]
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();
            var treeId = fields[2].Trim();

            if (!DateTimeOffset.TryParse(
                    fields[5].Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var authorDate))
            {
                throw new FormatException($"Could not parse author date for commit {id}.");
            }

            if (!DateTimeOffset.TryParse(
                    fields[8].Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var committerDate))
            {
                throw new FormatException($"Could not parse committer date for commit {id}.");
            }

            var refNames = refNamesByCommit.TryGetValue(id, out var names)
                ? names
                : Array.Empty<string>();

            commits.Add(new CommitSnapshot(
                id,
                id.Length <= 12 ? id : id[..12],
                parentIds,
                treeId,
                fields[9].TrimEnd('\r', '\n'),
                fields[10].TrimEnd('\r', '\n'),
                fields[11].TrimEnd('\r', '\n'),
                fields[3],
                fields[4],
                authorDate,
                fields[6],
                fields[7],
                committerDate,
                refNames));
        }

        return commits;
    }

    public static IReadOnlyList<RepositoryRef> ParseRefs(string output)
    {
        var refs = new List<RepositoryRef>();
        var records = output.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var record in records)
        {
            var fields = record.Split('\t');
            if (fields.Length < RefFieldCount)
            {
                throw new FormatException(
                    $"Git ref record contained {fields.Length} fields; expected at least {RefFieldCount}.");
            }

            var fullName = fields[0].Trim();
            var shortName = fields[1].Trim();
            var objectId = fields[2].Trim();
            var objectType = fields[3].Trim();
            var peeledId = fields[4].Trim();
            var isAnnotatedTag = objectType == "tag" && !string.IsNullOrWhiteSpace(peeledId);

            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(objectId))
            {
                continue;
            }

            if (isAnnotatedTag)
            {
                objectId = peeledId;
            }

            var kind = fullName switch
            {
                _ when fullName.StartsWith("refs/heads/", StringComparison.Ordinal) => "Branch",
                _ when fullName.StartsWith("refs/remotes/", StringComparison.Ordinal) => "Remote",
                _ when fullName.StartsWith("refs/tags/", StringComparison.Ordinal) => "Tag",
                _ => "Ref"
            };

            refs.Add(new RepositoryRef(
                fullName,
                string.IsNullOrWhiteSpace(shortName) ? fullName : shortName,
                objectId,
                kind,
                kind == "Remote",
                isAnnotatedTag));
        }

        return refs;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildRefMap(
        IEnumerable<RepositoryRef> refs,
        string? headId)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var repositoryRef in refs)
        {
            Add(map, repositoryRef.TargetId, repositoryRef.ShortName);
        }

        if (!string.IsNullOrWhiteSpace(headId))
        {
            Add(map, headId, "HEAD");
        }

        return map.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value,
            StringComparer.Ordinal);
    }

    private static void Add(
        IDictionary<string, List<string>> map,
        string id,
        string name)
    {
        if (!map.TryGetValue(id, out var names))
        {
            names = new List<string>();
            map[id] = names;
        }

        if (!names.Contains(name, StringComparer.Ordinal))
        {
            names.Add(name);
        }
    }
}
