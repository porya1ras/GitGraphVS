# Git Graph for Visual Studio

View the graph of a git repository, and run git actions from it, in a native tool window for **Visual Studio 2026**.

> An independent, unofficial project. It is not affiliated with or endorsed by the author of
> [Git Graph for VS Code](https://github.com/mhutchie/vscode-git-graph), which inspired its features and behavior.

## Features
- Commit graph with branches, tags, stashes and uncommitted changes. Only visible rows are drawn, and older commits load as you scroll.
- Commit details, comparison of any two commits, and diffs in the Visual Studio diff viewer.
- Search by message, author, commit or branch through the whole history.
- Branch, tag, merge, rebase, cherry-pick, revert, drop, reset, stash, fetch, pull and push.
- Continue or abort a merge, rebase, cherry-pick or revert that stopped on a conflict.
- Follows the Visual Studio theme, and refreshes by itself, also in linked worktrees and submodules.

Not included: avatars, code review, pull request creation, issue links, remote management, archives and signature status.

## Build and run
Requires Visual Studio 2026 with the *Visual Studio extension development* workload, and git.

- **Debug:** open `GitGraphVS.slnx`, make `GitGraph.Vsix` the startup project and press F5.
- **Install:** build the `Release` configuration and open `src/Vsix/bin/Release/net48/GitGraphVS.vsix`.
- **Use:** View > Other Windows > Git Graph. Settings are in Tools > Options > Git Graph.
- **Test:** `dotnet test tests/GitGraph.Tests.csproj`

If the command is missing after installing, close Visual Studio and run `devenv /updateconfiguration` once.

This is an early version: try actions that rewrite history on a test repository first.

## Structure
| Project | Purpose |
|---|---|
| `src/Core` | Runs git, reads the repository, lays out the graph, watches for changes |
| `src/UI` | WPF interface, independent of Visual Studio |
| `src/Vsix` | Integration with Visual Studio |
| `tests` | Tests on real git repositories and on the interface |

## About the code
Written from scratch in C#; the graph layout, git access and interface are new. The source of the VS Code extension was
read beforehand to understand its behavior and limitations. None of its files are included here.
