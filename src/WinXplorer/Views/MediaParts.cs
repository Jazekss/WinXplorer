using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinXplorer.Services;
using WinXplorer.ViewModels;

namespace WinXplorer.Views
{
    /// <summary>One picture or video of a media view (its thumbnail is loaded when something first shows it).</summary>
    public sealed class MediaEntry : ObservableObject
    {
        public string Path { get; init; }
        public string Name { get; init; }
        public bool IsVideo { get; init; }
        public bool IsFolder { get; init; }
        public string Title => IsFolder ? Name : System.IO.Path.GetFileNameWithoutExtension(Name);
        public Visibility VideoMark => IsVideo ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FolderMark => IsFolder ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ThumbMark => IsFolder ? Visibility.Collapsed : Visibility.Visible;
        /// <summary>Watched to the end: a tick on the thumbnail.</summary>
        public Visibility WatchedMark => IsVideo && VideoResume.Watched(Path) ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>How far it was watched: a thin line along the thumbnail's bottom.</summary>
        public double Progress => IsVideo ? VideoResume.Progress(Path) : 0;
        public Visibility ProgressMark => Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
        public GridLength ProgressDone => new(Math.Max(0.0001, Progress), GridUnitType.Star);
        public GridLength ProgressLeft => new(Math.Max(0.0001, 1 - Progress), GridUnitType.Star);
        public ImageSource FolderIcon => IconService.FolderIcon;

        public void Refresh()
        {
            OnPropertyChanged(nameof(WatchedMark)); OnPropertyChanged(nameof(Progress)); OnPropertyChanged(nameof(ProgressMark));
            OnPropertyChanged(nameof(ProgressDone)); OnPropertyChanged(nameof(ProgressLeft));
        }

        private ImageSource _thumb;
        private bool _asked;
        public ImageSource Thumb
        {
            get
            {
                if (!_asked && !IsFolder) { _asked = true; _ = Fill(); }
                return _thumb;
            }
        }
        private async Task Fill() { _thumb = await WxvPage.GetThumb(Path, 256); if (_thumb != null) OnPropertyChanged(nameof(Thumb)); }

        /// <summary>
        /// The look of a thumbnail: the picture filling a rounded box, a video mark, the watched tick / progress line, and the
        /// name sliding in at the bottom when the mouse is on it (<paramref name="nameAlways"/>: always under it).
        /// </summary>
        public static DataTemplate Template(double w, double h, bool nameAlways)
        {
            string name = nameAlways
                ? "<TextBlock Grid.Row='1' Text='{Binding Name}' FontSize='11.5' TextTrimming='CharacterEllipsis' TextAlignment='Center' Margin='2,3,2,0' Foreground='{DynamicResource FgBrush}'/>"
                : "<Border x:Name='nm' Background='#C0000000' VerticalAlignment='Bottom' Padding='5,2' Opacity='0' IsHitTestVisible='False' CornerRadius='0,0,4,4'>" +
                  "<TextBlock Text='{Binding Name}' FontSize='11' Foreground='White' TextTrimming='CharacterEllipsis'/></Border>";
            string trig = nameAlways ? "" :
                "<DataTemplate.Triggers><Trigger SourceName='root' Property='IsMouseOver' Value='True'><Setter TargetName='nm' Property='Opacity' Value='1'/></Trigger></DataTemplate.Triggers>";
            return (DataTemplate)System.Windows.Markup.XamlReader.Parse(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
                $"<Grid x:Name='root' Width='{w}' Margin='1' Background='Transparent'><Grid.RowDefinitions><RowDefinition Height='{h}'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>" +
                "<Border CornerRadius='4' ClipToBounds='True' Background='#20808080'><Grid>" +
                "<Image Source='{Binding Thumb}' Visibility='{Binding ThumbMark}' Stretch='UniformToFill' RenderOptions.BitmapScalingMode='HighQuality'/>" +
                "<Image Source='{Binding FolderIcon}' Visibility='{Binding FolderMark}' Width='40' Height='40' Stretch='Uniform' VerticalAlignment='Top' Margin='0,4,0,0'/>" +
                (nameAlways ? "" : "<TextBlock Visibility='{Binding FolderMark}' Text='{Binding Name}' FontSize='11' Foreground='{DynamicResource FgBrush}' TextTrimming='CharacterEllipsis' TextAlignment='Center' VerticalAlignment='Bottom' Margin='3,0,3,3'/>") +
                "</Grid></Border>" +
                "<Border Visibility='{Binding VideoMark}' Background='#A0000000' CornerRadius='3' Padding='4,1' Margin='4' HorizontalAlignment='Left' VerticalAlignment='Top'>" +
                "<TextBlock Text='&#xE714;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='White'/></Border>" +
                "<Border Visibility='{Binding WatchedMark}' Background='#E02E9E4F' CornerRadius='9' Width='18' Height='18' Margin='4' HorizontalAlignment='Right' VerticalAlignment='Top'>" +
                "<TextBlock Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='White' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
                "<Grid Visibility='{Binding ProgressMark}' Height='3' VerticalAlignment='Bottom' Margin='3,0,3,2'><Grid.ColumnDefinitions>" +
                "<ColumnDefinition Width='{Binding ProgressDone}'/><ColumnDefinition Width='{Binding ProgressLeft}'/></Grid.ColumnDefinitions>" +
                "<Border Background='{DynamicResource AccentBrush}'/><Border Grid.Column='1' Background='#60FFFFFF'/></Grid>" +
                name + "</Grid>" + trig + "</DataTemplate>");
        }
    }

    /// <summary>
    /// The bar under a video: play / pause, the time line, the time, sound (mute and loudness), full screen – and, for a
    /// video that was left off half way, a quiet "Go on from 12:34?  Yes  No" next to the play button. Not answering
    /// is fine: Play starts from the beginning and the place is still offered next time.
    /// </summary>
    public sealed class VideoBar : Border
    {
        public static double Volume = 0.7;
        public static bool Muted;

        public MediaElement Media { get; }
        public bool Playing { get; private set; }
        public string Path { get; private set; }
        public event Action FullscreenRequested;
        public event Action<bool> PlayingChanged;

        private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0), IsMoveToPointEnabled = true };
        private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), Foreground = Brushes.White };
        private readonly TextBlock _playGlyph = Glyph("", 14);
        private readonly TextBlock _muteGlyph = Glyph("", 14);
        private readonly Slider _vol = new() { Minimum = 0, Maximum = 1, Width = 80, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, Margin = new Thickness(0, 0, 6, 0) };
        private readonly StackPanel _ask = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(4, 0, 4, 0) };
        private readonly TextBlock _askText = new() { Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly PlayClock _clock = new();
        private bool _seeking, _askResume, _autoPlay;
        private TimeSpan? _startAt, _offer;

        private static TextBlock Glyph(string g, double size)
        {
            var t = new TextBlock { Text = g, Foreground = Brushes.White, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            return t;
        }

        private Button Btn(UIElement content, string tip, Action a)
        {
            var b = new Button { Style = (Style)FindResource("IconBtn"), Width = 34, Height = 30, Content = content, ToolTip = tip, Focusable = false };
            b.Click += (_, _) => a();
            return b;
        }

        private Button Small(string text, Action a)
        {
            var b = new Button { Style = (Style)FindResource("SubtleBtn"), Content = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 12 }, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(2, 0, 0, 0), Focusable = false };
            b.Click += (_, _) => a();
            return b;
        }

        public VideoBar(MediaElement media, bool fullscreenButton = true)
        {
            Media = media;
            Background = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0));
            CornerRadius = new CornerRadius(6);
            Height = 36;
            VerticalAlignment = VerticalAlignment.Bottom;
            var g = new Grid();
            foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var play = Btn(_playGlyph, Loc.T("WxvPlayPause"), Toggle);
            g.Children.Add(play);
            _ask.Children.Add(_askText);
            _ask.Children.Add(Small(Loc.T("ResumeYes"), () => { var at = _offer; HideAsk(); if (at is TimeSpan t) { Media.Position = t; SetPlaying(true); } }));
            _ask.Children.Add(Small(Loc.T("ResumeNo"), () => { HideAsk(); if (Path != null) VideoResume.Forget(Path); }));
            Grid.SetColumn(_ask, 1); g.Children.Add(_ask);
            Grid.SetColumn(_seek, 2); g.Children.Add(_seek);
            Grid.SetColumn(_time, 3); g.Children.Add(_time);
            var mute = Btn(_muteGlyph, Loc.T("MuteTip"), () => { Muted = Media.IsMuted = !Media.IsMuted; UpdateSound(); });
            Grid.SetColumn(mute, 4); g.Children.Add(mute);
            Grid.SetColumn(_vol, 5); g.Children.Add(_vol);
            if (fullscreenButton)
            {
                var fs = Btn(Glyph("", 14), Loc.T("Fullscreen"), () => FullscreenRequested?.Invoke());
                Grid.SetColumn(fs, 6); g.Children.Add(fs);
            }
            Child = g;

            _vol.Value = Volume;
            _vol.ValueChanged += (_, _) => { Volume = Media.Volume = _vol.Value; if (Muted && Volume > 0) { Muted = Media.IsMuted = false; } UpdateSound(); };
            _seek.PreviewMouseDown += (_, _) => _seeking = true;
            _seek.PreviewMouseUp += (_, _) => { _seeking = false; Media.Position = TimeSpan.FromSeconds(_seek.Value); };
            _seek.ValueChanged += (_, _) => { if (_seeking) Media.Position = TimeSpan.FromSeconds(_seek.Value); };
            _tick.Tick += (_, _) => UpdateTime();
            Media.MediaOpened += OnOpened;
            Media.MediaEnded += OnEnded;
            Media.MediaFailed += (_, _) => { if (Path != null) ShowNotice(Loc.T("MediaCantPlay")); };
            Notice.Child = _noticeBody;
        }

        /// <summary>Why a video doesn't play (or has no picture) and the Store package that helps; the page puts it over the video.</summary>
        public Border Notice { get; } = new()
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x20, 0x20, 0x20)), CornerRadius = new CornerRadius(8), Padding = new Thickness(22, 16, 22, 16), MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        private readonly StackPanel _noticeBody = new();

        private void ShowNotice(string text)
        {
            var need = FileTypes.MissingForMedia(Path);
            _noticeBody.Children.Clear();
            _noticeBody.Children.Add(new TextBlock { Text = need.Count > 0 && !Media.HasAudio ? Loc.T("CodecNeeded") : text, Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            foreach (var n in need)
            {
                var b = new Button { Content = n.GetText, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Focusable = false };
                b.SetResourceReference(StyleProperty, "AccentBtn");
                b.Click += (_, _) => FileTypes.OpenStore(n.Id);
                _noticeBody.Children.Add(b);
            }
            SetPlaying(false);
            Notice.Visibility = Visibility.Visible;
        }

        private void UpdateSound()
        {
            _muteGlyph.Text = Muted || Volume <= 0 ? "" : Volume < 0.34 ? "" : Volume < 0.67 ? "" : "";
        }

        /// <summary>Opens a video: the first frame shows; it plays at once only with <paramref name="autoPlay"/>.</summary>
        public void Load(string path, bool autoPlay, bool askResume = true, TimeSpan? startAt = null)
        {
            Close();
            Path = path;
            Notice.Visibility = Visibility.Collapsed;
            _autoPlay = autoPlay; _askResume = askResume; _startAt = startAt;
            Media.IsMuted = Muted;
            Media.Volume = Volume;
            UpdateSound();
            Media.Source = new Uri(path);
            Media.Play();
            if (!autoPlay) Media.Pause();
            SetPlaying(autoPlay);
        }

        private void OnOpened(object sender, RoutedEventArgs e)
        {
            if (Media.Source == null) return;
            if (!Media.HasVideo && Path != null) ShowNotice(Loc.T("VideoNoCodec"));
            _seek.Maximum = Math.Max(1, Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan.TotalSeconds : 1);
            if (_startAt is TimeSpan at) { Media.Position = at; _startAt = null; }
            else if (_askResume && Path != null && VideoResume.Resume(Path) is TimeSpan pos)
            {
                if (_autoPlay) Media.Position = pos;   // asked already ("go on watching?"): straight on
                else { _offer = pos; _askText.Text = Loc.F("ResumeAsk", VideoResume.Format(pos)); _ask.Visibility = Visibility.Visible; }
            }
            UpdateTime();
        }

        private void OnEnded(object sender, RoutedEventArgs e)
        {
            if (Path != null && Media.NaturalDuration.HasTimeSpan) VideoResume.Ended(Path, Media.NaturalDuration.TimeSpan);
            _clock.Reset();
            Media.Pause();
            Media.Position = TimeSpan.Zero;
            SetPlaying(false);
        }

        private void HideAsk() { _ask.Visibility = Visibility.Collapsed; _offer = null; }

        public void Toggle()
        {
            if (Media.Source == null) return;
            if (!Playing && _ask.Visibility == Visibility.Visible) HideAsk();   // played without answering: from the start
            SetPlaying(!Playing);
        }

        public void SetPlaying(bool on)
        {
            if (Media.Source == null) on = false;
            if (on) Media.Play(); else if (Media.Source != null) Media.Pause();
            Playing = on;
            _clock.Run(on);
            _playGlyph.Text = on ? "" : "";
            if (on) _tick.Start(); else _tick.Stop();
            UpdateTime();
            PlayingChanged?.Invoke(on);
        }

        public void Seek(double seconds)
        {
            if (Media.Source == null || !Media.NaturalDuration.HasTimeSpan) return;
            var t = Media.Position + TimeSpan.FromSeconds(seconds);
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t > Media.NaturalDuration.TimeSpan) t = Media.NaturalDuration.TimeSpan;
            Media.Position = t;
            UpdateTime();
        }

        public void ChangeVolume(double d) => _vol.Value = Math.Clamp(_vol.Value + d, 0, 1);

        /// <summary>Tells the resume list how far it got (and how long it really played).</summary>
        public void Report()
        {
            if (Path != null && Media.Source != null && Media.NaturalDuration.HasTimeSpan)
                VideoResume.Report(Path, Media.Position, Media.NaturalDuration.TimeSpan, _clock.Seconds);
            _clock.Reset();
            _clock.Run(Playing);
        }

        public TimeSpan Position => Media.Source != null ? Media.Position : TimeSpan.Zero;

        public void Close()
        {
            Report();
            _tick.Stop();
            HideAsk();
            Playing = false;
            _clock.Reset();
            _playGlyph.Text = "";
            if (Media.Source != null) { try { Media.Stop(); Media.Close(); } catch { } Media.Source = null; }
            Path = null;
            Notice.Visibility = Visibility.Collapsed;
            _time.Text = "";
            _seek.Value = 0;
        }

        private void UpdateTime()
        {
            if (Media.Source == null) return;
            var pos = Media.Position;
            var len = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan : TimeSpan.Zero;
            if (!_seeking) _seek.Value = Math.Min(_seek.Maximum, pos.TotalSeconds);
            _time.Text = VideoResume.Format(pos) + " / " + VideoResume.Format(len);
        }
    }
}
