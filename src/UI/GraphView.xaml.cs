using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GitGraph.Core;

namespace GitGraph.UI
{
    public partial class GraphView : UserControl
    {
        private readonly GraphActions _actions;
        private readonly ResourceDictionary _theme = new ResourceDictionary();
        private List<string> _selected = new List<string>();
        private string? _anchor;
        private bool _restoring;

        public GraphView(IGraphHost host)
        {
            Model = new GraphViewModel();
            InitializeComponent();
            Resources.MergedDictionaries.Add(_theme);
            _actions = new GraphActions(Model, host, _theme);
            DataContext = Model;
            Model.RowsReplaced += OnRowsReplaced;
            Model.PropertyChanged += OnModelChanged;
            PreviewKeyDown += OnKey;
        }

        public GraphViewModel Model { get; }

        /// <summary>Replaces the default colors; the keys are listed at the top of Styles.xaml.</summary>
        public void SetTheme(IEnumerable<KeyValuePair<string, Color>> colors)
        {
            foreach (KeyValuePair<string, Color> color in colors)
            {
                var brush = new SolidColorBrush(color.Value);
                brush.Freeze();
                _theme[color.Key] = brush;
            }
        }

        private void OnModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(GraphViewModel.HasDetails)) return;
            if (!Model.HasDetails) DetailsRow.Height = new GridLength(0);
            else if (DetailsRow.Height.Value == 0) DetailsRow.Height = new GridLength(Math.Max(140, ActualHeight * 0.35));
        }

        // Position and selection survive a refresh

        private void OnRowsReplaced()
        {
            int lanes = Model.Rows.Take(300).Select(r => r.Row.Graph.LaneCount).DefaultIfEmpty(1).Max();
            GraphColumn.Width = Math.Min(320, Math.Max(60, GraphCell.WidthFor(lanes) + 12));

            _restoring = true;
            List.SelectedItems.Clear();
            foreach (RowViewModel row in Model.Rows.Where(r => _selected.Contains(r.Commit.Hash))) List.SelectedItems.Add(row);
            _restoring = false;
            bool lost = List.SelectedItems.Count != _selected.Count;
            if (lost) { _selected = Selection().Select(r => r.Commit.Hash).ToList(); Model.CloseDetails(); }
            // A commit never changes, but the working tree does.
            else if (Model.HasDetails && _selected.Contains(Commit.UncommittedHash)) _ = Model.ShowDetailsAsync(Selection());

            string? anchor = _anchor;
            if (anchor == null) return;
            int index = Model.Rows.ToList().FindIndex(r => r.Commit.Hash == anchor);
            if (index < 0) return;
            List.UpdateLayout();
            Scroller()?.ScrollToVerticalOffset(index);
        }

        private ScrollViewer? Scroller() => Find<ScrollViewer>(List);

        private static T? Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T? found = child as T ?? Find<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        private void OnScroll(object sender, ScrollChangedEventArgs e)
        {
            if (!(e.OriginalSource is ScrollViewer viewer) || viewer != Scroller()) return;
            if (e.VerticalChange != 0)
            {
                int top = (int)e.VerticalOffset;
                // At the very top stay at the top, so that new commits come into view.
                _anchor = top > 0 && top < Model.Rows.Count ? Model.Rows[top].Commit.Hash : null;
            }
            if (Model.HasMore && e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 100) _ = Model.LoadMoreAsync();
        }

        private List<RowViewModel> Selection() => List.SelectedItems.Cast<RowViewModel>().ToList();

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_restoring || e.OriginalSource != List) return;
            List<RowViewModel> selection = Selection();
            if (selection.Count == 0) return; // also happens while the rows are being replaced
            _selected = selection.Select(r => r.Commit.Hash).ToList();
            _ = Model.ShowDetailsAsync(selection);
        }

        // Toolbar

        private void OnRepoClick(object sender, RoutedEventArgs e) => Open(RepoButton, _actions.RepoMenu());
        private void OnViewClick(object sender, RoutedEventArgs e) => Open(ViewButton, _actions.ViewMenu());

        private void Open(UIElement target, IEnumerable<Control> items)
        {
            var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            Fill(menu, items);
            menu.IsOpen = true;
        }

        private void Fill(ContextMenu menu, IEnumerable<Control> items)
        {
            // A menu is a separate window and does not inherit the resources of this control.
            if (menu.Resources.MergedDictionaries.Count == 0) menu.Resources.MergedDictionaries.Add(Resources);
            menu.Items.Clear();
            foreach (Control item in items) menu.Items.Add(item);
        }

        private void OnClearFilter(object sender, RoutedEventArgs e) { FilterButton.IsChecked = false; Model.ClearFilter(); }
        private void OnRefresh(object sender, RoutedEventArgs e) => _ = Model.RefreshAsync(true);
        private void OnFetch(object sender, RoutedEventArgs e) => _actions.Fetch();
        private void OnPull(object sender, RoutedEventArgs e) => _actions.Pull();
        private void OnPush(object sender, RoutedEventArgs e) => _actions.PushCurrent();
        private void OnContinue(object sender, RoutedEventArgs e) => _actions.ContinueOperation();
        private void OnAbort(object sender, RoutedEventArgs e) => _actions.AbortOperation();
        private void OnDismissError(object sender, RoutedEventArgs e) => Model.Error = null;
        private void OnCloseDetails(object sender, RoutedEventArgs e) => Model.CloseDetails();

        // Keyboard

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5) _ = Model.RefreshAsync(true);
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); }
            else if (e.Key == Key.Escape && Model.HasDetails) Model.CloseDetails();
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && List.IsKeyboardFocusWithin && List.SelectedItem is RowViewModel row && !row.IsUncommitted) GraphActions.Copy(row.Commit.Hash);
            else return;
            e.Handled = true;
        }

        private async void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            bool backwards = Keyboard.Modifiers == ModifierKeys.Shift;
            SearchBox.GetBindingExpression(TextBox.TextProperty).UpdateSource(); // do not wait for the delay
            RowViewModel? found = await Model.FindAsync(List.SelectedItem as RowViewModel, backwards);
            if (found == null) return;
            List.SelectedItem = found;
            List.ScrollIntoView(found);
        }

        // Rows

        private void OnRightDown(object sender, MouseButtonEventArgs e) => _menuRef = (e.OriginalSource as FrameworkElement)?.DataContext as GitRef;
        private GitRef? _menuRef;

        private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            GitRef? r = e.CursorLeft < 0 ? null : _menuRef; // negative when opened from the keyboard
            List<Control> items = !(List.SelectedItem is RowViewModel row) || List.SelectedItems.Count > 1 ? new List<Control>()
                : r != null && r.Kind != RefKind.Stash ? _actions.RefMenu(r) : _actions.RowMenu(row);
            if (items.Count == 0) { e.Handled = true; return; }
            Fill(List.ContextMenu, items);
        }

        private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is GitRef r) _actions.Switch(r);
        }

        // Files

        private void OnFileDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is FileViewModel file && Model.Details != null) _actions.OpenDiff(Model.Details, file.Change);
        }

        private void OnFileKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && FileList.SelectedItem is FileViewModel file && Model.Details != null) { _actions.OpenDiff(Model.Details, file.Change); e.Handled = true; }
        }

        private void OnFileMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (FileList.SelectedItem is FileViewModel file && Model.Details != null) Fill(FileList.ContextMenu, _actions.FileMenu(Model.Details, file.Change));
            else e.Handled = true;
        }
    }
}
