using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GitGraph.Core;
using Xunit;

namespace GitGraph.Tests
{
    public class ReadTests
    {
        [Fact]
        public async Task CarriageReturnInAMessageDoesNotCutTheHistory()
        {
            using var t = new TestRepo();
            t.Commit("one", "f"); t.Commit("two\rmiddle", "f"); t.Commit("three", "f");
            var rows = await TestRepo.LoadAsync(await t.OpenAsync());
            Assert.Equal(new[] { "three", "two middle", "one" }, rows.Select(r => r.Commit.Subject));
        }

        [Fact]
        public async Task FilterShowsTheBranchEvenWhenATagHasItsName()
        {
            using var t = new TestRepo();
            t.Commit("one"); t.Run("tag", "dup"); t.Commit("two"); t.Run("branch", "dup"); 
            var rows = await TestRepo.LoadAsync(await t.OpenAsync(), new HistoryOptions { RefFilter = new[] { "refs/heads/dup" } });
            Assert.Equal(new[] { "two", "one" }, rows.Select(r => r.Commit.Subject));
        }
    }

    public class PagingTests
    {
        [Fact]
        public async Task PagesGiveTheSameGraphAsOneLoad()
        {
            using var t = new TestRepo();
            t.Commit("base");
            for (int i = 0; i < 4; i++)
            {
                t.Run("switch", "-q", "-c", "b" + i); t.Commit("b" + i); t.Run("switch", "-q", "main"); t.Commit("m" + i);
                t.Run("merge", "-q", "--no-ff", "-m", "merge" + i, "b" + i);
            }
            GitRepository repo = await t.OpenAsync();
            var whole = await TestRepo.LoadAsync(repo);
            var paged = await TestRepo.LoadAsync(repo, null, 3);
            Assert.Equal(13, whole.Count);
            Assert.Equal(whole.Select(r => r.Commit.Hash), paged.Select(r => r.Commit.Hash));
            Assert.Equal(whole.SelectMany(r => r.Graph.Lines), paged.SelectMany(r => r.Graph.Lines));
            LayoutTests.AssertConnected(whole.Select(r => (r.Commit.Hash, r.Commit.Parents.ToArray())).ToList(), whole.Select(r => r.Graph).ToList());
        }

        [Fact]
        public async Task ShowsStashAndUncommittedChanges()
        {
            using var t = new TestRepo();
            t.Commit("one", "f");
            t.Write("f", "stashed"); t.Run("stash", "push", "-m", "wip"); t.Write("new file", "x");
            GitRepository repo = await t.OpenAsync();
            var rows = await TestRepo.LoadAsync(repo);
            Assert.Equal(new[] { CommitKind.Uncommitted, CommitKind.Stash, CommitKind.Commit }, rows.Select(r => r.Commit.Kind));
            Assert.Equal("stash@{0}", rows[1].Refs.Single().Name);
            Assert.Equal(FileStatus.Untracked, (await repo.ReadChangesAsync("HEAD", null)).Single().Status);
        }
    }

    public class ContentTests
    {
        [Fact]
        public async Task EmptyRepositoryWorks()
        {
            using var t = new TestRepo();
            GitRepository repo = await t.OpenAsync();
            Assert.Empty(await TestRepo.LoadAsync(repo));
            t.Write("a", "x"); t.Run("add", "a");
            Assert.Equal(CommitKind.Uncommitted, (await TestRepo.LoadAsync(repo)).Single().Commit.Kind);
            Assert.Equal("a", (await repo.ReadChangesAsync(null, null)).Single().Path);
        }

        [Fact]
        public async Task ReadsRenamesUnicodeAndBinaryFiles()
        {
            using var t = new TestRepo();
            string text = string.Join("\n", Enumerable.Range(0, 30));
            t.Write("bin", "a\0b"); t.Commit("one", "سلام دنیا.txt", text);
            t.Run("mv", "سلام دنیا.txt", "new.txt"); t.Write("bin", "a\0c");
            string second = t.Commit("پیام فارسی", "new.txt", text + "\nmore");
            GitRepository repo = await t.OpenAsync();
            var changes = await repo.ReadChangesAsync(second + "^", second);
            Assert.Null(changes.Single(c => c.Path == "bin").Additions);
            FileChange renamed = changes.Single(c => c.Path == "new.txt");
            Assert.Equal(("سلام دنیا.txt", FileStatus.Renamed, 2, 1), (renamed.OldPath, renamed.Status, renamed.Additions, renamed.Deletions));
            Assert.Equal(text, Encoding.UTF8.GetString(await repo.ReadFileAsync(second + "^", "سلام دنیا.txt")));
            Assert.Equal("پیام فارسی", (await repo.ReadDetailsAsync(second)).Message);
            Assert.Equal(2, (await repo.ReadChangesAsync(null, second + "^")).Count);
        }
    }

    public class RefTests
    {
        [Fact]
        public async Task ReadsRefs()
        {
            using var t = new TestRepo();
            t.Commit("one"); t.Run("tag", "-a", "v1", "-m", "x"); t.Run("tag", "blob", "HEAD:one.txt");
            t.Run("init", "-q", "--bare", "../remote"); t.Run("remote", "add", "team/fork", "../remote"); t.Run("push", "-q", "-u", "team/fork", "main");
            t.Commit("two");
            RepoSnapshot s = await (await t.OpenAsync()).ReadSnapshotAsync();
            Assert.Equal((1, 0), (s.Ahead, s.Behind));
            GitRef remote = s.Refs.Single(r => r.Kind == RefKind.RemoteBranch);
            Assert.Equal(("team/fork", "main"), (remote.Remote, remote.BranchOnRemote));
            Assert.True(s.Refs.Single(r => r.Kind == RefKind.Tag).Annotated);
            Assert.Equal("main", s.HeadBranch);
        }

        [Fact]
        public async Task StatusDoesNotTakeTheIndexLock()
        {
            using var t = new TestRepo();
            t.Commit("one", "f");
            GitRepository repo = await t.OpenAsync();
            File.SetLastWriteTimeUtc(Path.Combine(t.Root, "f"), DateTime.UtcNow.AddMinutes(5)); // makes a normal status rewrite the index
            DateTime before = File.GetLastWriteTimeUtc(Path.Combine(t.Root, ".git", "index"));
            await repo.ReadSnapshotAsync();
            Assert.Equal(before, File.GetLastWriteTimeUtc(Path.Combine(t.Root, ".git", "index")));
        }

        [Fact]
        public async Task CancellingStopsGit()
        {
            using var t = new TestRepo();
            using var cancel = new CancellationTokenSource(500);
            var watch = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TestRepo.Git.RunAsync(t.Root, new[] { "-c", "alias.wait=!sleep 20", "wait" }, true, null, cancel.Token));
            Assert.True(watch.ElapsedMilliseconds < 8000, watch.ElapsedMilliseconds + " ms");
        }

        [Theory]
        [InlineData("a b", "\"a b\"")]
        [InlineData("", "\"\"")]
        [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
        [InlineData("end \\", "\"end \\\\\"")]
        [InlineData(@"C:\x", @"C:\x")]
        public void QuotesArguments(string arg, string expected) => Assert.Equal(expected, GitRunner.Quote(arg));
    }
}
