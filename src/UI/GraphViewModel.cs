using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GitGraph.Core;

namespace GitGraph.UI
{
    public sealed class GraphOptions
    {
        public int PageSize { get; set; } = 500;
        public bool TopologicalOrder { get; set; }
        public bool FetchPrune { get; set; }
    }

    /// <summary>State of the graph. All members are used on the UI thread; the git work runs elsewhere.</summary>
    public sealed class GraphViewModel : Observable, IDisposable
    {
        private readonly SynchronizationContext _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create this on the UI thread.");
        private GitRunner? _git;
        private GitRepository? _repo;
        private RepoSnapshot? _snapshot;
        private RepoWatcher? _watcher;
        private History? _history;
        private CancellationTokenSource _loadCancel = new CancellationTokenSource(), _detailsCancel = new CancellationTokenSource(), _searchCancel = new CancellationTokenSource(), _pageCancel = new CancellationTokenSource();
        private Task? _pageLoad;
        private ObservableCollection<RowViewModel> _rows = new ObservableCollection<RowViewModel>();
        private IReadOnlyList<GitRepository> _repos = Array.Empty<GitRepository>();
        private HashSet<string> _filter = new HashSet<string>(StringComparer.Ordinal);
        private DetailsViewModel? _details;
        private string? _error, _notice = "Open a solution or folder that is in a git repository.";
        private string _searchText = "", _searchStatus = "";
        private int _busy;
        private bool _showRemotes = true, _showTags = true, _showStashes = true, _firstParent, _disposed;

        public GraphOptions Options { get; set; } = new GraphOptions();

        /// <summary>Raised when <see cref="Rows"/> is replaced, so that the view can restore its position.</summary>
        public event Action? RowsReplaced;

        public ObservableCollection<RowViewModel> Rows { get => _rows; private set => Set(ref _rows, value); }
        public ObservableCollection<BranchFilterItem> Branches { get; } = new ObservableCollection<BranchFilterItem>();
        public GitRepository? Repo { get => _repo; private set { if (Set(ref _repo, value)) { Raise(nameof(RepoName)); Raise(nameof(HasRepo)); } } }
        public IReadOnlyList<GitRepository> Repos { get => _repos; private set => Set(ref _repos, value); }
        public RepoSnapshot? Snapshot { get => _snapshot; private set { if (Set(ref _snapshot, value)) Raise(null); } }
        public DetailsViewModel? Details { get => _details; private set { if (Set(ref _details, value)) Raise(nameof(HasDetails)); } }
        public bool HasDetails => Details != null;
        public bool HasRepo => Repo != null;
        public string RepoName => Repo?.Name ?? "No repository";
        public string? Error { get => _error; set => Set(ref _error, value); }
        public string? Notice { get => _notice; private set => Set(ref _notice, value); }
        public bool IsBusy => _busy > 0;
        public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) ApplySearch(); } }
        public string SearchStatus { get => _searchStatus; private set => Set(ref _searchStatus, value); }
        public bool ShowRemotes { get => _showRemotes; set { if (Set(ref _showRemotes, value)) Reload(); } }
        public bool ShowTags { get => _showTags; set { if (Set(ref _showTags, value)) Reload(); } }
        public bool ShowStashes { get => _showStashes; set { if (Set(ref _showStashes, value)) Reload(); } }
        public bool FirstParent { get => _firstParent; set { if (Set(ref _firstParent, value)) Reload(); } }
        public string FilterText => _filter.Count == 0 ? "All branches" : _filter.Count == 1 ? Branches.FirstOrDefault(b => b.IsChecked)?.Name ?? "1 branch" : _filter.Count + " branches";
        public bool HasMore => _history != null && !_history.IsComplete;
        public string? OperationText => Snapshot == null || Snapshot.Operation == OperationInProgress.None ? null
            : "A " + (Snapshot.Operation == OperationInProgress.CherryPick ? "cherry-pick" : Snapshot.Operation.ToString().ToLowerInvariant()) + " is in progress. Resolve and stage any conflicts, then continue.";

        public string HeadText
        {
            get
            {
                if (Snapshot == null) return "";
                string text = Snapshot.HeadBranch ?? (Snapshot.HeadCommit != null ? "detached at " + Snapshot.HeadCommit.Substring(0, 8) : "");
                if (Snapshot.Ahead > 0) text += "  ↑" + Snapshot.Ahead;
                if (Snapshot.Behind > 0) text += "  ↓" + Snapshot.Behind;
                return text;
            }
        }

        // Choosing a repository

        /// <summary>Shows the repository of a folder, or nothing for null. Keeps the current one if the folder still contains it.</summary>
        public Task OpenFolderAsync(GitRunner? git, string? folder) => GuardAsync(async () =>
        {
            _git = git;
            if (git == null) { Clear("git.exe was not found. Install Git or set its path in Tools > Options > Git Graph."); return; }
            if (folder == null) { Clear("Open a solution or folder that is in a git repository."); return; }
            List<GitRepository> repos = await RepoFinder.FindAsync(git, folder);
            Repos = repos;
            if (repos.Count == 0) { Clear("There is no git repository in " + folder); return; }
            await UseAsync(repos.FirstOrDefault(r => r.Root == Repo?.Root) ?? repos[0]);
        });

        public Task AddFolderAsync(string folder) => GuardAsync(async () =>
        {
            GitRepository? repo = _git == null ? null : await GitRepository.OpenAsync(_git, folder);
            if (repo == null) throw new GitException("There is no git repository in " + folder);
            GitRepository? known = Repos.FirstOrDefault(r => string.Equals(r.Root, repo.Root, StringComparison.OrdinalIgnoreCase));
            if (known == null) Repos = Repos.Concat(new[] { repo }).ToList();
            await UseAsync(known ?? repo);
        });

        public Task SelectRepoAsync(GitRepository repo) => GuardAsync(() => UseAsync(repo));

        private async Task UseAsync(GitRepository repo)
        {
            _watcher?.Dispose();
            _watcher = null;
            if (Repo?.Root != repo.Root) { _filter = new HashSet<string>(StringComparer.Ordinal); Details = null; }
            Repo = repo;
            Notice = null;
            if (_disposed) return;
            _watcher = new RepoWatcher(repo, () => Post(() => RefreshAsync(false)), () => Post(UpdateUncommittedAsync));
            await LoadAsync(true);
        }

        private void Clear(string notice)
        {
            _watcher?.Dispose();
            _watcher = null;
            Restart(ref _loadCancel);
            Restart(ref _detailsCancel);
            Restart(ref _pageCancel);
            Repo = null; Snapshot = null; Details = null; _history = null;
            Branches.Clear();
            Rows = new ObservableCollection<RowViewModel>();
            Notice = notice;
        }

        // Loading the graph

        public Task RefreshAsync(bool force) => GuardAsync(() => LoadAsync(force));

        private void Reload() => _ = RefreshAsync(true);

        private async Task LoadAsync(bool force)
        {
            GitRepository? repo = Repo;
            if (repo == null) return;
            // Cancelling the previous load stops its git processes, so quick successive refreshes do not pile up.
            CancellationToken ct = Restart(ref _loadCancel);
            RepoSnapshot snapshot = await repo.ReadSnapshotAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!force && _history != null && snapshot.Fingerprint == Snapshot?.Fingerprint)
            {
                Snapshot = snapshot;
                Rows.FirstOrDefault(r => r.IsUncommitted)?.SetUncommittedCount(snapshot.UncommittedCount);
                return;
            }

            _filter.IntersectWith(snapshot.Refs.Select(r => r.FullName)); // forget deleted branches
            var history = new History(repo, snapshot, new HistoryOptions
            {
                ShowRemoteBranches = ShowRemotes, ShowTags = ShowTags, ShowStashes = ShowStashes, FirstParentOnly = FirstParent,
                TopologicalOrder = Options.TopologicalOrder, RefFilter = _filter.Count == 0 ? null : _filter.ToArray(),
            });
            // Load as much as was shown before, so that the view can stay where it is.
            List<HistoryRow> rows = await history.LoadNextAsync(Math.Max(Options.PageSize, Rows.Count), ct);
            ct.ThrowIfCancellationRequested();

            Restart(ref _pageCancel); // only now: a refresh that finds nothing new must not interrupt a page that is loading
            _pageLoad = null;
            _history = history;
            Branches.Clear();
            foreach (GitRef r in snapshot.Refs.Where(r => r.Kind != RefKind.Tag)) Branches.Add(new BranchFilterItem(r, _filter.Contains(r.FullName), OnFilterChanged));
            Rows = new ObservableCollection<RowViewModel>(rows.Select(r => new RowViewModel(r, snapshot.UncommittedCount)));
            Notice = rows.Count == 0 ? "This repository has no commits yet." : null;
            Snapshot = snapshot;
            ApplySearch();
            RowsReplaced?.Invoke();
        }

        /// <summary>Adds the next page below the rows that are already there.</summary>
        public Task LoadMoreAsync()
        {
            if (_pageLoad != null && !_pageLoad.IsCompleted) return _pageLoad;
            return _pageLoad = GuardAsync(async () =>
            {
                History? history = _history;
                if (history == null || history.IsComplete) return;
                List<HistoryRow> rows = await history.LoadNextAsync(Options.PageSize, _pageCancel.Token);
                if (history != _history) return;
                foreach (HistoryRow row in rows) Rows.Add(new RowViewModel(row, 0) { IsMatch = false });
                ApplySearch();
                Raise(nameof(HasMore));
            });
        }

        private Task UpdateUncommittedAsync() => GuardAsync(async () =>
        {
            GitRepository? repo = Repo;
            RepoSnapshot? snapshot = Snapshot;
            if (repo == null || snapshot == null) return;
            int count = await repo.CountUncommittedAsync(_loadCancel.Token);
            if (repo != Repo || snapshot != Snapshot) return;
            if (count > 0 != snapshot.UncommittedCount > 0) await LoadAsync(false);
            else Rows.FirstOrDefault(r => r.IsUncommitted)?.SetUncommittedCount(count);
        });

        // Branch filter

        private void OnFilterChanged()
        {
            _filter = new HashSet<string>(Branches.Where(b => b.IsChecked).Select(b => b.Ref.FullName), StringComparer.Ordinal);
            Raise(nameof(FilterText));
            Reload();
        }

        public void ClearFilter()
        {
            foreach (BranchFilterItem item in Branches) item.Clear();
            OnFilterChanged();
        }

        public void ShowOnly(GitRef r)
        {
            _filter = new HashSet<string>(StringComparer.Ordinal) { r.FullName };
            Reload();
        }

        // Search

        private void ApplySearch()
        {
            string text = SearchText.Trim();
            foreach (RowViewModel row in Rows) row.IsMatch = text.Length > 0 && row.Matches(text);
            SearchStatus = text.Length == 0 ? "" : Rows.Count(r => r.IsMatch) + (HasMore ? "+" : "") + " found";
        }

        /// <summary>Finds the next match after a row, loading older commits as needed. Returns null when there is none.</summary>
        public async Task<RowViewModel?> FindAsync(RowViewModel? current, bool backwards)
        {
            if (SearchText.Trim().Length == 0) return null;
            CancellationToken ct = Restart(ref _searchCancel);
            int index = current == null ? -1 : Rows.IndexOf(current);
            if (backwards)
            {
                for (int i = index - 1; i >= 0; i--) if (Rows[i].IsMatch) return Rows[i];
                return null;
            }
            for (int i = index + 1; ; i++)
            {
                while (i >= Rows.Count)
                {
                    if (!HasMore) return null;
                    ObservableCollection<RowViewModel> rows = Rows;
                    int before = rows.Count;
                    SearchStatus = "Searching older commits…";
                    await LoadMoreAsync();
                    if (ct.IsCancellationRequested) return null;
                    if (rows != Rows)
                    {
                        // The graph was refreshed in the meantime; continue from the same commit in the new rows.
                        string? last = rows.LastOrDefault()?.Commit.Hash;
                        i = Math.Max(0, Rows.ToList().FindIndex(r => r.Commit.Hash == last) + 1);
                    }
                    else if (Rows.Count <= before) { ApplySearch(); return null; } // loading failed
                }
                if (Rows[i].IsMatch) return Rows[i];
            }
        }

        // Details

        /// <summary>Shows the details of the selected rows: one row by itself, or two compared with each other.</summary>
        public Task ShowDetailsAsync(IReadOnlyList<RowViewModel> selection) => GuardAsync(async () =>
        {
            CancellationToken ct = Restart(ref _detailsCancel);
            GitRepository? repo = Repo;
            if (repo == null || selection.Count == 0) return;
            await Task.Delay(80, ct); // moving quickly through the list should not start git for every row
            if (selection.Count > 1)
            {
                RowViewModel[] ends = selection.OrderBy(r => Rows.IndexOf(r)).ToArray();
                RowViewModel newer = ends[0], older = ends[ends.Length - 1];
                string? to = newer.IsUncommitted ? null : newer.Commit.Hash;
                List<FileChange> files = await repo.ReadChangesAsync(older.Commit.Hash, to, ct);
                ct.ThrowIfCancellationRequested();
                Details = new DetailsViewModel("Comparing two commits", $"{older.Hash}  {older.Subject}\n{(newer.IsUncommitted ? "Working tree" : newer.Hash + "  " + newer.Subject)}", "", older.Commit.Hash, to, files);
                return;
            }

            RowViewModel row = selection[0];
            if (row.IsUncommitted)
            {
                string? head = row.Commit.Parents.FirstOrDefault();
                List<FileChange> files = await repo.ReadChangesAsync(head, null, ct);
                ct.ThrowIfCancellationRequested();
                Details = new DetailsViewModel("Uncommitted changes", "", "", head, null, files);
                return;
            }
            // For a merge, and for a stash, compare with the first parent.
            string? parent = row.Commit.Parents.FirstOrDefault();
            Task<CommitDetails> details = repo.ReadDetailsAsync(row.Commit.Hash, ct);
            Task<List<FileChange>> changes = repo.ReadChangesAsync(parent, row.Commit.Hash, ct);
            await Task.WhenAll(details, changes);
            ct.ThrowIfCancellationRequested();
            CommitDetails d = details.Result;
            string info = "Commit:  " + d.Hash + "\nParents:  " + (d.Parents.Count == 0 ? "none" : string.Join(", ", d.Parents.Select(p => p.Substring(0, 8))))
                + $"\nAuthor:  {d.Author} <{d.AuthorEmail}>, {d.AuthorDate:g}";
            if (d.Committer != d.Author || d.CommitDate != d.AuthorDate) info += $"\nCommitter:  {d.Committer} <{d.CommitterEmail}>, {d.CommitDate:g}";
            Details = new DetailsViewModel(row.Subject, info, d.Message, parent, d.Hash, changes.Result);
        });

        public void CloseDetails() { Restart(ref _detailsCancel); Details = null; }

        // Files

        /// <summary>Writes one side of a comparison to a temporary file. A side that does not exist becomes an empty file.</summary>
        public async Task<string> ExportAsync(string? commit, string path, bool exists)
        {
            byte[] content = commit != null && exists ? await Repo!.ReadFileAsync(commit, path) : Array.Empty<byte>();
            string folder = Path.Combine(Path.GetTempPath(), "GitGraphVS-files", Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, Path.GetFileName(path.Replace('/', '\\')));
            File.WriteAllBytes(file, content);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            return file;
        }

        // Plumbing

        /// <summary>Runs a git action, then refreshes whether or not it succeeded: a conflict also changes the repository.</summary>
        public Task RunActionAsync(Func<Task> action) => GuardAsync(async () =>
        {
            Error = null;
            try { await action(); }
            finally { await RefreshAsync(false); }
        });

        /// <summary>Runs work that may fail; the failure is shown in the view instead of being lost or crashing the application.</summary>
        public async Task GuardAsync(Func<Task> work)
        {
            _busy++;
            Raise(nameof(IsBusy));
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!_disposed) Error = e.Message; }
            finally { _busy--; Raise(nameof(IsBusy)); }
        }

        private void Post(Func<Task> work) => _ui.Post(_ => { if (!_disposed) _ = work(); }, null);

        private static CancellationToken Restart(ref CancellationTokenSource source)
        {
            source.Cancel();
            source = new CancellationTokenSource();
            return source.Token;
        }

        public void Dispose()
        {
            _disposed = true;
            _watcher?.Dispose();
            _loadCancel.Cancel();
            _detailsCancel.Cancel();
            _searchCancel.Cancel();
            _pageCancel.Cancel();
        }
    }
}
