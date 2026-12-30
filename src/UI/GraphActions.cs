using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GitGraph.Core;

namespace GitGraph.UI
{
    /// <summary>The menus of the graph, and the questions asked before an action runs.</summary>
    public sealed class GraphActions
    {
        private readonly GraphViewModel _model;
        private readonly IGraphHost _host;
        private readonly ResourceDictionary _theme;

        public GraphActions(GraphViewModel model, IGraphHost host, ResourceDictionary theme) { _model = model; _host = host; _theme = theme; }

        private GitRepository Repo => _model.Repo!;
        private RepoSnapshot Snapshot => _model.Snapshot!;
        private string HeadName => Snapshot.HeadBranch != null ? "'" + Snapshot.HeadBranch + "'" : "the detached HEAD";

        // Menus

        public IEnumerable<Control> RepoMenu()
        {
            foreach (GitRepository repo in _model.Repos)
            {
                MenuItem item = Item(repo.Name + "    " + repo.Root, () => _ = _model.SelectRepoAsync(repo));
                item.IsChecked = repo == _model.Repo;
                yield return item;
            }
            yield return Item("Open another repository…", () => { string? folder = _host.PickFolder(); if (folder != null) _ = _model.AddFolderAsync(folder); });
        }

        public IEnumerable<Control> ViewMenu()
        {
            yield return Toggle("Remote branches", _model.ShowRemotes, v => _model.ShowRemotes = v);
            yield return Toggle("Tags", _model.ShowTags, v => _model.ShowTags = v);
            yield return Toggle("Stashes", _model.ShowStashes, v => _model.ShowStashes = v);
            yield return Toggle("Follow first parent only", _model.FirstParent, v => _model.FirstParent = v);
        }

        public List<Control> RowMenu(RowViewModel row)
        {
            Commit commit = row.Commit;
            var items = new List<Control>();
            if (commit.Kind == CommitKind.Uncommitted)
            {
                items.Add(Item("Stash changes…", StashChanges));
                return items;
            }
            if (row.Row.Stash is Stash stash)
            {
                items.Add(Item("Apply stash…", () => RestoreStash(stash, false)));
                items.Add(Item("Pop stash…", () => RestoreStash(stash, true)));
                items.Add(Item("Create branch from stash…", () => AskName("Create branch from stash", $"Create a branch from {stash.Selector} and drop the stash.", "Create", "", name => Repo.BranchFromStashAsync(stash, name))));
                items.Add(Item("Drop stash…", () => Confirm("Drop stash", $"Permanently delete {stash.Selector} ({stash.Commit.Subject})?", "Drop", () => Repo.DropStashAsync(stash))));
                items.Add(new Separator());
                items.Add(Item("Copy commit hash", () => Copy(commit.Hash)));
                return items;
            }
            string label = commit.ShortHash;
            items.Add(Item("Create branch…", () => CreateBranch(commit)));
            items.Add(Item("Add tag…", () => CreateTag(commit)));
            items.Add(new Separator());
            items.Add(Item("Check out this commit…", () => Confirm("Check out commit", $"Check out {label}? HEAD will be detached: commits made there belong to no branch.", "Check out", () => Repo.SwitchDetachedAsync(commit.Hash))));
            items.Add(Item("Cherry-pick…", () => CherryPick(commit)));
            items.Add(Item("Revert…", () => Revert(commit)));
            items.Add(Item("Drop…", () => Confirm("Drop commit", $"Remove {label} from {HeadName}? The commits after it are rewritten.", "Drop", () => Repo.DropCommitAsync(commit.Hash))));
            items.Add(new Separator());
            items.Add(Item("Merge into current branch…", () => Merge(commit.Hash, "commit '" + label + "'")));
            items.Add(Item("Rebase current branch onto this…", () => Rebase(commit.Hash, label)));
            items.Add(Item("Reset current branch to this…", () => Reset(commit)));
            items.Add(new Separator());
            items.Add(Item("Copy commit hash", () => Copy(commit.Hash)));
            items.Add(Item("Copy subject", () => Copy(commit.Subject)));
            return items;
        }

        public List<Control> RefMenu(GitRef r)
        {
            var items = new List<Control>();
            if (r.Kind == RefKind.LocalBranch)
            {
                if (!r.IsCurrent) items.Add(Item("Switch to this branch", () => Switch(r)));
                items.Add(Item("Rename…", () => AskName("Rename branch", $"New name for '{r.Name}':", "Rename", r.Name, name => Repo.RenameBranchAsync(r.Name, name))));
                if (!r.IsCurrent) items.Add(Item("Delete…", () => DeleteBranch(r)));
                items.Add(Item("Push…", () => Push(r)));
            }
            else if (r.Kind == RefKind.RemoteBranch)
            {
                items.Add(Item("Check out as a local branch…", () => Switch(r)));
                if (r.Remote != null) items.Add(Item("Delete on the remote…", () => Confirm("Delete remote branch", $"Delete '{r.BranchOnRemote}' on '{r.Remote}'? This affects everyone who uses that repository.", "Delete", () => Repo.DeleteRemoteBranchAsync(r.Remote, r.BranchOnRemote))));
            }
            else
            {
                if (Snapshot.Remotes.Count > 0) items.Add(Item("Push tag…", () => PushTag(r)));
                items.Add(Item("Delete tag…", () => DeleteTag(r)));
            }
            if (!r.IsCurrent)
            {
                items.Add(new Separator());
                items.Add(Item("Merge into current branch…", () => Merge(r.FullName, (r.Kind == RefKind.Tag ? "tag '" : r.Kind == RefKind.RemoteBranch ? "remote-tracking branch '" : "branch '") + r.Name + "'")));
                items.Add(Item("Rebase current branch onto this…", () => Rebase(r.FullName, r.Name)));
            }
            items.Add(new Separator());
            if (r.Kind != RefKind.Tag) items.Add(Item("Show only this branch", () => _model.ShowOnly(r)));
            items.Add(Item("Copy name", () => Copy(r.Name)));
            return items;
        }

        public List<Control> FileMenu(DetailsViewModel details, FileChange file)
        {
            var items = new List<Control> { Item("Open diff", () => OpenDiff(details, file)) };
            if (details.To != null && file.Status != FileStatus.Deleted)
            {
                items.Add(Item("Open this revision", () => _ = _model.GuardAsync(async () => _host.OpenFile(await _model.ExportAsync(details.To, file.Path, true)))));
                items.Add(Item("Restore file to this revision…", () => Confirm("Restore file", $"Replace '{file.Path}' in the working tree with the version in {details.To.Substring(0, 8)}? Uncommitted changes to the file are lost.", "Restore", () => Repo.RestoreFileAsync(details.To, file.Path))));
            }
            string full = Repo.FullPath(file.Path);
            if (File.Exists(full)) items.Add(Item("Open file", () => _host.OpenFile(full)));
            items.Add(new Separator());
            items.Add(Item("Copy path", () => Copy(full)));
            items.Add(Item("Copy relative path", () => Copy(file.Path)));
            return items;
        }

        // Actions

        public void OpenDiff(DetailsViewModel details, FileChange file) => _ = _model.GuardAsync(async () =>
        {
            string full = Repo.FullPath(file.Path);
            bool useWorkingFile = details.To == null && File.Exists(full);
            string left = await _model.ExportAsync(details.From, file.OldPath, file.Status != FileStatus.Added && file.Status != FileStatus.Untracked);
            string right = useWorkingFile ? full : await _model.ExportAsync(details.To, file.Path, file.Status != FileStatus.Deleted);
            string from = details.From?.Substring(0, 8) ?? "empty", to = details.To?.Substring(0, 8) ?? "working tree";
            string name = Path.GetFileName(full);
            _host.OpenDiff(left, right, $"{file.OldPath} ({from})", $"{file.Path} ({to})", $"{name} ({from} ↔ {to})", !useWorkingFile);
        });

        public void Switch(GitRef r)
        {
            if (r.Kind == RefKind.LocalBranch) { if (!r.IsCurrent) Run(() => Repo.SwitchAsync(r.Name)); return; }
            if (r.Kind != RefKind.RemoteBranch) return;
            GitRef? tracking = Snapshot.Refs.FirstOrDefault(b => b.Kind == RefKind.LocalBranch && b.Upstream == r.FullName);
            if (tracking != null) Switch(tracking);
            else AskName("Check out remote branch", $"Create a local branch that tracks '{r.Name}'.", "Check out", r.BranchOnRemote, name => Repo.SwitchToRemoteAsync(name, r));
        }

        public void Fetch() => Run(() => Repo.FetchAsync(_model.Options.FetchPrune));

        public void Pull()
        {
            if (Snapshot.Ahead == null) { _model.Error = "The current branch has no upstream to pull from."; return; }
            ActionDialog dialog = Dialog("Pull", $"Pull into {HeadName}.", "Pull");
            Func<bool> rebase = dialog.AddChoice("If the branches have diverged", new[] { ("Merge", false), ("Rebase", true) });
            if (_host.ShowDialog(dialog)) { bool r = rebase(); Run(() => Repo.PullAsync(r)); }
        }

        public void PushCurrent()
        {
            GitRef? current = Snapshot.Refs.FirstOrDefault(r => r.IsCurrent);
            if (current == null) _model.Error = "There is no current branch to push.";
            else Push(current);
        }

        private void Push(GitRef branch)
        {
            if (Snapshot.Remotes.Count == 0) { _model.Error = "This repository has no remote."; return; }
            ActionDialog dialog = Dialog("Push branch", $"Push '{branch.Name}'.", "Push");
            Func<string> remote = AskRemote(dialog);
            CheckBox upstream = dialog.AddCheck("Set as upstream", branch.Upstream == null);
            CheckBox force = dialog.AddCheck("Force (with lease): overwrite the remote branch unless someone else has pushed");
            if (!_host.ShowDialog(dialog)) return;
            string target = remote();
            bool set = upstream.IsChecked == true;
            PushMode mode = force.IsChecked == true ? PushMode.ForceWithLease : PushMode.Normal;
            Run(() => Repo.PushBranchAsync(target, branch.Name, set, mode));
        }

        private void PushTag(GitRef tag)
        {
            ActionDialog dialog = Dialog("Push tag", $"Push the tag '{tag.Name}'.", "Push");
            Func<string> remote = AskRemote(dialog);
            if (_host.ShowDialog(dialog)) { string target = remote(); Run(() => Repo.PushTagAsync(target, tag.Name)); }
        }

        private Func<string> AskRemote(ActionDialog dialog)
        {
            IReadOnlyList<string> remotes = Snapshot.Remotes;
            return remotes.Count == 1 ? () => remotes[0] : dialog.AddChoice("Remote", remotes.Select(r => (r, r)).ToArray(), Math.Max(0, remotes.ToList().IndexOf("origin")));
        }

        private void CreateBranch(Commit commit)
        {
            ActionDialog dialog = Dialog("Create branch", $"Create a branch at {commit.ShortHash}.", "Create");
            TextBox name = AskName(dialog, "");
            CheckBox switchTo = dialog.AddCheck("Switch to it", true);
            if (_host.ShowDialog(dialog)) { string n = name.Text.Trim(); bool s = switchTo.IsChecked == true; Run(() => Repo.CreateBranchAsync(n, commit.Hash, s)); }
        }

        private void DeleteBranch(GitRef branch)
        {
            ActionDialog dialog = Dialog("Delete branch", $"Delete the local branch '{branch.Name}'?", "Delete");
            CheckBox force = dialog.AddCheck("Delete even if it is not merged");
            if (_host.ShowDialog(dialog)) { bool f = force.IsChecked == true; Run(() => Repo.DeleteBranchAsync(branch.Name, f)); }
        }

        private void CreateTag(Commit commit)
        {
            ActionDialog dialog = Dialog("Add tag", $"Tag {commit.ShortHash}.", "Add");
            TextBox name = AskName(dialog, "");
            TextBox message = dialog.AddText("Message (leave empty for a lightweight tag)", "", true);
            if (!_host.ShowDialog(dialog)) return;
            string n = name.Text.Trim(), m = message.Text.Trim();
            Run(() => Repo.CreateTagAsync(n, commit.Hash, m.Length > 0 ? m : null));
        }

        private void DeleteTag(GitRef tag)
        {
            ActionDialog dialog = Dialog("Delete tag", $"Delete the tag '{tag.Name}'?", "Delete");
            CheckBox[] remotes = Snapshot.Remotes.Select(r => dialog.AddCheck("Also delete it on " + r)).ToArray();
            if (!_host.ShowDialog(dialog)) return;
            string[] targets = Snapshot.Remotes.Where((r, i) => remotes[i].IsChecked == true).ToArray();
            Run(async () =>
            {
                foreach (string remote in targets) await Repo.DeleteRemoteTagAsync(remote, tag.Name);
                await Repo.DeleteTagAsync(tag.Name);
            });
        }

        private void Merge(string target, string description)
        {
            ActionDialog dialog = Dialog("Merge", $"Merge {description} into {HeadName}.", "Merge");
            Func<MergeMode> mode = dialog.AddChoice("How", new[] { ("Fast-forward when possible", MergeMode.Default), ("Always create a merge commit", MergeMode.NoFastForward), ("Squash: stage the changes without committing", MergeMode.Squash) });
            if (_host.ShowDialog(dialog)) { MergeMode m = mode(); Run(() => Repo.MergeAsync(target, description, m)); }
        }

        private void Rebase(string target, string label) => Confirm("Rebase", $"Rebase {HeadName} onto {label}? Its own commits are rewritten.", "Rebase", () => Repo.RebaseAsync(target));

        private void Reset(Commit commit)
        {
            string message = $"Move {HeadName} to {commit.ShortHash}.";
            if (Snapshot.UncommittedCount > 0) message += $" There are uncommitted changes in {Snapshot.UncommittedCount} file(s); a hard reset permanently discards those to tracked files.";
            ActionDialog dialog = Dialog("Reset branch", message, "Reset");
            Func<ResetMode> mode = dialog.AddChoice("Mode", new[] { ("Soft: keep all changes staged", ResetMode.Soft), ("Mixed: keep the files, unstage changes", ResetMode.Mixed), ("Hard: discard all changes", ResetMode.Hard) }, 1);
            if (_host.ShowDialog(dialog)) { ResetMode m = mode(); Run(() => Repo.ResetAsync(commit.Hash, m)); }
        }

        private void CherryPick(Commit commit)
        {
            ActionDialog dialog = Dialog("Cherry-pick", $"Copy {commit.ShortHash} onto {HeadName}.", "Cherry-pick");
            Func<int?> parent = AskMainline(dialog, commit);
            CheckBox origin = dialog.AddCheck("Mention the original commit in the message");
            if (_host.ShowDialog(dialog)) { int? p = parent(); bool o = origin.IsChecked == true; Run(() => Repo.CherryPickAsync(commit.Hash, p, o)); }
        }

        private void Revert(Commit commit)
        {
            ActionDialog dialog = Dialog("Revert", $"Add a commit to {HeadName} that undoes {commit.ShortHash}.", "Revert");
            Func<int?> parent = AskMainline(dialog, commit);
            if (_host.ShowDialog(dialog)) { int? p = parent(); Run(() => Repo.RevertAsync(commit.Hash, p)); }
        }

        /// <summary>A merge has several parents; git must be told which one its changes are relative to.</summary>
        private Func<int?> AskMainline(ActionDialog dialog, Commit commit)
        {
            if (!commit.IsMerge) return () => null;
            return dialog.AddChoice<int?>("Changes relative to parent", commit.Parents.Select((hash, i) =>
            {
                string? subject = _model.Rows.FirstOrDefault(r => r.Commit.Hash == hash)?.Subject;
                return ($"{i + 1}: {hash.Substring(0, 8)} {subject}", (int?)(i + 1));
            }).ToArray());
        }

        private void StashChanges()
        {
            ActionDialog dialog = Dialog("Stash changes", "Set the uncommitted changes aside.", "Stash");
            TextBox message = dialog.AddText("Message (optional)");
            CheckBox untracked = dialog.AddCheck("Include untracked files", true);
            if (_host.ShowDialog(dialog)) { string m = message.Text.Trim(); bool u = untracked.IsChecked == true; Run(() => Repo.StashAsync(m, u)); }
        }

        private void RestoreStash(Stash stash, bool pop)
        {
            ActionDialog dialog = Dialog(pop ? "Pop stash" : "Apply stash", $"Restore {stash.Selector} ({stash.Commit.Subject})" + (pop ? " and drop it." : "."), pop ? "Pop" : "Apply");
            CheckBox index = dialog.AddCheck("Restore what was staged as staged");
            if (_host.ShowDialog(dialog)) { bool i = index.IsChecked == true; Run(() => pop ? Repo.PopStashAsync(stash, i) : Repo.ApplyStashAsync(stash, i)); }
        }

        public void ContinueOperation() { OperationInProgress o = Snapshot.Operation; Run(() => Repo.ContinueAsync(o)); }
        public void AbortOperation() { OperationInProgress o = Snapshot.Operation; Confirm("Abort", "Abort the operation and return to the state before it? Conflict resolutions made so far are lost.", "Abort", () => Repo.AbortAsync(o)); }

        // Helpers

        private void Run(Func<Task> action) => _ = _model.RunActionAsync(action);

        private ActionDialog Dialog(string title, string message, string accept) => new ActionDialog(title, message, accept, _theme);

        private void Confirm(string title, string message, string accept, Func<Task> action) { if (_host.ShowDialog(Dialog(title, message, accept))) Run(action); }

        private void AskName(string title, string message, string accept, string initial, Func<string, Task> action)
        {
            ActionDialog dialog = Dialog(title, message, accept);
            TextBox name = AskName(dialog, initial);
            if (_host.ShowDialog(dialog)) { string n = name.Text.Trim(); Run(() => action(n)); }
        }

        private TextBox AskName(ActionDialog dialog, string initial)
        {
            TextBox name = dialog.AddText("Name", initial);
            dialog.Validate = async () => await Repo.IsValidRefNameAsync(name.Text.Trim()) ? null : "Git does not allow this name.";
            return name;
        }

        public static void Copy(string text)
        {
            try { Clipboard.SetDataObject(text, true); }
            catch (ExternalException) { /* another program holds the clipboard */ }
        }

        private static MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } }; // as text, so that "_" is not taken for an access key
            System.Windows.Automation.AutomationProperties.SetName(item, text);
            item.Click += (s, e) => action();
            return item;
        }

        private static MenuItem Toggle(string text, bool value, Action<bool> set)
        {
            MenuItem item = Item(text, () => set(!value));
            item.IsChecked = value;
            return item;
        }
    }
}
