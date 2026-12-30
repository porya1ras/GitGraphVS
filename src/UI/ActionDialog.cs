using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GitGraph.UI
{
    /// <summary>A small dialog that asks for the details of one action.</summary>
    public sealed class ActionDialog : Window
    {
        private readonly StackPanel _fields = new StackPanel();
        private readonly TextBlock _error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        private readonly Button _accept;

        public ActionDialog(string title, string message, string accept, ResourceDictionary? theme = null)
        {
            if (theme != null) Resources.MergedDictionaries.Add(theme);
            Resources.MergedDictionaries.Insert(0, new ResourceDictionary { Source = new Uri("/GitGraph.UI;component/Styles.xaml", UriKind.Relative) });
            Title = title;
            Width = 460;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "GG.Background");
            SetResourceReference(ForegroundProperty, "GG.Text");
            _error.SetResourceReference(TextBlock.ForegroundProperty, "GG.Error");

            _accept = new Button { Content = accept, IsDefault = true, MinWidth = 90 };
            _accept.Click += OnAccept;
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            buttons.Children.Add(_accept);
            buttons.Children.Add(cancel);
            var content = new StackPanel { Margin = new Thickness(16) };
            content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(_fields);
            content.Children.Add(_error);
            content.Children.Add(buttons);
            Content = content;
            Loaded += (s, e) =>
            {
                TextBox? first = _fields.Children.OfType<TextBox>().FirstOrDefault();
                if (first == null) return;
                first.Focus();
                first.SelectAll();
            };
        }

        /// <summary>Returns a message when the input is not acceptable, otherwise null.</summary>
        public Func<Task<string?>>? Validate { get; set; }

        public TextBox AddText(string label, string value = "", bool multiline = false)
        {
            AddLabel(label);
            var box = new TextBox { Text = value };
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            if (multiline) { box.AcceptsReturn = true; box.Height = 70; box.TextWrapping = TextWrapping.Wrap; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            _fields.Children.Add(box);
            return box;
        }

        public CheckBox AddCheck(string label, bool value = false)
        {
            var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 10, 0, 0) };
            _fields.Children.Add(box);
            return box;
        }

        /// <summary>Adds radio buttons and returns a function that gives the chosen value.</summary>
        public Func<T> AddChoice<T>(string label, IReadOnlyList<(string Text, T Value)> options, int selected = 0)
        {
            AddLabel(label);
            RadioButton[] buttons = options.Select((o, i) => new RadioButton { Content = o.Text, IsChecked = i == selected, Margin = new Thickness(0, 4, 0, 0) }).ToArray();
            var group = new StackPanel();
            foreach (RadioButton button in buttons) group.Children.Add(button);
            _fields.Children.Add(group);
            return () => options[Math.Max(0, Array.FindIndex(buttons, b => b.IsChecked == true))].Value;
        }

        private void AddLabel(string label) => _fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 4) });

        private async void OnAccept(object sender, RoutedEventArgs e)
        {
            if (Validate != null)
            {
                _accept.IsEnabled = false;
                string? error;
                try { error = await Validate(); }
                catch (Exception ex) { error = ex.Message; }
                _accept.IsEnabled = true;
                if (!IsVisible) return; // cancelled in the meantime
                if (error != null) { _error.Text = error; _error.Visibility = Visibility.Visible; return; }
            }
            DialogResult = true;
        }
    }
}
