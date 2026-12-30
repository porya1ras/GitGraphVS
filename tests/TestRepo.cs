using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GitGraph.Core;

namespace GitGraph.Tests
{
    /// <summary>A real repository in a temporary folder.</summary>
    public sealed class TestRepo : IDisposable
    {
        public static readonly string GitPath = GitRunner.Find(null) ?? throw new InvalidOperationException("git was not found");
        public static readonly GitRunner Git = new GitRunner(GitPath);
        private readonly string _temp = Path.Combine(Path.GetTempPath(), "gg-" + Guid.NewGuid().ToString("N").Substring(0, 10));
        private int _clock = 1700000000;

        public TestRepo()
        {
            Directory.CreateDirectory(Root);
            Run("init", "-q", "-b", "main");
            Run("config", "user.name", "Tester");
            Run("config", "user.email", "tester@example.com");
            Run("config", "core.autocrlf", "false");
            Run("config", "commit.gpgsign", "false");
        }

        public string Root => Path.Combine(_temp, "repo");
        public string Temp => _temp;

        public string Run(params string[] args) => RunIn(Root, args);

        public string RunIn(string folder, params string[] args)
        {
            GitResult result = Task.Run(() => Git.RunAsync(folder, args, false)).GetAwaiter().GetResult();
            if (result.ExitCode != 0) throw new InvalidOperationException("git " + string.Join(" ", args) + ": " + result.Error + result.Text);
            return result.Text.Trim();
        }

        public void Write(string path, string text)
        {
            string full = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        /// <summary>Commits a change to a file named after the message, with a date later than any earlier commit.</summary>
        public string Commit(string message, string? file = null, string? text = null)
        {
            Write(file ?? message + ".txt", text ?? message);
            Run("add", "-A");
            _clock += 60;
            string messageFile = Path.Combine(_temp, "message");
            File.WriteAllText(messageFile, message);
            Run("-c", "user.name=Tester", "commit", "-q", "--cleanup=verbatim", "-F", messageFile, "--date", _clock + " +0000");
            return Run("rev-parse", "HEAD");
        }

        public async Task<GitRepository> OpenAsync() => (await GitRepository.OpenAsync(Git, Root))!;

        public static async Task<List<HistoryRow>> LoadAsync(GitRepository repo, HistoryOptions? options = null, int page = 1000)
        {
            var history = new History(repo, await repo.ReadSnapshotAsync(), options ?? new HistoryOptions());
            var rows = new List<HistoryRow>();
            do rows.AddRange(await history.LoadNextAsync(page)); while (!history.IsComplete);
            return rows;
        }

        public void Dispose()
        {
            foreach (string file in Directory.GetFiles(_temp, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(_temp, true); } catch (IOException) { }
        }
    }
}
