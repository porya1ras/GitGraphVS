using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitGraph.Core
{
    public static class RepoFinder
    {
        /// <summary>Finds the repository that contains a folder, and those up to a few levels below it.</summary>
        public static async Task<List<GitRepository>> FindAsync(GitRunner git, string folder, int depth = 2, CancellationToken ct = default)
        {
            var folders = new List<string> { folder };
            await Task.Run(() => Scan(folder, depth, folders), ct).ConfigureAwait(false);
            var found = new List<GitRepository>();
            foreach (string candidate in folders)
            {
                GitRepository? repo = await GitRepository.OpenAsync(git, candidate, ct).ConfigureAwait(false);
                if (repo != null && !found.Any(r => string.Equals(r.Root, repo.Root, StringComparison.OrdinalIgnoreCase))) found.Add(repo);
            }
            return found;
        }

        private static void Scan(string folder, int depth, List<string> found)
        {
            if (depth == 0) return;
            string[] children;
            try { children = Directory.GetDirectories(folder); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return; }
            foreach (string child in children)
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal) || name == "node_modules" || name == "bin" || name == "obj") continue;
                string marker = Path.Combine(child, ".git"); // a file, not a folder, in a submodule or linked worktree
                if (Directory.Exists(marker) || File.Exists(marker)) found.Add(child);
                Scan(child, depth - 1, found);
            }
        }
    }
}
