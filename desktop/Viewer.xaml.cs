using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NearFile;

public partial class Viewer : Window
{
    public BitmapSource? Photo { get; set; }
    public string? VideoFile { get; set; }
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    VideoOrientation orientation;
    bool playing, updating, fullscreen;
    WindowState previousState;
    int autoAngle, turns;
    double zoom = 1;
    Vector offset;
    Point? anchor;
    DateTime lastActivity;
    bool IsVideo => VideoFile != null;

    public Viewer()
    {
        InitializeComponent();
        timer.Tick += (_, _) =>
        {
            if (fullscreen && !Toolbar.IsMouseOver && !Timeline.IsMouseCaptureWithin && anchor == null &&
                (DateTime.UtcNow - lastActivity).TotalSeconds > 2.5)
            {
                Toolbar.Visibility = Visibility.Collapsed;
                Stage.Cursor = Cursors.None;
            }
            if (!Controls.IsVisible || Timeline.IsMouseCaptureWithin) return;
            updating = true;
            Timeline.Value = Player.Position.TotalSeconds;
            Position.Text = Format(Timeline.Value) + (Timeline.IsEnabled ? " / " + Format(Timeline.Maximum) : "");
            updating = false;
        };
    }

    static string Format(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    void Start(object sender, RoutedEventArgs e)
    {
        Keyboard.Focus(this);
        timer.Start();
        if (!IsVideo)
        {
            Picture.Source = Photo;
            ArrangeSurface();
            return;
        }
        ZoomTools.Visibility = Visibility.Collapsed;
        Warning.Text = "正在打开视频…";
        orientation = VideoOrientation.Read(VideoFile!);
        Player.Visibility = Visibility.Visible;
        Player.Source = new Uri(VideoFile!);
        Player.Play();
        playing = true;
    }
    void Opened(object sender, RoutedEventArgs e)
    {
        Warning.Text = "";
        Controls.Visibility = Visibility.Visible;
        autoAngle = orientation.ForPlayer(Player.NaturalVideoWidth, Player.NaturalVideoHeight);
        ArrangeSurface();
        if (Player.NaturalDuration.HasTimeSpan) Timeline.Maximum = Player.NaturalDuration.TimeSpan.TotalSeconds;
        else Timeline.IsEnabled = false;
    }
    void Unavailable(object sender, ExceptionRoutedEventArgs e)
    {
        Warning.Text = "Windows 无法播放此格式。可关闭预览后复制原文件。";
        Controls.Visibility = Visibility.Collapsed;
        playing = false;
    }
    void Ended(object sender, RoutedEventArgs e)
    {
        Player.Stop();
        playing = false;
        Toggle.Content = "\uE768";
    }
    void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating && Controls.IsVisible) Player.Position = TimeSpan.FromSeconds(e.NewValue);
    }
    void PlayPause(object sender, RoutedEventArgs e)
    {
        if (playing) Player.Pause(); else Player.Play();
        playing = !playing;
        Toggle.Content = playing ? "\uE769" : "\uE768";
    }

    // Fit the rotated bounds, but keep the decoder surface in its native aspect ratio.
    void ArrangeSurface()
    {
        if (!IsLoaded) return;
        double w = IsVideo ? Player.NaturalVideoWidth : Photo?.PixelWidth ?? 0;
        double h = IsVideo ? Player.NaturalVideoHeight : Photo?.PixelHeight ?? 0;
        double vw = Stage.ActualWidth, vh = Stage.ActualHeight;
        if (w <= 0 || h <= 0 || vw <= 0 || vh <= 0) return;
        int angle = (autoAngle + turns * 90) % 360;
        bool swap = angle is 90 or 270;
        double bw = swap ? h : w, bh = swap ? w : h;
        double scale = Math.Min(vw / bw, vh / bh) * zoom;
        double dx = Math.Max(0, (bw * scale - vw) / 2);
        double dy = Math.Max(0, (bh * scale - vh) / 2);
        offset.X = Math.Clamp(offset.X, -dx, dx);
        offset.Y = Math.Clamp(offset.Y, -dy, dy);
        Surface.Width = w * scale;
        Surface.Height = h * scale;
        Rotation.Angle = angle;
        Canvas.SetLeft(Surface, (vw - Surface.Width) / 2 + offset.X);
        Canvas.SetTop(Surface, (vh - Surface.Height) / 2 + offset.Y);
        ZoomLevel.Content = $"{zoom:P0}";
        UpdateCursor();
    }
    void Resized(object sender, SizeChangedEventArgs e) => ArrangeSurface();
    void Rotate(int direction)
    {
        turns = (turns + direction + 4) % 4;
        offset = default;
        ArrangeSurface();
    }
    void TurnLeft(object sender, RoutedEventArgs e) => Rotate(-1);
    void TurnRight(object sender, RoutedEventArgs e) => Rotate(1);
    void ResetZoom(object sender, RoutedEventArgs e)
    {
        zoom = 1;
        offset = default;
        ArrangeSurface();
    }
    void ChangeZoom(double factor, Point? focus = null)
    {
        if (IsVideo) return;
        double next = Math.Clamp(zoom * factor, .25, 8);
        var center = new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2);
        Vector pivot = (focus ?? center) - center;
        offset = pivot + (offset - pivot) * (next / zoom);
        zoom = next;
        ArrangeSurface();
    }
    void ZoomIn(object sender, RoutedEventArgs e) => ChangeZoom(1.25);
    void ZoomOut(object sender, RoutedEventArgs e) => ChangeZoom(.8);
    void Wheel(object sender, MouseWheelEventArgs e)
    {
        ChangeZoom(Math.Pow(1.2, e.Delta / 120d), e.GetPosition(Stage));
    }
    void UpdateCursor() => Stage.Cursor = anchor.HasValue ? Cursors.SizeAll :
        zoom > 1 ? Cursors.Hand : Cursors.Arrow;
    void Press(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (IsVideo) ToggleFull(sender, e);
            else if (zoom != 1) ResetZoom(sender, e);
            else ChangeZoom(2, e.GetPosition(Stage));
            return;
        }
        if (zoom <= 1) return;
        anchor = e.GetPosition(Stage);
        Stage.CaptureMouse();
        UpdateCursor();
    }
    void Pan(object sender, MouseEventArgs e)
    {
        if (anchor is not Point start) return;
        Point end = e.GetPosition(Stage);
        offset += end - start;
        anchor = end;
        ArrangeSurface();
    }
    void Release(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();
    void CaptureEnded(object sender, MouseEventArgs e) { anchor = null; UpdateCursor(); }

    void ToggleFull(object sender, RoutedEventArgs e)
    {
        fullscreen = !fullscreen;
        if (fullscreen)
        {
            previousState = WindowState;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = previousState;
        }
        Grid.SetRow(Toolbar, fullscreen ? 0 : 1);
        FullIcon.Text = fullscreen ? "\uE73F" : "\uE740";
        FullLabel.Text = fullscreen ? "退出全屏" : "全屏";
        Reveal();
    }
    void Reveal()
    {
        lastActivity = DateTime.UtcNow;
        Toolbar.Visibility = Visibility.Visible;
        UpdateCursor();
    }
    void ShowTools(object sender, MouseEventArgs e)
    {
        if (fullscreen) Reveal();
    }
    void KeyPressed(object sender, KeyEventArgs e)
    {
        Reveal();
        switch (e.Key)
        {
            case Key.Escape:
                if (fullscreen) ToggleFull(sender, e);
                else Close();
                break;
            case Key.F11: ToggleFull(sender, e); break;
            case Key.R: Rotate(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); break;
            case Key.Space when IsVideo && Controls.IsVisible: PlayPause(sender, e); break;
            case Key.Add or Key.OemPlus: ZoomIn(sender, e); break;
            case Key.Subtract or Key.OemMinus: ZoomOut(sender, e); break;
            case Key.D0 or Key.NumPad0: ResetZoom(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }
    void Stop(object? sender, EventArgs e) { timer.Stop(); Player.Close(); }
}
