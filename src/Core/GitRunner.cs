using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitGraph.Core
{
    public sealed class GitException : Exception
    {
        public GitException(string message, int exitCode = -1) : base(message) => ExitCode = exitCode;
        public int ExitCode { get; }
    }

    public sealed class GitResult
    {
        public GitResult(int exitCode, byte[] output, string error) { ExitCode = exitCode; Output = output; Error = error; }
        public int ExitCode { get; }
        public byte[] Output { get; }
        public string Error { get; }
        public string Text => new UTF8Encoding(false).GetString(Output);
    }

    /// <summary>Runs the git executable. Never goes through a shell and never waits for terminal input.</summary>
    public sealed class GitRunner
    {
        public GitRunner(string gitPath, Action<string>? log = null) { GitPath = gitPath; _log = log; }

        private readonly Action<string>? _log;
        public string GitPath { get; }

        /// <summary>Finds git.exe: the configured path, then PATH, then the usual folders, then the given fallbacks.</summary>
        public static string? Find(string? configured, params string[] fallbacks)
        {
            if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
            IEnumerable<string> onPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0 && p.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                .Where(Path.IsPathRooted).Select(p => Path.Combine(p, "git.exe"));
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return onPath.Concat(new[] { Path.Combine(programFiles, @"Git\cmd\git.exe") }).Concat(fallbacks).FirstOrDefault(File.Exists);
        }

        public async Task<GitResult> RunAsync(string workingDirectory, IEnumerable<string> args, bool readOnly,
            string? input = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            string commandLine = string.Join(" ", args.Select(Quote));
            var info = new ProcessStartInfo(GitPath, commandLine)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            info.EnvironmentVariables["LC_ALL"] = "C.UTF-8";
            info.EnvironmentVariables["GIT_EDITOR"] = ":";           // keep the prepared message; no editor to block on
            info.EnvironmentVariables["GIT_MERGE_AUTOEDIT"] = "no";
            // A background "git status" must not take index.lock: it would make the user's own commands fail.
            if (readOnly) info.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0";

            var watch = Stopwatch.StartNew();
            using (var process = new Process { StartInfo = info, EnableRaisingEvents = true })
            {
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.Exited += (s, e) => exited.TrySetResult(true);
                try { process.Start(); }
                catch (Win32Exception e) { throw new GitException("Unable to start git (" + GitPath + "): " + e.Message); }

                using (ct.Register(() => KillTree(process)))
                {
                    var output = new MemoryStream();
                    Task readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
                    Task<string> readError = process.StandardError.ReadToEndAsync();
                    try
                    {
                        Stream stdin = process.StandardInput.BaseStream;
                        if (input != null)
                        {
                            byte[] bytes = new UTF8Encoding(false).GetBytes(input);
                            await stdin.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                        }
                        stdin.Close();
                    }
                    catch (IOException) { /* git exited without reading its input; its exit code tells why */ }

                    await Task.WhenAll(readOutput, readError, exited.Task).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    _log?.Invoke($"[{watch.ElapsedMilliseconds,5} ms] git {commandLine}" + (process.ExitCode == 0 ? "" : $"  (exit {process.ExitCode})"));
                    return new GitResult(process.ExitCode, output.ToArray(), await readError.ConfigureAwait(false));
                }
            }
        }

        // cmd\git.exe is a wrapper that starts the real git, so killing only our child would leave that one running.
        private static void KillTree(Process process)
        {
            try
            {
                string taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                Process.Start(new ProcessStartInfo(taskkill, "/T /F /PID " + process.Id) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            }
            catch (Exception e) when (e is InvalidOperationException || e is Win32Exception) { /* already gone */ }
        }

        /// <summary>Quotes one argument by the rules of CommandLineToArgvW.</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            var text = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                text.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
                backslashes = 0;
                text.Append(c);
            }
            return text.Append('\\', backslashes * 2).Append('"').ToString();
        }
    }
}
