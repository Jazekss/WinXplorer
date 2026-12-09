using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>"A new WinXplorer is out": download and install it, open its page, or later.</summary>
    public sealed class UpdateWindow : Window
    {
        private readonly UpdateCheck.Info _info;
        private readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 0) };
        private readonly TextBlock _status = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        private readonly Button _install, _page, _later;
        private CancellationTokenSource _cts;

        public static void ShowFor(Window owner, UpdateCheck.Info info)
        {
            if (info == null) return;
            UpdateCheck.MarkAnnounced(info);
            var w = new UpdateWindow(info) { Owner = owner, WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen };
            w.ShowDialog();
        }

        private UpdateWindow(UpdateCheck.Info info)
        {
            _info = info;
            Title = "WinXplorer";
            Width = 460; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Icon = App.LoadAppIcon();
            SourceInitialized += (_, _) => ThemeManager.ApplyWindowFrame(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            SetResourceReference(BackgroundProperty, "BarBrush");
            SetResourceReference(ForegroundProperty, "FgBrush");
            SetResourceReference(FontFamilyProperty, "UiFont");

            var head = new DockPanel();
            var icon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 30, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            DockPanel.SetDock(icon, Dock.Left);
            head.Children.Add(icon);
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = Loc.F("UpdateTitle", info.Version.ToString(3)), FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var sub = new TextBlock { Text = Loc.F("UpdateText", UpdateCheck.Current.ToString(3)), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            texts.Children.Add(sub);
            texts.Children.Add(_bar);
            _status.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            texts.Children.Add(_status);
            head.Children.Add(texts);

            _install = new Button { Content = Loc.T("UpdateInstall"), Style = (Style)FindResource("AccentBtn"), Padding = new Thickness(14, 5, 14, 5), IsDefault = true, Visibility = info.Installer != null ? Visibility.Visible : Visibility.Collapsed };
            _install.Click += async (_, _) => await Install();
            _page = new Button { Content = Loc.T("UpdatePage"), Style = (Style)FindResource("SubtleBtn"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
            _page.Click += (_, _) => { FileOps.OpenUrl(info.Page ?? UpdateCheck.ReleasesUrl); Close(); };
            _later = new Button { Content = Loc.T("UpdateLater"), Style = (Style)FindResource("SubtleBtn"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            _later.Click += (_, _) => Close();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            buttons.Children.Add(_install); buttons.Children.Add(_page); buttons.Children.Add(_later);

            var root = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
            root.Children.Add(head);
            root.Children.Add(buttons);
            Content = root;
            Closing += (_, _) => _cts?.Cancel();
        }

        private async System.Threading.Tasks.Task Install()
        {
            _install.IsEnabled = _page.IsEnabled = false;
            _bar.Visibility = _status.Visibility = Visibility.Visible;
            _bar.IsIndeterminate = _info.Size <= 0;
            _status.Text = Loc.T("UpdateDownloading");
            _cts = new CancellationTokenSource();
            try
            {
                var file = await UpdateCheck.Download(_info, new Progress<double>(p => { _bar.IsIndeterminate = false; _bar.Value = p; }), _cts.Token);
                if (file == null) throw new Exception();
                _status.Text = Loc.T("UpdateStarting");
                UpdateCheck.RunInstaller(file);
                Close();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _bar.Visibility = Visibility.Collapsed;
                _status.Text = Loc.T("UpdateFailed") + (string.IsNullOrEmpty(ex.Message) ? "" : "\n" + ex.Message);
                _install.IsEnabled = _page.IsEnabled = true;
            }
        }
    }
}
