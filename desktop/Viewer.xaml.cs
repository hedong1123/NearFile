using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NearFile;

public partial class Viewer : Window
{
    public BitmapSource? Photo { get; set; }
    public string? VideoFile { get; set; }
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    bool playing, updating;
    public Viewer()
    {
        InitializeComponent();
        timer.Tick += (_, _) =>
        {
            if (Timeline.IsMouseCaptureWithin) return;
            updating = true;
            Timeline.Value = Player.Position.TotalSeconds;
            Position.Text = $"{Format(Timeline.Value)} / {Format(Timeline.Maximum)}";
            updating = false;
        };
    }
    static string Format(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    void Start(object sender, RoutedEventArgs e)
    {
        if (VideoFile == null) { Picture.Source = Photo; return; }
        Player.Visibility = Visibility.Visible;
        Player.Source = new Uri(VideoFile);
        Player.Play();
        playing = true;
    }
    void Opened(object sender, RoutedEventArgs e)
    {
        Controls.Visibility = Visibility.Visible;
        if (Player.NaturalDuration.HasTimeSpan) Timeline.Maximum = Player.NaturalDuration.TimeSpan.TotalSeconds;
        else Timeline.IsEnabled = false;
        timer.Start();
    }
    void Unavailable(object sender, ExceptionRoutedEventArgs e)
    {
        Warning.Text = "Windows 无法播放此格式。可关闭预览后复制原文件。";
        timer.Stop();
        Controls.Visibility = Visibility.Collapsed;
    }
    void Ended(object sender, RoutedEventArgs e)
    {
        Player.Stop();
        playing = false;
        Toggle.Content = "播放";
    }
    void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating && timer.IsEnabled) Player.Position = TimeSpan.FromSeconds(e.NewValue);
    }
    void PlayPause(object sender, RoutedEventArgs e)
    {
        if (playing) Player.Pause(); else Player.Play();
        playing = !playing;
        Toggle.Content = playing ? "暂停" : "播放";
    }
    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        if (e.Key == Key.Space && timer.IsEnabled) { PlayPause(sender, e); e.Handled = true; }
    }
    void Stop(object? sender, EventArgs e) { timer.Stop(); Player.Close(); }
}
