using GitEdit.Core;

await PhaseAbcChecks.RunAsync();

internal static class PhaseAbcChecks
{
    public static async Task RunAsync()
    {
        await CheckRecentRepositoryStoreAsync();
        CheckRepositoryOperationGate();
        await CheckMergeAndAnnotatedTagFixtureAsync();
        await CheckForcePushFixtureAsync();
        await CheckLinearSquashFixtureAsync();
        await CheckFixupFixtureAsync();
        Console.WriteLine("Phase A/B/C/E plus squash, fixup, and force-push checks passed.");
    }

    private static async Task CheckRecentRepositoryStoreAsync()
    {
        var root = CreateTemporaryDirectory("recent");
        try
        {
            var store = new RecentRepositoryStore(Path.Combine(root, "recent.json"));
            var repository = Path.Combine(root, "repository");
            Directory.CreateDirectory(repository);

            await store.RememberAsync(repository);
            var entries = await store.LoadAsync();

            Assert(entries.Count == 1, "recent-folder store should return one entry");
            Assert(
                string.Equals(entries[0], Path.GetFullPath(repository), StringComparison.OrdinalIgnoreCase),
                "recent-folder store should normalize the repository path");
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static void CheckRepositoryOperationGate()
    {
        using var gate = new RepositoryOperationGate();
        var first = gate.Begin();
        var second = gate.Begin();

        Assert(first.CancellationToken.IsCancellationRequested, "starting a newer operation should cancel the older one");
        Assert(!gate.IsCurrent(first), "an older operation must not remain current");
        Assert(gate.IsCurrent(second), "the newest operation should remain current");

        gate.Cancel();
        Assert(second.CancellationToken.IsCancellationRequested, "cancelling the gate should cancel the current operation");
        Assert(!gate.IsCurrent(second), "a cancelled operation must not remain current");
    }

    private static async Task CheckMergeAndAnnotatedTagFixtureAsync()
    {
        var root = CreateTemporaryDirectory("merge-tag");
        try
        {
            var runner = new GitCommandRunner();
            await RunGitAsync(runner, root, ["init"]);
            await RunGitAsync(runner, root, ["config", "user.name", "GitEdit Fixture"]);
            await RunGitAsync(runner, root, ["config", "user.email", "fixture@gitedit.local"]);

            await WriteAndCommitAsync(runner, root, "base.txt", "base\n", "base");
            await RunGitAsync(runner, root, ["branch", "-M", "main"]);
            await RunGitAsync(runner, root, ["checkout", "-b", "feature"]);
            await WriteAndCommitAsync(runner, root, "feature.txt", "feature\n", "feature work");
            await RunGitAsync(runner, root, ["checkout", "main"]);
            await WriteAndCommitAsync(runner, root, "main.txt", "main\n", "main work");
            await RunGitAsync(runner, root, ["merge", "--no-ff", "feature", "-m", "merge feature"]);
            await RunGitAsync(runner, root, ["tag", "-a", "v1.0", "-m", "annotated release"]);

            var repository = new GitRepository(runner);
            var opened = await repository.OpenAsync(root);
            Assert(opened.Succeeded && opened.Snapshot is not null, opened.Error ?? "merge/tag fixture did not open");

            var snapshot = opened.Snapshot!;
            var merge = snapshot.Commits.FirstOrDefault(commit => commit.Subject == "merge feature");
            Assert(merge is not null, "merge fixture should appear in the visible history");
            Assert(merge!.IsMerge && merge.ParentIds.Count == 2, "merge fixture should preserve both parents");

            var annotatedTag = snapshot.Refs.FirstOrDefault(repositoryRef => repositoryRef.ShortName == "v1.0");
            Assert(annotatedTag is not null, "annotated tag should appear in parsed refs");
            Assert(annotatedTag!.IsAnnotatedTag, "annotated tag should retain its tag-object classification");
            Assert(annotatedTag.TargetId == merge.Id, "annotated tag should peel to the tagged commit");
            Assert(merge.RefNames.Contains("v1.0", StringComparer.Ordinal), "peeled tag should label its commit");

            var mergeIndex = snapshot.Commits
                .Select((commit, index) => (commit, index))
                .First(pair => pair.commit.Id == merge.Id)
                .index;
            Assert(
                merge.ParentIds.All(parentId => snapshot.Commits
                    .Select((commit, index) => (commit, index))
                    .First(pair => pair.commit.Id == parentId)
                    .index > mergeIndex),
                "topological history should place merge parents below the merge commit");

            var layouts = CommitGraphLayoutBuilder.Build(snapshot.Commits);
            var mergeLayout = layouts[merge.Id];
            Assert(mergeLayout.IsMerge, "merge graph layout should mark merge nodes");
            Assert(mergeLayout.ParentConnections.Count == 2, "merge graph layout should expose both parent connections");
            Assert(
                mergeLayout.ParentConnections.Any(connection => connection.FromColumn != connection.ToColumn),
                "merge graph layout should render a branch connection");
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static async Task CheckLinearSquashFixtureAsync()
    {
        var root = CreateTemporaryDirectory("squash");
        try
        {
            var runner = new GitCommandRunner();
            await RunGitAsync(runner, root, ["init"]);
            await RunGitAsync(runner, root, ["config", "user.name", "GitEdit Fixture"]);
            await RunGitAsync(runner, root, ["config", "user.email", "fixture@gitedit.local"]);

            await WriteAndCommitAsync(runner, root, "base.txt", "base\n", "base");
            await RunGitAsync(runner, root, ["branch", "-M", "main"]);
            await WriteAndCommitAsync(runner, root, "target.txt", "target\n", "target");
            await WriteAndCommitAsync(runner, root, "first.txt", "first\n", "first change");
            await WriteAndCommitAsync(runner, root, "second.txt", "second\n", "second change");
            await WriteAndCommitAsync(runner, root, "descendant.txt", "descendant\n", "descendant");

            var repository = new GitRepository(runner);
            var opened = await repository.OpenAsync(root);
            Assert(opened.Succeeded && opened.Snapshot is not null, opened.Error ?? "squash fixture did not open");

            var snapshot = opened.Snapshot!;
            var selection = CommitSelectionRules.Analyze(
                snapshot.Commits,
                [snapshot.Commits[1], snapshot.Commits[2]]);
            Assert(selection.CanSquash && selection.CommitBelow is not null, "linear fixture should produce a squashable range");

            var target = selection.CommitBelow!;
            var composed = CommitMessageComposer.Compose(
                new[] { target }.Concat(selection.Commits.Reverse()));
            var (_, body) = CommitMessageComposer.SplitForEditor(composed);
            var metadata = new CommitMetadataDraft(
                target.AuthorName,
                target.AuthorEmail,
                target.AuthorDate,
                target.CommitterName,
                target.CommitterEmail,
                target.CommitterDate);
            var plan = new SquashRangePlan(selection.CommitIds, target.Id, "squashed target", body, metadata);
            var preview = RewritePreviewBuilder.Build(snapshot, plan);

            Assert(preview.CanProceed, $"linear squash preview should proceed: {preview.DisplayStatus}");
            Assert(preview.Edit is not null, "squash preview should expose its current and draft payload");
            Assert(preview.RewriteCommits.Count == snapshot.Commits.Count - 1, "squash fixture should cover target through HEAD");

            var executor = new GitRewriteExecutor(runner);
            var applied = await executor.ApplyAsync(snapshot, plan, preview);
            Assert(applied.Succeeded, applied.Summary);
            Assert(applied.RewrittenCommitIds.Count == preview.RewriteCommits.Count, "squash should report every rewritten source ID");

            var refreshed = await repository.OpenAsync(root);
            Assert(refreshed.Succeeded && refreshed.Snapshot is not null, refreshed.Error ?? "squash refresh failed");
            Assert(refreshed.Snapshot!.Commits.Count == snapshot.Commits.Count - selection.CommitIds.Count, "squash should remove the selected commit nodes from history");
            Assert(refreshed.Snapshot.Commits.Any(commit => commit.Subject == "squashed target"), "squash result should use the edited inline message");
            Assert(!refreshed.Snapshot.Commits.Any(commit => commit.Subject == "first change" || commit.Subject == "second change"), "selected source messages should no longer be separate commits");
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static async Task CheckForcePushFixtureAsync()
    {
        var root = CreateTemporaryDirectory("force-push");
        var work = Path.Combine(root, "work");
        var remote = Path.Combine(root, "remote.git");
        Directory.CreateDirectory(work);

        try
        {
            var runner = new GitCommandRunner();
            await RunGitAsync(runner, root, ["init", "--bare", remote]);
            await RunGitAsync(runner, work, ["init"]);
            await RunGitAsync(runner, work, ["config", "user.name", "GitEdit Fixture"]);
            await RunGitAsync(runner, work, ["config", "user.email", "fixture@gitedit.local"]);
            await WriteAndCommitAsync(runner, work, "base.txt", "base\n", "base");
            await RunGitAsync(runner, work, ["branch", "-M", "main"]);
            await RunGitAsync(runner, work, ["remote", "add", "origin", remote]);
            await RunGitAsync(runner, work, ["push", "-u", "origin", "main"]);
            await RunGitAsync(runner, work, ["commit", "--amend", "-m", "rewritten base"]);

            var repository = new GitRepository(runner);
            var opened = await repository.OpenAsync(work);
            Assert(opened.Succeeded && opened.Snapshot is not null, opened.Error ?? "force-push fixture did not open");
            Assert(opened.Snapshot!.UpstreamName == "origin/main", "force-push fixture should resolve origin/main locally");

            var pushed = await new GitRemotePublisher(runner)
                .PushWithLeaseAsync(opened.Snapshot);
            Assert(pushed.Succeeded, pushed.Summary);

            var localHead = await RunGitAsync(runner, work, ["rev-parse", "HEAD"]);
            var remoteHead = await RunGitAsync(runner, remote, ["rev-parse", "refs/heads/main"]);
            Assert(
                localHead.StandardOutput.Trim() == remoteHead.StandardOutput.Trim(),
                "force-push should update only the configured upstream branch");
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static async Task CheckFixupFixtureAsync()
    {
        var fixture = await CreateLinearFixtureAsync("fixup");
        try
        {
            var selection = CommitSelectionRules.Analyze(
                fixture.Snapshot.Commits,
                [fixture.Snapshot.Commits[1], fixture.Snapshot.Commits[2]]);
            Assert(selection.CanFixup && selection.CommitBelow is not null, "linear fixture should produce a fixup range");

            var plan = new FixupRangePlan(selection.CommitIds, selection.CommitBelow!.Id);
            var preview = RewritePreviewBuilder.Build(fixture.Snapshot, plan);
            Assert(preview.CanProceed, $"fixup preview should proceed: {preview.DisplayStatus}");

            var applied = await new GitRewriteExecutor(fixture.Runner)
                .ApplyAsync(fixture.Snapshot, plan, preview);
            Assert(applied.Succeeded, applied.Summary);

            var refreshed = await fixture.Repository.OpenAsync(fixture.Root);
            Assert(refreshed.Succeeded && refreshed.Snapshot is not null, refreshed.Error ?? "fixup refresh failed");
            Assert(
                refreshed.Snapshot!.Commits.Count == fixture.Snapshot.Commits.Count - selection.CommitIds.Count,
                "fixup should remove the selected commit nodes from history");
            Assert(
                refreshed.Snapshot.Commits.Any(commit => commit.Subject == "target"),
                "fixup should keep the target message");
            Assert(
                !refreshed.Snapshot.Commits.Any(commit => commit.Subject is "first change" or "second change"),
                "fixup source messages should no longer be separate commits");
        }
        finally
        {
            DeleteTemporaryDirectory(fixture.Root);
        }
    }

    private static async Task<LinearFixture> CreateLinearFixtureAsync(string name)
    {
        var root = CreateTemporaryDirectory(name);
        var runner = new GitCommandRunner();
        await RunGitAsync(runner, root, ["init"]);
        await RunGitAsync(runner, root, ["config", "user.name", "GitEdit Fixture"]);
        await RunGitAsync(runner, root, ["config", "user.email", "fixture@gitedit.local"]);
        await WriteAndCommitAsync(runner, root, "base.txt", "base\n", "base");
        await RunGitAsync(runner, root, ["branch", "-M", "main"]);
        await WriteAndCommitAsync(runner, root, "target.txt", "target\n", "target");
        await WriteAndCommitAsync(runner, root, "first.txt", "first\n", "first change");
        await WriteAndCommitAsync(runner, root, "second.txt", "second\n", "second change");
        await WriteAndCommitAsync(runner, root, "descendant.txt", "descendant\n", "descendant");

        var repository = new GitRepository(runner);
        var opened = await repository.OpenAsync(root);
        Assert(opened.Succeeded && opened.Snapshot is not null, opened.Error ?? "linear fixture did not open");
        return new LinearFixture(root, runner, repository, opened.Snapshot!);
    }

    private sealed record LinearFixture(
        string Root,
        GitCommandRunner Runner,
        GitRepository Repository,
        RepositorySnapshot Snapshot);

    private static async Task WriteAndCommitAsync(
        GitCommandRunner runner,
        string root,
        string fileName,
        string contents,
        string message)
    {
        await File.WriteAllTextAsync(Path.Combine(root, fileName), contents);
        await RunGitAsync(runner, root, ["add", fileName]);
        await RunGitAsync(runner, root, ["commit", "-m", message]);
    }

    private static async Task<GitCommandResult> RunGitAsync(
        GitCommandRunner runner,
        string root,
        IReadOnlyList<string> arguments)
    {
        var result = await runner.RunAsync(root, arguments);
        Assert(result.Succeeded, $"git {string.Join(' ', arguments)} failed: {result.StandardError.Trim()}");
        return result;
    }

    private static string CreateTemporaryDirectory(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gitedit-phase-abc-{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTemporaryDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(path, recursive: true);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
