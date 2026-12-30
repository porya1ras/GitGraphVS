using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using GitGraph.Core;

namespace GitGraph.UI
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public sealed class RowViewModel : Observable
    {
        private string _subject;
        private bool _isMatch;

        public RowViewModel(HistoryRow row, int uncommittedCount)
        {
            Row = row;
            _subject = row.Commit.Subject;
            if (row.Commit.Kind == CommitKind.Uncommitted) SetUncommittedCount(uncommittedCount);
        }

        public HistoryRow Row { get; }
        public Commit Commit => Row.Commit;
        public IReadOnlyList<GitRef> Refs => Row.Refs;
        public bool IsHead => Row.IsHead;
        public bool IsUncommitted => Commit.Kind == CommitKind.Uncommitted;
        public string Subject { get => _subject; private set => Set(ref _subject, value); }
        public bool IsMatch { get => _isMatch; set => Set(ref _isMatch, value); }
        public string Author => Commit.Author;
        public string Hash => IsUncommitted ? "" : Commit.ShortHash;
        public string Date => IsUncommitted ? "" : Commit.Date.ToString("g", CultureInfo.CurrentCulture);
        public string Name => string.Join(", ", new[] { Subject, Author, Date }.Concat(Refs.Select(r => r.Name)).Where(t => t.Length > 0)); // for screen readers

        public void SetUncommittedCount(int count) => Subject = "Uncommitted changes (" + count + ")";

        public bool Matches(string text) =>
            Contains(Subject, text) || Contains(Author, text) || Contains(Commit.Email, text)
            || !IsUncommitted && Commit.Hash.StartsWith(text, StringComparison.OrdinalIgnoreCase) || Refs.Any(r => Contains(r.Name, text));

        private static bool Contains(string value, string text) => value.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    public sealed class FileViewModel
    {
        public FileViewModel(FileChange change) => Change = change;
        public FileChange Change { get; }
        public string Letter => Change.Status == FileStatus.Untracked ? "?" : Change.Status == FileStatus.Conflicted ? "!" : Change.Status.ToString().Substring(0, 1);
        public string Path => Change.OldPath == Change.Path ? Change.Path : Change.OldPath + " → " + Change.Path;
        public string Added => Change.Additions > 0 ? "+" + Change.Additions : "";
        public string Deleted => Change.Deletions > 0 ? "−" + Change.Deletions : "";
        public string Tip => Change.Status + ": " + Path;
    }

    /// <summary>What the lower pane shows: one commit, the working tree, or the difference between two rows.</summary>
    public sealed class DetailsViewModel
    {
        public DetailsViewModel(string title, string info, string message, string? from, string? to, IReadOnlyList<FileChange> files)
        {
            Title = title; Info = info; Message = message; From = from; To = to;
            Files = files.Select(f => new FileViewModel(f)).ToList();
        }

        public string Title { get; }
        public string Info { get; }
        public string Message { get; }
        /// <summary>The older side; null for an empty tree.</summary>
        public string? From { get; }
        /// <summary>The newer side; null for the working tree.</summary>
        public string? To { get; }
        public IReadOnlyList<FileViewModel> Files { get; }
        public string Summary => Files.Count == 1 ? "1 file changed" : Files.Count + " files changed";
    }

    public sealed class BranchFilterItem : Observable
    {
        private bool _isChecked;
        private readonly Action _changed;
        public BranchFilterItem(GitRef r, bool isChecked, Action changed) { Ref = r; _isChecked = isChecked; _changed = changed; }
        public GitRef Ref { get; }
        public string Name => Ref.Name;
        public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) _changed(); } }
        public void Clear() { _isChecked = false; Raise(nameof(IsChecked)); }
    }
}
