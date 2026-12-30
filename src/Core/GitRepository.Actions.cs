using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitGraph.Core
{
    public enum ResetMode { Soft, Mixed, Hard }
    public enum MergeMode { Default, NoFastForward, Squash }
    public enum PushMode { Normal, ForceWithLease }

    public sealed partial class GitRepository
    {
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        /// <summary>Runs one command that changes the repository. They never overlap.</summary>
        private async Task WriteAsync(params string[] args)
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                GitResult result = await _git.RunAsync(Root, args, false).ConfigureAwait(false);
                if (result.ExitCode != 0)
                {
                    // Conflicts are reported on stdout, most other failures on stderr.
                    string message = string.Join("\n", new[] { result.Error.Trim(), result.Text.Trim() }.Where(t => t.Length > 0));
                    throw new GitException(message.Length > 0 ? message : "git exited with code " + result.ExitCode, result.ExitCode);
                }
            }
            finally { _writeLock.Release(); }
        }

        private static string[] Args(params object?[] parts) => parts.SelectMany(p =>
            p == null ? Enumerable.Empty<string>() : p is string s ? new[] { s } : (IEnumerable<string>)p).ToArray();

        /// <summary>Whether git accepts the text as a branch name (also used for tags).</summary>
        public async Task<bool> IsValidRefNameAsync(string name) =>
            name.Length > 0 && name[0] != '-' && (await TryReadAsync(default, "check-ref-format", "refs/heads/" + name).ConfigureAwait(false)).ExitCode == 0;

        // Branches. "git switch" only accepts branches, so a file or tag of the same name cannot be picked up by mistake.
        public Task SwitchAsync(string branch) => WriteAsync("switch", "--no-guess", branch);
        public Task SwitchDetachedAsync(string commit) => WriteAsync("switch", "--detach", commit);
        public Task SwitchToRemoteAsync(string localName, GitRef remoteBranch) => WriteAsync("switch", "--track", "-c", localName, remoteBranch.FullName);
        public Task CreateBranchAsync(string name, string commit, bool switchTo) =>
            switchTo ? WriteAsync("switch", "--no-track", "-c", name, commit) : WriteAsync("branch", "--no-track", "--", name, commit);
        public Task RenameBranchAsync(string oldName, string newName) => WriteAsync("branch", "-m", "--", oldName, newName);
        public Task DeleteBranchAsync(string name, bool force) => WriteAsync("branch", force ? "-D" : "-d", "--", name);

        // Tags.
        public Task CreateTagAsync(string name, string commit, string? message) =>
            message == null ? WriteAsync("tag", "--no-sign", "--", name, commit) : WriteAsync("tag", "-a", "-m", message, "--", name, commit);
        public Task DeleteTagAsync(string name) => WriteAsync("tag", "-d", "--", name);

        // Remotes. Full ref names keep a branch and a tag of the same name apart.
        public Task FetchAsync(bool prune) => WriteAsync(Args("fetch", "--all", prune ? "--prune" : null));
        public Task PullAsync(bool rebase) => WriteAsync("pull", rebase ? "--rebase" : "--no-rebase");
        public Task PushBranchAsync(string remote, string branch, bool setUpstream, PushMode mode) => WriteAsync(Args("push",
            setUpstream ? "--set-upstream" : null, mode == PushMode.ForceWithLease ? "--force-with-lease" : null,
            "--", remote, $"refs/heads/{branch}:refs/heads/{branch}"));
        public Task PushTagAsync(string remote, string tag) => WriteAsync("push", "--", remote, $"refs/tags/{tag}:refs/tags/{tag}");
        public Task DeleteRemoteBranchAsync(string remote, string branch) => WriteAsync("push", "--", remote, ":refs/heads/" + branch);
        public Task DeleteRemoteTagAsync(string remote, string tag) => WriteAsync("push", "--", remote, ":refs/tags/" + tag);

        // Commits.
        public Task MergeAsync(string target, string description, MergeMode mode) => WriteAsync(Args("merge",
            mode == MergeMode.NoFastForward ? "--no-ff" : mode == MergeMode.Squash ? "--squash" : null,
            mode == MergeMode.Squash ? null : new[] { "-m", "Merge " + description }, target));
        public Task RebaseAsync(string onto) => WriteAsync("rebase", onto);
        public Task CherryPickAsync(string commit, int? mainline, bool recordOrigin) =>
            WriteAsync(Args("cherry-pick", mainline == null ? null : new[] { "-m", mainline.ToString()! }, recordOrigin ? "-x" : null, commit));
        public Task RevertAsync(string commit, int? mainline) =>
            WriteAsync(Args("revert", "--no-edit", mainline == null ? null : new[] { "-m", mainline.ToString()! }, commit));
        public Task ResetAsync(string commit, ResetMode mode) => WriteAsync("reset", "--" + mode.ToString().ToLowerInvariant(), commit, "--");

        /// <summary>Removes a commit from the current branch, refusing whenever the rebase would do more than that.</summary>
        public async Task DropCommitAsync(string commit)
        {
            if ((await TryReadAsync(default, "merge-base", "--is-ancestor", commit, "HEAD").ConfigureAwait(false)).ExitCode != 0)
                throw new GitException("The commit is not part of the current branch.");
            if ((await TryReadAsync(default, "rev-parse", "--verify", "--quiet", commit + "^").ConfigureAwait(false)).ExitCode != 0)
                throw new GitException("The first commit of a repository cannot be dropped.");
            string merges = await ReadAsync(default, "rev-list", "--merges", "--max-count=1", commit + "^..HEAD").ConfigureAwait(false);
            if (merges.Length > 0)
                throw new GitException("There is a merge commit at or after this commit. Dropping it would flatten that merge.");
            await WriteAsync("rebase", "--onto", commit + "^", commit).ConfigureAwait(false);
        }

        // Stashes.
        public Task StashAsync(string message, bool includeUntracked) =>
            WriteAsync(Args("stash", "push", includeUntracked ? "--include-untracked" : null, message.Length > 0 ? new[] { "-m", message } : null));
        public Task ApplyStashAsync(Stash stash, bool restoreIndex) => StashCommandAsync(stash, Args("apply", restoreIndex ? "--index" : null));
        public Task PopStashAsync(Stash stash, bool restoreIndex) => StashCommandAsync(stash, Args("pop", restoreIndex ? "--index" : null));
        public Task DropStashAsync(Stash stash) => StashCommandAsync(stash, Args("drop"));
        public Task BranchFromStashAsync(Stash stash, string branch) => StashCommandAsync(stash, Args("branch", branch));

        /// <summary>stash@{n} moves when another stash is added or dropped, so check that it is still the one the user saw.</summary>
        private async Task StashCommandAsync(Stash stash, string[] command)
        {
            GitResult current = await TryReadAsync(default, "rev-parse", "--verify", "--quiet", stash.Selector).ConfigureAwait(false);
            if (current.Text.Trim() != stash.Commit.Hash) throw new GitException("The list of stashes has changed. Refresh and try again.");
            await WriteAsync(Args("stash", command, stash.Selector)).ConfigureAwait(false);
        }

        // Files.
        public Task RestoreFileAsync(string commit, string path) => WriteAsync("restore", "--source=" + commit, "--staged", "--worktree", "--", ":(literal)" + path);

        // Finishing an operation that stopped on a conflict.
        public Task ContinueAsync(OperationInProgress operation) => WriteAsync(Verb(operation), "--continue");
        public Task AbortAsync(OperationInProgress operation) => WriteAsync(Verb(operation), "--abort");

        private static string Verb(OperationInProgress operation)
        {
            switch (operation)
            {
                case OperationInProgress.Merge: return "merge";
                case OperationInProgress.Rebase: return "rebase";
                case OperationInProgress.CherryPick: return "cherry-pick";
                case OperationInProgress.Revert: return "revert";
                default: throw new GitException("No operation is in progress.");
            }
        }
    }
}
