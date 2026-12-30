using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GitGraph.Core;
using Xunit;

namespace GitGraph.Tests
{
    public class ActionTests
    {
        [Fact]
        public async Task SwitchIsNotConfusedByAFileOrTagOfTheSameName()
        {
            using var t = new TestRepo();
            t.Commit("one"); t.Run("branch", "x"); t.Run("tag", "x"); t.Commit("two", "x");
            GitRepository repo = await t.OpenAsync();
            await repo.SwitchAsync("x");
            Assert.Equal("x", (await repo.ReadSnapshotAsync()).HeadBranch);
        }

        [Fact]
        public async Task BranchesAndTags()
        {
            using var t = new TestRepo();
            string one = t.Commit("one"); t.Commit("two");
            GitRepository repo = await t.OpenAsync();
            await repo.CreateBranchAsync("a", one, false);
            await repo.CreateBranchAsync("b", one, true);
            await repo.RenameBranchAsync("a", "c");
            await repo.CreateTagAsync("light", one, null);
            await repo.CreateTagAsync("noted", one, "a \"quoted\"\nmessage");
            RepoSnapshot s = await repo.ReadSnapshotAsync();
            Assert.Equal(new[] { "b", "c", "main", "light", "noted" }, s.Refs.Select(r => r.Name));
            Assert.Equal("a \"quoted\"\nmessage", t.Run("tag", "-l", "--format=%(contents)", "noted"));
            await repo.SwitchAsync("main"); await repo.DeleteBranchAsync("c", false); await repo.DeleteTagAsync("light");
            Assert.Equal(new[] { "b", "main", "noted" }, (await repo.ReadSnapshotAsync()).Refs.Select(r => r.Name));
            Assert.False(await repo.IsValidRefNameAsync("bad..name"));
            Assert.False(await repo.IsValidRefNameAsync("-f"));
            Assert.True(await repo.IsValidRefNameAsync("feature/ok"));
        }
    }

    public class ConflictTests
    {
        [Fact]
        public async Task ConflictIsReportedAndCanBeAborted()
        {
            using var t = new TestRepo();
            t.Commit("base", "f"); t.Run("switch", "-q", "-c", "other"); t.Commit("theirs", "f"); t.Run("switch", "-q", "main"); t.Commit("ours", "f");
            GitRepository repo = await t.OpenAsync();
            var e = await Assert.ThrowsAsync<GitException>(() => repo.MergeAsync("refs/heads/other", "branch 'other'", MergeMode.Default));
            Assert.Contains("CONFLICT", e.Message);
            Assert.Equal(OperationInProgress.Merge, (await repo.ReadSnapshotAsync()).Operation);
            Assert.Single(await repo.ReadChangesAsync("HEAD", null));
            await repo.AbortAsync(OperationInProgress.Merge);
            Assert.Equal(OperationInProgress.None, (await repo.ReadSnapshotAsync()).Operation);
            await Assert.ThrowsAsync<GitException>(() => repo.RebaseAsync("refs/heads/other"));
            t.Write("f", "resolved"); t.Run("add", "f");
            await repo.ContinueAsync(OperationInProgress.Rebase); // must not wait for an editor
            Assert.Equal("ours\ntheirs\nbase", t.Run("log", "--format=%s"));
        }
    }

    public class HistoryEditTests
    {
        [Fact]
        public async Task HistoryEdits()
        {
            using var t = new TestRepo();
            string root = t.Commit("base"); string drop = t.Commit("drop"); t.Commit("last");
            GitRepository repo = await t.OpenAsync();
            await repo.DropCommitAsync(drop);
            Assert.Equal("last\nbase", t.Run("log", "--format=%s"));
            await repo.CherryPickAsync(drop, null, false);
            await repo.RevertAsync("HEAD", null);
            Assert.StartsWith("Revert \"drop\"", t.Run("log", "-1", "--format=%s"));
            await Assert.ThrowsAsync<GitException>(() => repo.DropCommitAsync(root));
            await Assert.ThrowsAsync<GitException>(() => repo.DropCommitAsync(drop)); // no longer on this branch
            await repo.ResetAsync(root, ResetMode.Hard);
            Assert.Equal(root, t.Run("rev-parse", "HEAD"));
        }
    }

    public class DropTests
    {
        [Fact]
        public async Task DropRefusesToFlattenAMerge()
        {
            using var t = new TestRepo();
            t.Commit("base"); string target = t.Commit("target");
            t.Run("switch", "-q", "-c", "side"); t.Commit("side"); t.Run("switch", "-q", "main"); t.Commit("m");
            GitRepository repo = await t.OpenAsync();
            await repo.MergeAsync("refs/heads/side", "branch 'side'", MergeMode.NoFastForward);
            Assert.Equal("Merge branch 'side'", t.Run("log", "-1", "--format=%s"));
            string head = t.Run("rev-parse", "HEAD");
            await Assert.ThrowsAsync<GitException>(() => repo.DropCommitAsync(target));
            Assert.Equal(head, t.Run("rev-parse", "HEAD"));
        }
    }

    public class StashTests
    {
        [Fact]
        public async Task StaleStashIsRefused()
        {
            using var t = new TestRepo();
            t.Commit("one", "f");
            GitRepository repo = await t.OpenAsync();
            t.Write("f", "first"); await repo.StashAsync("first", true);
            Stash first = (await repo.ReadSnapshotAsync()).Stashes.Single();
            t.Write("f", "second"); await repo.StashAsync("", false);
            await Assert.ThrowsAsync<GitException>(() => repo.DropStashAsync(first)); // stash@{0} is now "second"
            Assert.Equal(2, (await repo.ReadSnapshotAsync()).Stashes.Count);
            await repo.PopStashAsync((await repo.ReadSnapshotAsync()).Stashes[1], false);
            Assert.Equal("first", File.ReadAllText(Path.Combine(t.Root, "f")));
        }
    }

    public class RemoteTests
    {
        [Fact]
        public async Task PushPullAndRemoteBranches()
        {
            using var t = new TestRepo();
            string one = t.Commit("one"); t.Run("init", "-q", "--bare", "-b", "main", "../remote"); t.Run("remote", "add", "origin", "../remote");
            t.Run("tag", "main"); // a tag with the same name must not get in the way
            GitRepository repo = await t.OpenAsync();
            await repo.PushBranchAsync("origin", "main", true, PushMode.Normal);
            t.Commit("two");
            await repo.PushBranchAsync("origin", "main", false, PushMode.Normal);
            await repo.ResetAsync(one, ResetMode.Hard);
            await repo.PullAsync(false);
            Assert.Equal("two", t.Run("log", "-1", "--format=%s", "HEAD"));
            await repo.CreateBranchAsync("topic", one, false);
            await repo.PushBranchAsync("origin", "topic", false, PushMode.Normal);
            await repo.PushTagAsync("origin", "main");
            await repo.DeleteBranchAsync("topic", true);
            await repo.SwitchToRemoteAsync("topic", (await repo.ReadSnapshotAsync()).Refs.Single(r => r.Name == "origin/topic"));
            await repo.DeleteRemoteBranchAsync("origin", "topic");
            await repo.DeleteRemoteTagAsync("origin", "main");
            await repo.FetchAsync(true);
            RepoSnapshot s = await repo.ReadSnapshotAsync();
            Assert.Equal("topic", s.HeadBranch);
            Assert.Equal(new[] { "origin/main" }, s.Refs.Where(r => r.Kind == RefKind.RemoteBranch).Select(r => r.Name));
        }

        [Fact]
        public async Task RestoreFileTakesTheNameLiterally()
        {
            using var t = new TestRepo();
            t.Write("a[1].txt", "old"); t.Write("a1.txt", "old"); string one = t.Commit("one");
            t.Write("a[1].txt", "new"); t.Write("a1.txt", "new"); t.Commit("two");
            await (await t.OpenAsync()).RestoreFileAsync(one, "a[1].txt");
            Assert.Equal(("old", "new"), (File.ReadAllText(Path.Combine(t.Root, "a[1].txt")), File.ReadAllText(Path.Combine(t.Root, "a1.txt"))));
        }
    }
}
