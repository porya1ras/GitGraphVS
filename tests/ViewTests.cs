using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GitGraph.Core;
using GitGraph.UI;
using Xunit;

namespace GitGraph.Tests
{
    public class ViewTests
    {
        private sealed class FakeHost : IGraphHost
        {
            public string[]? Diff;
            public bool ShowDialog(Window dialog) => false;
            public void OpenDiff(string left, string right, string leftLabel, string rightLabel, string caption, bool temporary) => Diff = new[] { File.ReadAllText(left), File.ReadAllText(right), caption };
            public void OpenFile(string path) { }
            public string? PickFolder() => null;
        }

        /// <summary>Runs a test on its own UI thread, with the view in a window outside the screen.</summary>
        private static void OnUiThread(Func<GraphView, FakeHost, Task> test)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    Window? window = null;
                    try
                    {
                        var host = new FakeHost();
                        var view = new GraphView(host);
                        window = new Window { Content = view, Width = 1150, Height = 640, Left = -5000, Top = -5000, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
                        window.Show();
                        await test(view, host);
                        Assert.Null(view.Model.Error);
                        view.Model.Dispose();
                    }
                    catch (Exception e) { failure = e; }
                    finally { window?.Close(); dispatcher.InvokeShutdown(); }
                }));
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(60000), "The test did not finish.");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }

        private static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
            Assert.True(condition(), "Timed out.");
        }

        private static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) yield return match;
                foreach (T nested in All<T>(child)) yield return nested;
            }
        }

        private static void Save(FrameworkElement view, string name)
        {
            string? folder = Environment.GetEnvironmentVariable("GITGRAPH_SCREENSHOTS");
            if (string.IsNullOrEmpty(folder)) return;
            view.UpdateLayout();
            var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using FileStream file = File.Create(Path.Combine(folder, name));
            encoder.Save(file);
        }

        [Fact]
        public void ShowsHistoryDetailsAndDiff() => OnUiThread(async (view, host) =>
        {
            using var t = new TestRepo();
            t.Commit("Initial commit", "app.cs", "a\nb\nc\n"); t.Run("tag", "-a", "v1.0", "-m", "x");
            t.Run("switch", "-q", "-c", "feature/login"); t.Commit("Add login page", "login.cs"); t.Run("switch", "-q", "main");
            t.Commit("Fix parser", "app.cs", "a\nB\nc\n");
            t.Run("switch", "-q", "-c", "feature/search"); t.Commit("Search box", "search.cs"); t.Commit("افزودن جستجوی فارسی", "fa.cs"); t.Run("switch", "-q", "main");
            t.Run("merge", "-q", "--no-ff", "-m", "Merge branch 'feature/login'", "feature/login");
            t.Commit("Tidy _up names", "app.cs", "a\nB\nC\n");
            t.Write("app.cs", "stash me"); t.Run("stash", "push", "-q", "-m", "half done");
            t.Write("app.cs", "a\nB\nC\nd\n"); t.Write("new.txt", "x");
            GraphViewModel model = view.Model;
            await model.OpenFolderAsync(TestRepo.Git, t.Root);
            Assert.Equal(9, model.Rows.Count);
            Assert.Equal("Uncommitted changes (2)", model.Rows[0].Subject);

            var list = (ListView)view.FindName("List");
            RowViewModel fix = model.Rows.Single(r => r.Subject == "Fix parser");
            list.SelectedItem = fix;
            await Until(() => model.Details?.To == fix.Commit.Hash);
            Assert.Equal("app.cs", model.Details!.Files.Single().Path);
            await Task.Delay(100);
            Assert.All(All<GraphCell>(view), c => Assert.True(c.ActualWidth >= GraphCell.WidthFor(c.Row!.Graph.LaneCount), "The graph is cut off: " + c.ActualWidth));
            double[] tops = All<ListViewItem>(view).Select(i => i.TranslatePoint(new Point(), view).Y).OrderBy(y => y).ToArray();
            Assert.All(tops.Zip(tops.Skip(1), (a, b) => b - a), step => Assert.Equal(24, step, 3)); // a gap would break the lines
            Save(view, "light.png");

            new GraphActions(model, host, new ResourceDictionary()).OpenDiff(model.Details, model.Details.Files[0].Change);
            await Until(() => host.Diff != null);
            Assert.Equal(new[] { "a\nb\nc\n", "a\nB\nc\n" }, host.Diff!.Take(2));

            // A commit made elsewhere appears by itself, and the selection stays.
            t.Run("stash", "push", "-q", "-u"); t.Commit("From the command line", "x");
            await Until(() => model.Rows.Any(r => r.Subject == "From the command line"));
            Assert.Equal(fix.Commit.Hash, ((RowViewModel)list.SelectedItem).Commit.Hash);
            Assert.Equal(fix.Commit.Hash, model.Details!.To);

            // Compare two rows.
            list.SelectedItems.Add(model.Rows.Single(r => r.Subject == "Search box"));
            await Until(() => model.Details!.Title.StartsWith("Comparing"));
            Assert.Equal("search.cs", model.Details!.Files.Single().Path);

            foreach (RowViewModel row in model.Rows)
            {
                var actions = new GraphActions(model, host, new ResourceDictionary());
                Assert.NotEmpty(actions.RowMenu(row));
                foreach (GitRef r in row.Refs.Where(r => r.Kind != RefKind.Stash)) Assert.NotEmpty(actions.RefMenu(r));
            }
            view.SetTheme(new Dictionary<string, Color>
            {
                ["GG.Background"] = Color.FromRgb(31, 31, 31), ["GG.Panel"] = Color.FromRgb(45, 45, 45), ["GG.Text"] = Color.FromRgb(230, 230, 230), ["GG.Dim"] = Color.FromRgb(160, 160, 160),
                ["GG.Border"] = Color.FromRgb(70, 70, 70), ["GG.Hover"] = Color.FromRgb(55, 60, 70), ["GG.Selected"] = Color.FromRgb(38, 79, 120), ["GG.SelectedText"] = Colors.White, ["GG.Error"] = Color.FromRgb(240, 110, 100),
            });
            model.SearchText = "search";
            await Task.Delay(300);
            Save(view, "dark.png");
        });

        [Fact]
        public void LargeHistoryIsVirtualizedAndSearchable() => OnUiThread(async (view, host) =>
        {
            using var t = new TestRepo();
            var import = new StringBuilder();
            const int count = 20000;
            for (int i = 1; i <= count; i++)
            {
                string message = i == 17000 ? "needle" : "commit " + i;
                import.Append($"commit refs/heads/main\nmark :{i}\ncommitter T <t@example.com> {1600000000 + i * 60} +0000\ndata {message.Length}\n{message}\n");
                if (i > 1) import.Append($"from :{i - 1}\n");
                if (i > 10 && i % 9 == 0) import.Append($"merge :{i - 7}\n");
            }
            GitResult imported = await TestRepo.Git.RunAsync(t.Root, new[] { "fast-import", "--quiet" }, false, import.ToString());
            Assert.Equal(0, imported.ExitCode);
            t.Run("reset", "-q", "--hard");

            GraphViewModel model = view.Model;
            await model.OpenFolderAsync(TestRepo.Git, t.Root);
            Assert.Equal(500, model.Rows.Count);
            view.UpdateLayout();
            Assert.InRange(All<GraphCell>(view).Count(), 5, 100);

            model.SearchText = "needle";
            RowViewModel? found = await model.FindAsync(null, false);
            Assert.Equal("needle", found!.Subject);
            Assert.InRange(model.Rows.Count, 3000, 4000); // loaded only as far as needed

            var list = (ListView)view.FindName("List");
            list.ScrollIntoView(found);
            view.UpdateLayout();
            Assert.InRange(All<GraphCell>(view).Count(), 5, 100);
            Save(view, "large.png");

            // Refreshing keeps the position.
            double offset = All<ScrollViewer>(list).First().VerticalOffset;
            await model.RefreshAsync(true);
            view.UpdateLayout();
            Assert.Equal(offset, All<ScrollViewer>(list).First().VerticalOffset);
        });
    }
}
