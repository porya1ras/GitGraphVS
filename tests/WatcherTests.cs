using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GitGraph.Core;
using Xunit;

namespace GitGraph.Tests
{
    public class WatcherTests
    {
        private static async Task<(bool Git, bool Files)> ObserveAsync(GitRepository repo, Action change)
        {
            int git = 0, files = 0;
            using var watcher = new RepoWatcher(repo, () => Interlocked.Increment(ref git), () => Interlocked.Increment(ref files));
            change();
            await Task.Delay(2000);
            return (git > 0, files > 0);
        }

        [Fact]
        public async Task SeesACommitInALinkedWorktree()
        {
            using var t = new TestRepo();
            t.Commit("one"); string linked = Path.Combine(t.Temp, "linked"); t.Run("worktree", "add", "-q", linked);
            GitRepository repo = (await GitRepository.OpenAsync(TestRepo.Git, linked))!;
            Assert.NotEqual(repo.GitDir, repo.CommonDir);
            Assert.True((await ObserveAsync(repo, () => t.RunIn(linked, "commit", "-q", "--allow-empty", "-m", "two"))).Git);
            Assert.Equal(2, (await RepoFinder.FindAsync(TestRepo.Git, t.Temp)).Count);
        }

        [Fact]
        public async Task SeesPackedRefs()
        {
            using var t = new TestRepo();
            t.Commit("one"); t.Run("branch", "x"); t.Run("pack-refs", "--all");
            Assert.True((await ObserveAsync(await t.OpenAsync(), () => t.Run("branch", "-D", "x"))).Git);
        }

        [Fact]
        public async Task EditingAFileDoesNotReloadTheGraph()
        {
            using var t = new TestRepo();
            t.Commit("one");
            Assert.Equal((false, true), await ObserveAsync(await t.OpenAsync(), () => t.Write("one.txt", "edited")));
        }

        [Fact]
        public async Task BuildOutputAndReadingAreIgnored()
        {
            using var t = new TestRepo();
            t.Commit("one"); Directory.CreateDirectory(Path.Combine(t.Root, "bin"));
            GitRepository repo = await t.OpenAsync();
            Assert.Equal((false, false), await ObserveAsync(repo, () => { t.Write("bin/a.dll", "x"); repo.ReadSnapshotAsync().Wait(); }));
        }
    }
}
