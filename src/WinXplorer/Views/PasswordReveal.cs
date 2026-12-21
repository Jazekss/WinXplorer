using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinXplorer.Views
{
    /// <summary>
    /// A password field with an eye button on its right: pressing it shows what was typed (and hides it again).
    /// The PasswordBox stays the source of the text – <c>box.Password</c> keeps working as before.
    /// </summary>
    public static class PasswordReveal
    {
        public static FrameworkElement Wrap(PasswordBox box)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new TextBox
            {
                Visibility = Visibility.Collapsed,
                Height = box.Height,
                Padding = box.Padding,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            foreach (var (dp, key) in new[] { (Control.BackgroundProperty, "ContentBrush"), (Control.ForegroundProperty, "FgBrush"), (Control.BorderBrushProperty, "BorderBrush"), (System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "FgBrush") })
                text.SetResourceReference(dp, key);
            // the same colours as the password field it stands in for
            text.Background = box.Background; text.Foreground = box.Foreground;
            box.IsEnabledChanged += (_, _) => text.IsEnabled = box.IsEnabled;

            bool sync = false;
            box.PasswordChanged += (_, _) => { if (sync) return; sync = true; text.Text = box.Password; sync = false; };
            text.TextChanged += (_, _) => { if (sync) return; sync = true; box.Password = text.Text; sync = false; };

            var eye = new Button
            {
                Content = "\uE7B3",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Width = 32,
                Height = box.Height,
                Margin = new Thickness(4, 0, 0, 0),
                Focusable = false,
                ToolTip = Services.Loc.T("PasswordShow"),
            };
            if (Application.Current?.TryFindResource("SubtleBtn") is Style st) eye.Style = st;
            box.IsEnabledChanged += (_, _) => eye.IsEnabled = box.IsEnabled;
            eye.IsEnabled = box.IsEnabled;
            eye.Click += (_, _) =>
            {
                bool show = text.Visibility != Visibility.Visible;
                if (show) { sync = true; text.Text = box.Password; sync = false; }
                text.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                box.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
                eye.Content = show ? "\uED1A" : "\uE7B3";   // eye with a line through it: "hide"
                eye.ToolTip = Services.Loc.T(show ? "PasswordHide" : "PasswordShow");
                if (show) { text.Focus(); text.CaretIndex = text.Text.Length; } else box.Focus();
            };

            // the parent may have styled the box already: take its colours once it's shown
            box.Loaded += (_, _) => { text.Background = box.Background; text.Foreground = box.Foreground; text.BorderBrush = box.BorderBrush; };

            Grid.SetColumn(box, 0); Grid.SetColumn(text, 0); Grid.SetColumn(eye, 1);
            grid.Children.Add(box); grid.Children.Add(text); grid.Children.Add(eye);
            return grid;
        }
    }
}
