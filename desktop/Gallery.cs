using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NearFile;

public partial class MainWindow
{
    const string MediaFilter = "照片和视频|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.heic;*.heif;*.avif;*.bmp;*.dng;*.mp4;*.m4v;*.mov;*.webm;*.mkv;*.3gp;*.avi";
    static readonly HashSet<string> Extensions = new(MediaFilter.Split('|')[1].Split(';').Select(x => x[1..]), StringComparer.OrdinalIgnoreCase);
    const int PageSize = 40;
    bool albumMode;
    int page, generation;
    string? album;
    string? albumOwner;
    Button kind = null!;
    List<MediaItem> gallery = [], filtered = [];
    ListBox Active => albumMode ? Media : Files;
    static bool SupportedMedia(string path) => File.Exists(path) && Extensions.Contains(Path.GetExtension(path));

    void ResetGallery()
    {
        generation++;
        albumMode = false;
        gallery = [];
        filtered = [];
        Media.ItemsSource = null;
        // Drop media on disconnect. Keep only the view settings for this phone.
        if (albumOwner != selected || current is { HasAlbum: false })
        {
            albumOwner = null;
            page = 0;
            album = null;
            kind = AllMedia;
        }
    }
    void ResumeBrowser(Session session) =>
        Browse(!session.HasFiles || (session.HasAlbum && albumOwner == selected));
    void SwitchTab(object sender, RoutedEventArgs e)
    {
        if (busy || current == null) return;
        bool photos = sender == AlbumTab;
        if (photos && !current.HasAlbum) { Status.Text = "请先在手机「近传」中开启「共享相册」。"; return; }
        if (!photos && !current.HasFiles) { Status.Text = "请先在手机「近传」中选择共享文件夹。"; return; }
        if (photos != albumMode) Browse(photos);
    }

    async void Browse(bool photos)
    {
        if (busy || current == null) return;
        var session = current;
        albumMode = photos;
        albumOwner = photos ? selected : null;
        generation++;
        AlbumTab.Background = photos ? Brushes.White : Brushes.Transparent;
        FilesTab.Background = photos ? Brushes.Transparent : Brushes.White;
        FolderBar.Visibility = Columns.Visibility = Files.Visibility = Show(!photos);
        AlbumBar.Visibility = Media.Visibility = Show(photos);
        UploadLabel.Text = photos ? "导入相册" : "上传文件";
        ExportLabel.Text = photos ? "导出相册" : "下载文件";
        Empty.Visibility = Visibility.Collapsed;
        if (!photos)
        {
            await Navigate(folder);
            return;
        }
        busy = true;
        Media.ItemsSource = null;
        Status.Text = "正在读取手机相册…";
        try
        {
            var items = await session.Run(w => w.Gallery());
            if (current != session) return;
            gallery = items;
            if (!gallery.Any(m => m.Album == album)) album = null;
            ShowPage(page);
        }
        catch (Exception ex)
        {
            gallery = [];
            filtered = [];
            Status.Text = ex.Message;
            Empty.Text = "无法读取相册，请检查手机授权后刷新";
            Empty.Visibility = Visibility.Visible;
        }
        finally { Ready(session); }
    }
    void ChooseAlbum(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var menu = new ContextMenu { PlacementTarget = Albums, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void AddAlbum(string? name, int count)
        {
            var option = new MenuItem { Header = new TextBlock { Text = name ?? "全部相册", MaxWidth = 280 },
                InputGestureText = count.ToString(), IsChecked = album == name };
            option.Click += (_, _) => { if (!busy && albumMode) { album = name; ShowPage(0); } };
            menu.Items.Add(option);
        }
        AddAlbum(null, gallery.Count);
        foreach (var group in gallery.GroupBy(m => m.Album).OrderByDescending(g => g.Count()))
            AddAlbum(group.Key, group.Count());
        menu.IsOpen = true;
    }
    void Filter(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        kind = (Button)sender;
        ShowPage(0);
    }
    void ChangePage(object sender, RoutedEventArgs e)
    {
        if (!busy) ShowPage(page + (sender == Next ? 1 : -1));
    }
    void ShowPage(int index)
    {
        if (current == null || !albumMode) return;
        foreach (var button in new[] { AllMedia, ImagesOnly, VideosOnly })
            button.Background = kind == button ? Color("#EDEDF0") : Brushes.Transparent;
        AlbumName.Text = album ?? "全部相册";
        filtered = gallery.Where(m => (album == null || album == m.Album) &&
            (kind == AllMedia || m.Video == (kind == VideosOnly))).ToList();
        int pages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(index, 0, pages - 1);
        PageLabel.Text = $"{page + 1} / {pages}";
        Previous.IsEnabled = page > 0;
        Next.IsEnabled = page + 1 < pages;
        // Use page-local copies so decoded thumbnails are released when navigating.
        var tiles = filtered.Skip(page * PageSize).Take(PageSize).Select(m => m with { }).ToList();
        Media.ItemsSource = tiles;
        Empty.Text = gallery.Count == 0 ? "相册暂无可访问的内容，可以拖入照片或视频" : "没有符合筛选条件的项目";
        Empty.Visibility = Show(tiles.Count == 0);
        Count();
        if (tiles.Count > 0) Media.ScrollIntoView(tiles[0]);
        _ = LoadTiles(current, tiles, ++generation);
    }
    void ResizeTiles(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        if (width > 0) ((WrapPanel)sender).ItemWidth = Math.Floor(width / Math.Max(1, (int)(width / 142)));
    }
    static BitmapImage Decode(byte[] jpeg, int maxWidth)
    {
        using var bytes = new MemoryStream(jpeg);
        var frame = BitmapFrame.Create(bytes, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int width = frame.PixelWidth, height = frame.PixelHeight;
        bytes.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = bytes;
        if (Math.Max(width, height) > maxWidth)
        {
            if (width >= height) image.DecodePixelWidth = maxWidth;
            else image.DecodePixelHeight = maxWidth;
        }
        image.EndInit();
        image.Freeze();
        return image;
    }
    async Task LoadTiles(Session session, List<MediaItem> tiles, int request)
    {
        foreach (var tile in tiles)
        {
            if (request != generation || session != current) return;
            try
            {
                var jpeg = await session.Run(w => w.Preview(tile, false));
                if (request != generation) return;
                tile.SetImage(await Task.Run(() => Decode(jpeg, 320)));
            }
            catch (RemoteError) { /* An individual provider thumbnail may be unavailable. */ }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException) { }
            catch (Exception) { return; }
        }
    }

    async void OpenItem(Item item)
    {
        if (busy || current == null) return;
        if (item.IsDirectory) { await Navigate(Wire.Join(folder, item.Name)); return; }
        if (item is not MediaItem media) return;
        var session = BeginTransfer();
        try
        {
            Status.Text = "正在打开 " + item.Name;
            var viewer = new Viewer { Owner = this, Title = item.Name };
            if (media.Video)
            {
                string staging = Directory.CreateDirectory(Path.Combine(Cache, Guid.NewGuid().ToString("N"))).FullName;
                string file = await session.Run(w => w.Download("", media, staging, Progress));
                viewer.VideoFile = file;
            }
            else
            {
                var jpeg = await session.Run(w => w.Preview(media, true));
                viewer.Photo = await Task.Run(() => Decode(jpeg, 1920));
            }
            if (current == session)
            {
                Stop.Visibility = Visibility.Collapsed;
                viewer.ShowDialog();
                Count();
            }
        }
        catch (Exception ex) { Failed(ex); }
        finally { Finish(session); }
    }
}
