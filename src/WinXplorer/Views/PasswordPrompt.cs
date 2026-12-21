using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>"This archive is protected – enter its password" (the characters are hidden).</summary>
    public sealed class PasswordPrompt : Window
    {
        private readonly PasswordBox _box = new() { Height = 30, Padding = new Thickness(6, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly CheckBox _remember = new() { Margin = new Thickness(0, 10, 0, 0) };
        private readonly System.Func<string, bool> _check;
        private TextBlock _bad;
        private string _result;

        /// <summary>
        /// The password (checked with <paramref name="check"/> – a wrong one is said here and asked again) and whether to keep it
        /// until the archive is closed; null when cancelled. <paramref name="wrong"/>: the last one didn't fit.
        /// </summary>
        public static (string password, bool remember)? Ask(string archiveName, bool wrong, System.Func<string, bool> check = null)
        {
            var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
            var w = new PasswordPrompt(archiveName, wrong, check);
            if (owner != null && owner.IsVisible) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.ShowDialog();
            return w._result == null ? null : (w._result, w._remember.IsChecked == true);
        }

        private PasswordPrompt(string archiveName, bool wrong, System.Func<string, bool> check)
        {
            _check = check;
            Title = "WinXplorer";
            Width = 420; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Icon = App.LoadAppIcon();
            SourceInitialized += (_, _) => ThemeManager.ApplyWindowFrame(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            SetResourceReference(BackgroundProperty, "BarBrush");
            SetResourceReference(ForegroundProperty, "FgBrush");
            SetResourceReference(FontFamilyProperty, "UiFont");

            var head = new DockPanel();
            var icon = new TextBlock { Text = "\uE72E", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            DockPanel.SetDock(icon, Dock.Left);
            head.Children.Add(icon);
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = Loc.T("ArchivePasswordTitle"), FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var name = new TextBlock { Text = archiveName, Margin = new Thickness(0, 4, 0, 10), TextWrapping = TextWrapping.Wrap };
            name.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            texts.Children.Add(name);
            _bad = new TextBlock { Text = Loc.T("ArchivePasswordWrong"), Margin = new Thickness(0, 0, 0, 8), Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x5A, 0x5A)), TextWrapping = TextWrapping.Wrap, Visibility = wrong ? Visibility.Visible : Visibility.Collapsed };
            texts.Children.Add(_bad);
            _box.SetResourceReference(BackgroundProperty, "ContentBrush");
            _box.SetResourceReference(ForegroundProperty, "FgBrush");
            _box.SetResourceReference(BorderBrushProperty, "BorderBrush");
            _box.SetResourceReference(PasswordBox.CaretBrushProperty, "FgBrush");
            texts.Children.Add(PasswordReveal.Wrap(_box));
            _remember.Content = new TextBlock { Text = Loc.T("ArchivePasswordRemember"), TextWrapping = TextWrapping.Wrap };
            _remember.SetResourceReference(ForegroundProperty, "FgBrush");
            texts.Children.Add(_remember);
            head.Children.Add(texts);

            var ok = new Button { Content = Loc.T("OK"), Style = (Style)FindResource("AccentBtn"), MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), IsDefault = true };
            ok.Click += async (_, _) =>
            {
                var pw = _box.Password;
                if (_check != null)
                {
                    // checked here: a wrong password is said at once and can be typed again
                    IsEnabled = false; Cursor = Cursors.Wait;
                    bool fits;
                    try { fits = await System.Threading.Tasks.Task.Run(() => _check(pw)); }
                    finally { IsEnabled = true; Cursor = null; }
                    if (!fits)
                    {
                        _bad.Visibility = Visibility.Visible;
                        _box.Clear(); _box.Focus(); Keyboard.Focus(_box);
                        return;
                    }
                }
                _result = pw; Close();
            };
            var cancel = new Button { Content = Loc.T("Cancel"), Style = (Style)FindResource("SubtleBtn"), MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            cancel.Click += (_, _) => Close();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);

            var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
            root.Children.Add(head);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (_, _) => { Activate(); _box.Focus(); Keyboard.Focus(_box); };
        }
    }
}
