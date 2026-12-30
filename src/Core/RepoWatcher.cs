using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace GitGraph.Core
{
    /// <summary>
    /// Reports changes to a repository. Changes to refs and changes to files are separate events,
    /// because editing a file only affects the count of uncommitted changes.
    /// </summary>
    public sealed class RepoWatcher : IDisposable
    {
        private static readonly string[] GitFiles = { "HEAD", "index", "packed-refs", "config", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "ORIG_HEAD", "FETCH_HEAD" };
        private static readonly string[] IgnoredFolders = { ".git", ".vs", "node_modules", "bin", "obj" };

        private readonly string _root;
        private readonly FileSystemWatcher[] _watchers;
        private readonly Debouncer _git, _files;

        public RepoWatcher(GitRepository repo, Action gitChanged, Action filesChanged)
        {
            _root = repo.Root;
            _git = new Debouncer(gitChanged, 400, 2000);
            _files = new Debouncer(filesChanged, 1000, 5000);
            // The git folders are watched by their real location, which is not under the root in a linked worktree or submodule.
            _watchers = new[] { repo.GitDir, repo.CommonDir }.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(dir => Watch(dir, path => { if (IsRelevantGitFile(dir, path)) _git.Trigger(); }, _git))
                .Concat(new[] { Watch(_root, path => { if (IsRelevantFile(path)) _files.Trigger(); }, _files) }).ToArray();
        }

        private static FileSystemWatcher Watch(string folder, Action<string> changed, Debouncer onOverflow)
        {
            var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, InternalBufferSize = 65536 };
            watcher.Changed += (s, e) => changed(e.FullPath);
            watcher.Created += (s, e) => changed(e.FullPath);
            watcher.Deleted += (s, e) => changed(e.FullPath);
            watcher.Renamed += (s, e) => { changed(e.OldFullPath); changed(e.FullPath); };
            watcher.Error += (s, e) => onOverflow.Trigger(); // events were lost, so assume something changed
            watcher.EnableRaisingEvents = true;
            return watcher;
        }

        internal static bool IsRelevantGitFile(string gitDir, string path)
        {
            string relative = path.Substring(gitDir.Length).TrimStart('\\');
            if (relative.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
            return GitFiles.Contains(relative) || relative.StartsWith(@"refs\", StringComparison.Ordinal) || relative.StartsWith("rebase-", StringComparison.Ordinal);
        }

        private bool IsRelevantFile(string path) =>
            !path.Substring(_root.Length).Split('\\').Any(part => IgnoredFolders.Contains(part, StringComparer.OrdinalIgnoreCase));

        public void Dispose()
        {
            foreach (FileSystemWatcher watcher in _watchers) watcher.Dispose();
            _git.Dispose();
            _files.Dispose();
        }

        /// <summary>Waits for a quiet moment, but never longer than a limit, so constant activity cannot hold it off forever.</summary>
        private sealed class Debouncer : IDisposable
        {
            private readonly object _lock = new object();
            private readonly Timer _timer;
            private readonly int _quiet, _limit;
            private DateTime? _first;
            private bool _disposed;

            public Debouncer(Action action, int quiet, int limit)
            {
                _quiet = quiet; _limit = limit;
                _timer = new Timer(_ =>
                {
                    lock (_lock) { if (_disposed) return; _first = null; }
                    action();
                });
            }

            public void Trigger()
            {
                lock (_lock)
                {
                    if (_disposed) return;
                    DateTime now = DateTime.UtcNow;
                    if (_first == null) _first = now;
                    double left = _limit - (now - _first.Value).TotalMilliseconds;
                    _timer.Change((int)Math.Max(0, Math.Min(_quiet, left)), Timeout.Infinite);
                }
            }

            public void Dispose() { lock (_lock) _disposed = true; _timer.Dispose(); }
        }
    }
}
