using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// "A new WinXplorer is out": a small bubble under the update button that blocks nothing. The new version is downloaded in
    /// the background; then WinXplorer restarts with its windows and tabs as they were – now, or when it is closed.
    /// </summary>
    public static class UpdateBubble
    {
        private static Popup _open;

        public static void Show(Window owner, UIElement target, UpdateCheck.Info info, bool skipped = false)
        {
            if (info == null || owner == null) return;
            UpdateCheck.MarkAnnounced(info);
            if (_open != null) _open.IsOpen = false;

            var title = new TextBlock { Text = Loc.F("UpdateTitle", info.Version.ToString(3)), FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var text = new TextBlock { Text = (skipped ? Loc.T("UpdateSkipped") + " " : "") + Loc.F("UpdateHow", UpdateCheck.Current.ToString(3)), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            var bar = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
            var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var body = new StackPanel();
            body.Children.Add(title); body.Children.Add(text); body.Children.Add(bar); body.Children.Add(buttons);

            var card = new Border { Child = body, Width = 390, Margin = new Thickness(12), Padding = new Thickness(18, 14, 18, 12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35 } };
            card.SetResourceReference(Border.BackgroundProperty, "BarBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            System.Windows.Documents.TextElement.SetFontFamily(card, owner.FontFamily);
            card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "FgBrush");

            var pop = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.Fade, Child = card };
            // goes away by itself, unless the mouse is on it or something is being downloaded
            var hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            hide.Tick += (_, _) => { if (!card.IsMouseOver) pop.IsOpen = false; };
            CancellationTokenSource cts = null;
            void OwnerClosed(object s, EventArgs e) => pop.IsOpen = false;
            owner.Closed += OwnerClosed;
            pop.Closed += (_, _) => { hide.Stop(); cts?.Cancel(); owner.Closed -= OwnerClosed; if (_open == pop) _open = null; };

            Button Add(string label, bool accent, Action click)
            {
                var b = new Button { Content = label, Padding = new Thickness(13, 5, 13, 5), Margin = new Thickness(0, 0, 8, 6) };
                b.SetResourceReference(FrameworkElement.StyleProperty, accent ? "AccentBtn" : "SubtleBtn");
                b.Click += (_, _) => click();
                buttons.Children.Add(b);
                return b;
            }

            void Offer()
            {
                buttons.Children.Clear();
                if (info.Installer != null) Add(Loc.T("UpdateInstall"), true, Download);
                Add(Loc.T("UpdatePage"), false, () => { FileOps.OpenUrl(info.Page ?? UpdateCheck.ReleasesUrl); pop.IsOpen = false; });
                Add(Loc.T("UpdateLater"), false, () => pop.IsOpen = false);
            }

            async void Download()
            {
                hide.Stop();
                buttons.Children.Clear();
                Add(Loc.T("Cancel"), false, () => pop.IsOpen = false);
                bar.Visibility = Visibility.Visible; bar.IsIndeterminate = true;
                text.Text = Loc.T("UpdateDownloading");
                cts = new CancellationTokenSource();
                try
                {
                    // the version found may be hours old: always straight to the newest one
                    try { if (await UpdateCheck.CheckNow() is { Installer: not null } latest) info = latest; } catch { }
                    var file = await UpdateCheck.Download(info, new Progress<double>(p => { bar.IsIndeterminate = false; bar.Value = p; }), cts.Token);
                    if (file == null) throw new InvalidOperationException();
                    cts = null;
                    bar.Visibility = Visibility.Collapsed;
                    title.Text = Loc.F("UpdateReady", info.Version.ToString(3));
                    text.Text = Loc.T("UpdateReadyText");
                    buttons.Children.Clear();
                    Add(Loc.T("UpdateRestart"), true, () =>
                    {
                        try { UpdateCheck.RunInstaller(file, true); pop.IsOpen = false; }
                        catch (Exception ex) { Failed(ex); }
                    });
                    Add(Loc.T("UpdateAfterClose"), false, () => { UpdateCheck.InstallOnExit(file); pop.IsOpen = false; Notify.Show(Loc.T("UpdateAfterCloseSet")); });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Failed(ex); }
            }

            void Failed(Exception ex)
            {
                cts = null;
                bar.Visibility = Visibility.Collapsed;
                text.Text = Loc.T("UpdateFailed") + (string.IsNullOrEmpty(ex.Message) ? "" : "\n" + ex.Message);
                Offer();
            }

            Offer();
            _open = pop;
            pop.IsOpen = true;
            hide.Start();
        }
    }
}
