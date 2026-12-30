using System;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using GitGraph.Core;
using GitGraph.UI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace GitGraph.Vsix
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid("5a1c7a52-3e0b-4a57-9a55-0f0f1c5b8d21")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(GraphToolWindow), Style = VsDockStyle.Tabbed, Window = "D78612C7-9962-4B83-95D9-268046DAD23A" /* Output */)]
    [ProvideOptionPage(typeof(OptionsPage), "Git Graph", "General", 0, 0, true)]
    [ProvideBindingPath]
    public sealed class GitGraphPackage : AsyncPackage
    {
        private static readonly Guid CommandSet = new Guid("c3f8a4de-9b1d-4d0f-8c3e-1f7f3c2a9e64");
        private static readonly Guid OutputPane = new Guid("0b8c1f0e-7a1d-4f0c-9a55-3c1c7f1a2d90");
        private IVsOutputWindowPane? _pane;

        internal OptionsPage Options => (OptionsPage)GetDialogPage(typeof(OptionsPage));

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            DeleteOldTemporaryFiles();
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
                commands.AddCommand(new MenuCommand((s, e) => JoinableTaskFactory.RunAsync(() => ShowToolWindowAsync(typeof(GraphToolWindow), 0, true, DisposalToken)).FileAndForget("GitGraphVS/Show"), new CommandID(CommandSet, 0x0100)));
        }

        /// <summary>Finds git; the copy that comes with Visual Studio is the last resort.</summary>
        internal GitRunner? CreateRunner()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string ide = AppDomain.CurrentDomain.BaseDirectory;
            string? git = GitRunner.Find(Options.GitPath, Path.Combine(ide, @"CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe"));
            return git == null ? null : new GitRunner(git, Log);
        }

        private void Log(string line) => JoinableTaskFactory.RunAsync(async () =>
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            if (_pane == null && await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow output)
            {
                Guid id = OutputPane;
                output.CreatePane(ref id, "Git Graph", 1, 1);
                output.GetPane(ref id, out _pane);
            }
            _pane?.OutputStringThreadSafe(line + Environment.NewLine);
        }).FileAndForget("GitGraphVS/Log");

        private static void DeleteOldTemporaryFiles()
        {
            var root = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "GitGraphVS-files"));
            if (!root.Exists) return;
            foreach (DirectoryInfo folder in root.GetDirectories())
            {
                if (folder.CreationTimeUtc > DateTime.UtcNow.AddDays(-1)) continue;
                try
                {
                    foreach (FileInfo file in folder.GetFiles()) { file.IsReadOnly = false; file.Delete(); }
                    folder.Delete();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { /* still open somewhere */ }
            }
        }
    }

    [ComVisible(true)]
    [Guid("e0a7d9f4-55c1-4a1c-8f0f-7e3b0b7c6a12")]
    public sealed class OptionsPage : DialogPage
    {
        [Category("Git"), DisplayName("Path of git.exe"), Description("Leave empty to find git automatically.")]
        public string GitPath { get; set; } = "";
        [Category("Git"), DisplayName("Prune when fetching"), Description("Remove remote-tracking branches that no longer exist on the remote.")]
        public bool FetchPrune { get; set; }
        [Category("Graph"), DisplayName("Commits per page"), Description("How many commits are loaded at a time (50 to 10000).")]
        public int PageSize { get; set; } = 500;
        [Category("Graph"), DisplayName("Topological order"), Description("Keep the commits of a branch together instead of sorting by date.")]
        public bool TopologicalOrder { get; set; }

        internal event Action? Applied;

        internal GraphOptions ToGraphOptions() => new GraphOptions { PageSize = Math.Max(50, Math.Min(10000, PageSize)), TopologicalOrder = TopologicalOrder, FetchPrune = FetchPrune };

        protected override void OnApply(PageApplyEventArgs e)
        {
            base.OnApply(e);
            if (e.ApplyBehavior == ApplyKind.Apply) Applied?.Invoke();
        }
    }
}
