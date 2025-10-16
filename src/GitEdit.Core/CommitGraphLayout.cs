namespace GitEdit.Core;

public sealed record GraphParentConnection(int FromColumn, int ToColumn);

public sealed record CommitGraphLayout(
    int NodeColumn,
    IReadOnlyList<int> ActiveColumns,
    IReadOnlyList<GraphParentConnection> ParentConnections,
    bool IsMerge)
{
    public int LaneCount => Math.Max(1, ActiveColumns.Count);
}

/// <summary>
/// Calculates the lane state for a newest-to-oldest commit list. The list
/// must be topologically ordered so parent lanes remain below their children.
/// </summary>
public static class CommitGraphLayoutBuilder
{
    public static IReadOnlyDictionary<string, CommitGraphLayout> Build(
        IReadOnlyList<CommitSnapshot> commits)
    {
        var activeCommitIds = new List<string>();
        var layouts = new Dictionary<string, CommitGraphLayout>(StringComparer.Ordinal);

        foreach (var commit in commits)
        {
            var nodeColumn = activeCommitIds.IndexOf(commit.Id);
            if (nodeColumn < 0)
            {
                nodeColumn = 0;
                activeCommitIds.Insert(0, commit.Id);
            }

            var activeBefore = activeCommitIds.ToArray();
            var activeAfter = new List<string>(activeCommitIds);
            activeAfter.RemoveAt(nodeColumn);

            var parentConnections = new List<GraphParentConnection>();
            var insertAt = Math.Min(nodeColumn, activeAfter.Count);
            foreach (var parentId in commit.ParentIds)
            {
                var existingColumn = activeAfter.IndexOf(parentId);
                if (existingColumn >= 0)
                {
                    parentConnections.Add(new GraphParentConnection(nodeColumn, existingColumn));
                    continue;
                }

                activeAfter.Insert(insertAt, parentId);
                parentConnections.Add(new GraphParentConnection(nodeColumn, insertAt));
                insertAt++;
            }

            layouts[commit.Id] = new CommitGraphLayout(
                nodeColumn,
                Enumerable.Range(0, activeBefore.Length).ToArray(),
                parentConnections,
                commit.IsMerge);
            activeCommitIds = activeAfter;
        }

        return layouts;
    }
}
