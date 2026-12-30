using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitGraph.Core
{
    public sealed class HistoryRow
    {
        public HistoryRow(Commit commit, GraphRow graph, IReadOnlyList<GitRef> refs, bool isHead, Stash? stash)
        {
            Commit = commit; Graph = graph; Refs = refs; IsHead = isHead; Stash = stash;
        }

        public Commit Commit { get; }
        public GraphRow Graph { get; }
        public IReadOnlyList<GitRef> Refs { get; }
        public bool IsHead { get; }
        public Stash? Stash { get; }
    }

    /// <summary>
    /// The history of a snapshot, loaded page by page. The starting commits are fixed when it is created,
    /// so the pages always fit together even if a branch moves in between.
    /// </summary>
    public sealed class History
    {
        private readonly GitRepository _repo;
        private readonly HistoryOptions _options;
        private readonly GraphLayout _layout = new GraphLayout();
        private readonly HashSet<string> _tips = new HashSet<string>(StringComparer.Ordinal);
        private readonly ILookup<string, GitRef> _refs;
        private readonly ILookup<string, Stash> _stashes;
        private readonly RepoSnapshot _snapshot;
        private bool _started;
        private int _loaded;

        public History(GitRepository repo, RepoSnapshot snapshot, HistoryOptions options)
        {
            _repo = repo; _snapshot = snapshot; _options = options;
            IReadOnlyCollection<string>? filter = options.RefFilter;
            GitRef[] visible = snapshot.Refs.Where(r => filter != null
                ? filter.Contains(r.FullName)
                : r.Kind == RefKind.LocalBranch || r.Kind == RefKind.RemoteBranch && options.ShowRemoteBranches || r.Kind == RefKind.Tag && options.ShowTags).ToArray();
            foreach (GitRef r in visible) _tips.Add(r.Commit);
            HeadIncluded = snapshot.HeadCommit != null && (filter == null || visible.Any(r => r.IsCurrent));
            if (HeadIncluded) _tips.Add(snapshot.HeadCommit!);

            Stash[] stashes = options.ShowStashes && filter == null ? snapshot.Stashes.ToArray() : Array.Empty<Stash>();
            foreach (Stash s in stashes) _tips.Add(s.BaseHash);
            _stashes = stashes.ToLookup(s => s.BaseHash);
            _refs = snapshot.Refs.Where(r => (options.ShowRemoteBranches || r.Kind != RefKind.RemoteBranch) && (options.ShowTags || r.Kind != RefKind.Tag))
                .OrderByDescending(r => r.IsCurrent).ThenBy(r => r.Kind).ToLookup(r => r.Commit);
            IsComplete = _tips.Count == 0;
        }

        public bool HeadIncluded { get; }
        public bool IsComplete { get; private set; }

        public async Task<List<HistoryRow>> LoadNextAsync(int count, CancellationToken ct = default)
        {
            List<Commit> commits = IsComplete ? new List<Commit>() : await _repo.ReadLogAsync(_tips, _loaded, count, _options, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested(); // past this point the layout changes, so either all of the page counts or none
            var rows = new List<HistoryRow>(commits.Count + 1);
            if (!_started)
            {
                _started = true;
                if (_snapshot.UncommittedCount > 0 && (HeadIncluded || _snapshot.HeadCommit == null))
                {
                    string[] parents = _snapshot.HeadCommit == null ? Array.Empty<string>() : new[] { _snapshot.HeadCommit };
                    AddRow(rows, new Commit(Commit.UncommittedHash, parents, "", "", DateTimeOffset.Now, "Uncommitted changes", CommitKind.Uncommitted), null);
                }
            }
            foreach (Commit commit in commits)
            {
                foreach (Stash stash in _stashes[commit.Hash]) AddRow(rows, stash.Commit, stash);
                AddRow(rows, commit, null);
            }
            _loaded += commits.Count;
            if (commits.Count < count) IsComplete = true;
            return rows;
        }

        private void AddRow(List<HistoryRow> rows, Commit commit, Stash? stash)
        {
            IReadOnlyList<string> parents = _options.FirstParentOnly ? commit.Parents.Take(1).ToArray() : commit.Parents;
            GraphRow graph = _layout.Add(commit.Hash, parents, commit.Kind != CommitKind.Commit);
            GitRef[] refs = stash != null
                ? new[] { new GitRef(RefKind.Stash, stash.Selector, stash.Selector, commit.Hash) }
                : _refs[commit.Hash].ToArray();
            rows.Add(new HistoryRow(commit, graph, refs, commit.Hash == _snapshot.HeadCommit, stash));
        }
    }
}
