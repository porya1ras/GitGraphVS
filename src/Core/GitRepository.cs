using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitGraph.Core
{
    /// <summary>Reads from one repository. The commands that change it are in GitRepository.Actions.cs.</summary>
    public sealed partial class GitRepository
    {
        private static readonly string[] CommonArgs =
        {
            "-c", "core.quotepath=false", "-c", "log.showSignature=false", "-c", "color.ui=false", "-c", "i18n.logOutputEncoding=UTF-8"
        };

        private readonly GitRunner _git;

        private GitRepository(GitRunner git, string root, string gitDir, string commonDir)
        {
            _git = git; Root = root; GitDir = gitDir; CommonDir = commonDir;
        }

        public string Root { get; }
        /// <summary>This working tree's own git folder. It is outside Root in a linked worktree or a submodule.</summary>
        public string GitDir { get; }
        /// <summary>The git folder shared by all worktrees, which holds the refs.</summary>
        public string CommonDir { get; }
        public string Name => Path.GetFileName(Root.TrimEnd('\\'));

        /// <summary>Opens the repository that contains the folder; null when there is none.</summary>
        public static async Task<GitRepository?> OpenAsync(GitRunner git, string folder, CancellationToken ct = default)
        {
            if (!Directory.Exists(folder)) return null;
            GitResult result = await git.RunAsync(folder, new[] { "rev-parse", "--show-toplevel", "--absolute-git-dir", "--git-common-dir" }, true, null, ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                if (result.Error.Contains("not a git repository")) return null;
                throw new GitException(result.Error.Trim(), result.ExitCode); // for example "dubious ownership"
            }
            string[] lines = Lines(result.Text);
            string commonDir = Path.IsPathRooted(lines[2]) ? lines[2] : Path.Combine(folder, lines[2]);
            return new GitRepository(git, Path.GetFullPath(lines[0]), Path.GetFullPath(lines[1]), Path.GetFullPath(commonDir));
        }

        public async Task<RepoSnapshot> ReadSnapshotAsync(CancellationToken ct = default)
        {
            Task<GitResult> headCommit = TryReadAsync(ct, "rev-parse", "--verify", "--quiet", "HEAD^{commit}");
            Task<GitResult> headBranch = TryReadAsync(ct, "symbolic-ref", "--quiet", "HEAD");
            Task<string> refs = ReadAsync(ct, "for-each-ref",
                "--format=%(refname)%00%(objectname)%00%(objecttype)%00%(*objectname)%00%(*objecttype)%00%(upstream)%00%(symref)",
                "refs/heads", "refs/remotes", "refs/tags");
            Task<string> remotes = ReadAsync(ct, "remote");
            Task<IReadOnlyList<Stash>> stashes = ReadStashesAsync(ct);
            Task<List<FileChange>> status = ReadStatusAsync(ct);
            Task<GitResult> tracking = TryReadAsync(ct, "rev-list", "--left-right", "--count", "HEAD...@{upstream}");
            await Task.WhenAll(headCommit, headBranch, refs, remotes, stashes, status, tracking).ConfigureAwait(false);

            string? commit = headCommit.Result.ExitCode == 0 ? headCommit.Result.Text.Trim() : null;
            string? branch = headBranch.Result.ExitCode == 0 ? headBranch.Result.Text.Trim() : null;
            string[] remoteNames = Lines(remotes.Result);
            int? ahead = null, behind = null;
            if (tracking.Result.ExitCode == 0)
            {
                string[] counts = tracking.Result.Text.Trim().Split('\t');
                ahead = int.Parse(counts[0], CultureInfo.InvariantCulture);
                behind = int.Parse(counts[1], CultureInfo.InvariantCulture);
            }
            return new RepoSnapshot(commit, StripPrefix(branch, "refs/heads/"), ParseRefs(refs.Result, branch, remoteNames),
                stashes.Result, remoteNames, status.Result.Count, ReadOperation(), ahead, behind);
        }

        /// <summary>Counts the changed files only; far cheaper than a snapshot.</summary>
        public async Task<int> CountUncommittedAsync(CancellationToken ct = default) => (await ReadStatusAsync(ct).ConfigureAwait(false)).Count;

        private static List<GitRef> ParseRefs(string text, string? headRef, string[] remotes)
        {
            var refs = new List<GitRef>();
            foreach (string line in Lines(text))
            {
                string[] f = line.Split('\0');
                string name = f[0];
                if (f[6].Length > 0) continue; // refs/remotes/origin/HEAD only repeats another ref
                bool annotated = f[2] == "tag";
                if ((annotated ? f[4] : f[2]) != "commit") continue; // a tag may point at a file or a folder
                string commit = annotated ? f[3] : f[1];
                if (name.StartsWith("refs/heads/", StringComparison.Ordinal))
                    refs.Add(new GitRef(RefKind.LocalBranch, name, name.Substring(11), commit, name == headRef, null, f[5].Length > 0 ? f[5] : null));
                else if (name.StartsWith("refs/tags/", StringComparison.Ordinal))
                    refs.Add(new GitRef(RefKind.Tag, name, name.Substring(10), commit, annotated: annotated));
                else
                {
                    string shortName = name.Substring(13);
                    // A remote's name may contain a slash, so match the names we know rather than cutting at the first one.
                    string? remote = remotes.Where(r => shortName.StartsWith(r + "/", StringComparison.Ordinal)).OrderByDescending(r => r.Length).FirstOrDefault();
                    refs.Add(new GitRef(RefKind.RemoteBranch, name, shortName, commit, remote: remote));
                }
            }
            return refs;
        }

        private async Task<IReadOnlyList<Stash>> ReadStashesAsync(CancellationToken ct)
        {
            // "%gd" would print a date when log.date is configured, so number the entries ourselves.
            GitResult result = await TryReadAsync(ct, "stash", "list", "-z", "--format=" + LogFormat).ConfigureAwait(false);
            if (result.ExitCode != 0) return Array.Empty<Stash>();
            return ParseLog(result.Text).Select((c, i) => new Stash("stash@{" + i + "}",
                new Commit(c.Hash, c.Parents.Take(1).ToArray(), c.Author, c.Email, c.Date, c.Subject, CommitKind.Stash))).ToList();
        }

        private OperationInProgress ReadOperation()
        {
            if (Directory.Exists(Path.Combine(GitDir, "rebase-merge")) || Directory.Exists(Path.Combine(GitDir, "rebase-apply"))) return OperationInProgress.Rebase;
            if (File.Exists(Path.Combine(GitDir, "MERGE_HEAD"))) return OperationInProgress.Merge;
            if (File.Exists(Path.Combine(GitDir, "CHERRY_PICK_HEAD"))) return OperationInProgress.CherryPick;
            if (File.Exists(Path.Combine(GitDir, "REVERT_HEAD"))) return OperationInProgress.Revert;
            return OperationInProgress.None;
        }

        // Fields and records are separated by NUL, the only character that a commit message cannot contain.
        private const string LogFormat = "%H%x00%P%x00%an%x00%ae%x00%ct%x00%s";
        private const int LogFieldCount = 6;

        /// <summary>Reads one page of the history that is reachable from the given commits.</summary>
        internal async Task<List<Commit>> ReadLogAsync(IEnumerable<string> tips, int skip, int count, HistoryOptions options, CancellationToken ct)
        {
            var args = new List<string> { "log", "-z", "--format=" + LogFormat, "--skip=" + skip, "--max-count=" + count, options.TopologicalOrder ? "--topo-order" : "--date-order" };
            if (options.FirstParentOnly) args.Add("--first-parent");
            args.Add("--stdin"); // thousands of refs do not fit in a Windows command line
            string text = await ReadAsync(ct, args, string.Join("\n", tips) + "\n").ConfigureAwait(false);
            return ParseLog(text);
        }

        internal static List<Commit> ParseLog(string text)
        {
            string[] f = text.Split('\0');
            var commits = new List<Commit>(f.Length / LogFieldCount);
            for (int i = 0; i + LogFieldCount <= f.Length; i += LogFieldCount)
            {
                commits.Add(new Commit(f[i], Words(f[i + 1]), f[i + 2], f[i + 3], FromUnix(f[i + 4]), f[i + 5].Replace('\r', ' ')));
            }
            return commits;
        }

        public async Task<CommitDetails> ReadDetailsAsync(string commit, CancellationToken ct = default)
        {
            string text = await ReadAsync(ct, "show", "-s", "--format=%H%x00%P%x00%an%x00%ae%x00%at%x00%cn%x00%ce%x00%ct%x00%B", commit).ConfigureAwait(false);
            string[] f = text.Split('\0');
            return new CommitDetails(f[0], Words(f[1]), f[2], f[3], FromUnix(f[4]), f[5], f[6], FromUnix(f[7]), f[8].Trim());
        }

        /// <summary>
        /// Lists the files that differ. A null <paramref name="from"/> means an empty tree,
        /// a null <paramref name="to"/> means the working tree.
        /// </summary>
        public async Task<List<FileChange>> ReadChangesAsync(string? from, string? to, CancellationToken ct = default)
        {
            if (from == null) from = (await ReadAsync(ct, "hash-object", "-t", "tree", "--stdin").ConfigureAwait(false)).Trim();
            string[] range = to == null ? new[] { from, "--" } : new[] { from, to, "--" };
            Task<string> names = ReadAsync(ct, new[] { "diff", "--no-ext-diff", "-z", "-M", "--name-status" }.Concat(range), null);
            Task<string> counts = ReadAsync(ct, new[] { "diff", "--no-ext-diff", "-z", "-M", "--numstat" }.Concat(range), null);
            await Task.WhenAll(names, counts).ConfigureAwait(false);
            List<FileChange> changes = ParseChanges(names.Result, ParseCounts(counts.Result));
            if (to == null)
            {
                List<FileChange> status = await ReadStatusAsync(ct).ConfigureAwait(false);
                changes.AddRange(status.Where(s => s.Status == FileStatus.Untracked));
            }
            return changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<FileChange> ParseChanges(string text, Dictionary<string, (int?, int?)> counts)
        {
            var changes = new List<FileChange>();
            string[] f = text.Split('\0');
            for (int i = 0; i + 1 < f.Length;)
            {
                char code = f[i++][0];
                string oldPath = f[i++];
                string path = code == 'R' || code == 'C' ? f[i++] : oldPath;
                counts.TryGetValue(path, out (int? Added, int? Deleted) count);
                FileStatus status;
                switch (code)
                {
                    case 'A': status = FileStatus.Added; break;
                    case 'D': status = FileStatus.Deleted; break;
                    case 'R': status = FileStatus.Renamed; break;
                    case 'C': status = FileStatus.Copied; break;
                    case 'T': status = FileStatus.TypeChanged; break;
                    case 'U': status = FileStatus.Conflicted; break;
                    default: status = FileStatus.Modified; break;
                }
                // During a conflict git lists the file twice, as unmerged and as modified.
                if (changes.Count > 0 && changes[changes.Count - 1].Path == path) continue;
                changes.Add(new FileChange(path, oldPath, status, count.Added, count.Deleted));
            }
            return changes;
        }

        private static Dictionary<string, (int?, int?)> ParseCounts(string text)
        {
            var counts = new Dictionary<string, (int?, int?)>(StringComparer.Ordinal);
            string[] f = text.Split('\0');
            for (int i = 0; i < f.Length && f[i].Length > 0; i++)
            {
                string[] parts = f[i].Split(new[] { '\t' }, 3);
                string path = parts[2];
                if (path.Length == 0) { path = f[i + 2]; i += 2; } // a rename: the old and new paths follow
                counts[path] = (Count(parts[0]), Count(parts[1]));
            }
            return counts;

            int? Count(string value) => value == "-" ? (int?)null : int.Parse(value, CultureInfo.InvariantCulture);
        }

        private async Task<List<FileChange>> ReadStatusAsync(CancellationToken ct)
        {
            string text = await ReadAsync(ct, "status", "--porcelain", "-z", "--untracked-files=all").ConfigureAwait(false);
            var changes = new List<FileChange>();
            string[] f = text.Split('\0');
            for (int i = 0; i < f.Length && f[i].Length > 3; i++)
            {
                string code = f[i].Substring(0, 2), path = f[i].Substring(3), oldPath = path;
                if (code.IndexOf('R') >= 0 || code.IndexOf('C') >= 0) oldPath = f[++i];
                changes.Add(new FileChange(path, oldPath, code == "??" ? FileStatus.Untracked : FileStatus.Modified));
            }
            return changes;
        }

        /// <summary>Reads a file as a checkout would write it, with line endings and LFS filters applied.</summary>
        public async Task<byte[]> ReadFileAsync(string commit, string path, CancellationToken ct = default)
        {
            GitResult result = await _git.RunAsync(Root, new[] { "cat-file", "--filters", commit + ":" + path }, true, null, ct).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new GitException(result.Error.Trim(), result.ExitCode);
            return result.Output;
        }

        public string FullPath(string path) => Path.Combine(Root, path.Replace('/', '\\'));

        private Task<string> ReadAsync(CancellationToken ct, params string[] args) => ReadAsync(ct, args, null);

        private async Task<string> ReadAsync(CancellationToken ct, IEnumerable<string> args, string? input)
        {
            GitResult result = await _git.RunAsync(Root, CommonArgs.Concat(args), true, input, ct).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new GitException(result.Error.Trim(), result.ExitCode);
            return result.Text;
        }

        private Task<GitResult> TryReadAsync(CancellationToken ct, params string[] args) => _git.RunAsync(Root, CommonArgs.Concat(args), true, null, ct);

        private static string[] Lines(string text) => text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        private static string[] Words(string text) => text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        private static string? StripPrefix(string? text, string prefix) => text != null && text.StartsWith(prefix, StringComparison.Ordinal) ? text.Substring(prefix.Length) : text;
        private static DateTimeOffset FromUnix(string seconds) =>
            long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long s) && s > -62135596800 && s < 253402300800
                ? DateTimeOffset.FromUnixTimeSeconds(s).ToLocalTime() : DateTimeOffset.FromUnixTimeSeconds(0);
    }
}
