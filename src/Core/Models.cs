using System;
using System.Collections.Generic;
using System.Linq;

namespace GitGraph.Core
{
    public enum RefKind { LocalBranch, RemoteBranch, Tag, Stash }

    /// <summary>A branch, remote branch, tag or stash pointing at a commit.</summary>
    public sealed class GitRef
    {
        public GitRef(RefKind kind, string fullName, string name, string commit, bool isCurrent = false,
            string? remote = null, string? upstream = null, bool annotated = false)
        {
            Kind = kind; FullName = fullName; Name = name; Commit = commit; IsCurrent = isCurrent;
            Remote = remote; Upstream = upstream; Annotated = annotated;
        }

        public RefKind Kind { get; }
        /// <summary>Unambiguous name, such as refs/heads/main. A stash uses its selector, stash@{0}.</summary>
        public string FullName { get; }
        public string Name { get; }
        public string Commit { get; }
        public bool IsCurrent { get; }
        /// <summary>For a remote branch, the remote it belongs to.</summary>
        public string? Remote { get; }
        /// <summary>For a local branch, the full name of its upstream.</summary>
        public string? Upstream { get; }
        public bool Annotated { get; }
        /// <summary>For a remote branch, its name on the remote.</summary>
        public string BranchOnRemote => Remote == null ? Name : Name.Substring(Remote.Length + 1);
    }

    public enum CommitKind { Commit, Stash, Uncommitted }

    public sealed class Commit
    {
        /// <summary>Identifier of the row that represents the working tree.</summary>
        public const string UncommittedHash = "*";

        public Commit(string hash, IReadOnlyList<string> parents, string author, string email,
            DateTimeOffset date, string subject, CommitKind kind = CommitKind.Commit)
        {
            Hash = hash; Parents = parents; Author = author; Email = email; Date = date; Subject = subject; Kind = kind;
        }

        public string Hash { get; }
        public IReadOnlyList<string> Parents { get; }
        public string Author { get; }
        public string Email { get; }
        public DateTimeOffset Date { get; }
        public string Subject { get; }
        public CommitKind Kind { get; }
        public bool IsMerge => Kind == CommitKind.Commit && Parents.Count > 1;
        public string ShortHash => Hash.Length > 8 ? Hash.Substring(0, 8) : Hash;
    }

    public sealed class Stash
    {
        public Stash(string selector, Commit commit) { Selector = selector; Commit = commit; }
        public string Selector { get; }
        /// <summary>The stash commit; its only listed parent is the commit it was made on.</summary>
        public Commit Commit { get; }
        public string BaseHash => Commit.Parents[0];
    }

    public enum OperationInProgress { None, Merge, Rebase, CherryPick, Revert }

    /// <summary>Everything about a repository, except its history, at one moment.</summary>
    public sealed class RepoSnapshot
    {
        public RepoSnapshot(string? headCommit, string? headBranch, IReadOnlyList<GitRef> refs, IReadOnlyList<Stash> stashes,
            IReadOnlyList<string> remotes, int uncommittedCount, OperationInProgress operation, int? ahead, int? behind)
        {
            HeadCommit = headCommit; HeadBranch = headBranch; Refs = refs; Stashes = stashes; Remotes = remotes;
            UncommittedCount = uncommittedCount; Operation = operation; Ahead = ahead; Behind = behind;
        }

        public string? HeadCommit { get; }
        /// <summary>Short name of the current branch, or null when HEAD is detached.</summary>
        public string? HeadBranch { get; }
        public IReadOnlyList<GitRef> Refs { get; }
        public IReadOnlyList<Stash> Stashes { get; }
        public IReadOnlyList<string> Remotes { get; }
        public int UncommittedCount { get; }
        public OperationInProgress Operation { get; }
        public int? Ahead { get; }
        public int? Behind { get; }

        /// <summary>Two snapshots with the same fingerprint produce the same graph.</summary>
        public string Fingerprint => string.Join("\n",
            new[] { HeadCommit ?? "", HeadBranch ?? "", UncommittedCount > 0 ? "dirty" : "clean" }
                .Concat(Refs.Select(r => r.FullName + " " + r.Commit + " " + r.Upstream))
                .Concat(Stashes.Select(s => s.Selector + " " + s.Commit.Hash)));
    }

    public enum FileStatus { Added, Modified, Deleted, Renamed, Copied, TypeChanged, Untracked, Conflicted }

    public sealed class FileChange
    {
        public FileChange(string path, string oldPath, FileStatus status, int? additions = null, int? deletions = null)
        {
            Path = path; OldPath = oldPath; Status = status; Additions = additions; Deletions = deletions;
        }

        public string Path { get; }
        public string OldPath { get; }
        public FileStatus Status { get; }
        /// <summary>Null for a binary or untracked file.</summary>
        public int? Additions { get; }
        public int? Deletions { get; }
    }

    public sealed class CommitDetails
    {
        public CommitDetails(string hash, IReadOnlyList<string> parents, string author, string authorEmail, DateTimeOffset authorDate,
            string committer, string committerEmail, DateTimeOffset commitDate, string message)
        {
            Hash = hash; Parents = parents; Author = author; AuthorEmail = authorEmail; AuthorDate = authorDate;
            Committer = committer; CommitterEmail = committerEmail; CommitDate = commitDate; Message = message;
        }

        public string Hash { get; }
        public IReadOnlyList<string> Parents { get; }
        public string Author { get; }
        public string AuthorEmail { get; }
        public DateTimeOffset AuthorDate { get; }
        public string Committer { get; }
        public string CommitterEmail { get; }
        public DateTimeOffset CommitDate { get; }
        public string Message { get; }
    }

    public sealed class HistoryOptions
    {
        public bool ShowRemoteBranches { get; set; } = true;
        public bool ShowTags { get; set; } = true;
        public bool ShowStashes { get; set; } = true;
        public bool FirstParentOnly { get; set; }
        public bool TopologicalOrder { get; set; }
        /// <summary>Full ref names to show, or null for all of them.</summary>
        public IReadOnlyCollection<string>? RefFilter { get; set; }
    }
}
