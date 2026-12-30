using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using GitGraph.UI;
using Microsoft.Internal.VisualStudio.PlatformUI;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SolutionEvents = Microsoft.VisualStudio.Shell.Events.SolutionEvents;

namespace GitGraph.Vsix
{
    [Guid("9d2f6b0c-2c5e-4b7e-a7b1-51d0c9b7e3f8")]
    public sealed class GraphToolWindow : ToolWindowPane, IGraphHost
    {
        private GraphView? _view;

        public GraphToolWindow() : base(null)
        {
            Caption = "Git Graph";
            BitmapImageMoniker = KnownMonikers.Branch;
        }

        private GitGraphPackage Owner => (GitGraphPackage)Package;

        protected override void Initialize()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            base.Initialize();
            _view = new GraphView(this);
            Content = _view;
            ApplyTheme(null);
            VSColorTheme.ThemeChanged += ApplyTheme;
            SolutionEvents.OnAfterBackgroundSolutionLoadComplete += OnSolutionChanged;
            SolutionEvents.OnAfterCloseSolution += OnSolutionChanged;
            SolutionEvents.OnAfterOpenFolder += OnFolderChanged;
            SolutionEvents.OnAfterCloseFolder += OnFolderChanged;
            Owner.Options.Applied += Load;
            Load();
        }

        private void OnSolutionChanged(object sender, EventArgs e) { ThreadHelper.ThrowIfNotOnUIThread(); Load(); }
        private void OnFolderChanged(object sender, Microsoft.VisualStudio.Shell.Events.FolderEventArgs e) { ThreadHelper.ThrowIfNotOnUIThread(); Load(); }

        private void Load()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_view == null) return;
            _view.Model.Options = Owner.Options.ToGraphOptions();
            _ = _view.Model.OpenFolderAsync(Owner.CreateRunner(), CurrentFolder());
        }

        /// <summary>The folder of the open solution, or the one opened with Open Folder.</summary>
        private string? CurrentFolder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(GetService(typeof(SVsSolution)) is IVsSolution solution)) return null;
            solution.GetProperty((int)__VSPROPID.VSPROPID_IsSolutionOpen, out object open);
            if (!(open is bool isOpen) || !isOpen) return null;
            solution.GetSolutionInfo(out string folder, out _, out _);
            return Directory.Exists(folder) ? folder : null;
        }

        private void ApplyTheme(ThemeChangedEventArgs? e)
        {
            Color Get(ThemeResourceKey key)
            {
                System.Drawing.Color c = VSColorTheme.GetThemedColor(key);
                return Color.FromArgb(c.A, c.R, c.G, c.B);
            }
            Color background = Get(EnvironmentColors.ToolWindowBackgroundColorKey), text = Get(EnvironmentColors.ToolWindowTextColorKey);
            Color Mix(double amount) => Color.FromRgb(Blend(background.R, text.R, amount), Blend(background.G, text.G, amount), Blend(background.B, text.B, amount));
            bool dark = background.R + background.G + background.B < 384;
            _view?.SetTheme(new Dictionary<string, Color>
            {
                ["GG.Background"] = background,
                ["GG.Text"] = text,
                ["GG.Panel"] = Mix(0.05),
                ["GG.Border"] = Mix(0.2),
                ["GG.Hover"] = Mix(0.1),
                ["GG.Dim"] = Mix(0.7),
                ["GG.Selected"] = Get(TreeViewColors.SelectedItemActiveColorKey),
                ["GG.SelectedText"] = Get(TreeViewColors.SelectedItemActiveTextColorKey),
                ["GG.Error"] = dark ? Color.FromRgb(0xF1, 0x70, 0x66) : Color.FromRgb(0xB8, 0x2E, 0x22),
                ["GG.Added"] = dark ? Color.FromRgb(0x6C, 0xC6, 0x78) : Color.FromRgb(0x23, 0x7A, 0x32),
            });
        }

        private static byte Blend(byte from, byte to, double amount) => (byte)Math.Round(from + (to - from) * amount);

        bool IGraphHost.ShowDialog(Window dialog) => WindowHelper.ShowModal(dialog) == 1;

        void IGraphHost.OpenDiff(string leftFile, string rightFile, string leftLabel, string rightLabel, string caption, bool rightIsTemporary)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var service = (IVsDifferenceService)GetService(typeof(SVsDifferenceService));
            __VSDIFFSERVICEOPTIONS options = __VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary;
            if (rightIsTemporary) options |= __VSDIFFSERVICEOPTIONS.VSDIFFOPT_RightFileIsTemporary;
            service.OpenComparisonWindow2(leftFile, rightFile, caption, rightFile, leftLabel, rightLabel, "{0} ↔ {1}", null, (uint)options);
        }

        void IGraphHost.OpenFile(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.OpenDocument(Owner, path);
        }

        string? IGraphHost.PickFolder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var shell = (IVsUIShell)GetService(typeof(SVsUIShell));
            shell.GetDialogOwnerHwnd(out IntPtr owner);
            IntPtr buffer = Marshal.AllocCoTaskMem(2 * 1024);
            try
            {
                Marshal.WriteInt16(buffer, 0);
                var browse = new[] { new VSBROWSEINFOW { lStructSize = (uint)Marshal.SizeOf(typeof(VSBROWSEINFOW)), hwndOwner = owner, pwzDlgTitle = "Open a git repository", nMaxDirName = 1023, pwzDirName = buffer } };
                return shell.GetDirectoryViaBrowseDlg(browse) == VSConstants.S_OK ? Marshal.PtrToStringUni(buffer) : null;
            }
            finally { Marshal.FreeCoTaskMem(buffer); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _view != null)
            {
                VSColorTheme.ThemeChanged -= ApplyTheme;
                SolutionEvents.OnAfterBackgroundSolutionLoadComplete -= OnSolutionChanged;
                SolutionEvents.OnAfterCloseSolution -= OnSolutionChanged;
                SolutionEvents.OnAfterOpenFolder -= OnFolderChanged;
                SolutionEvents.OnAfterCloseFolder -= OnFolderChanged;
                Owner.Options.Applied -= Load;
                _view.Model.Dispose();
                _view = null;
            }
            base.Dispose(disposing);
        }
    }
}
