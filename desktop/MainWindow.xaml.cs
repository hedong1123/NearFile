using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace NearFile;

public partial class MainWindow : Window
{
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NearFile");
    static readonly string Cache = Path.Combine(DataDir, "Transfers");
    Hub hub = null!;
    string? selected;
    Session? current;
    string folder = "";
    bool pairing, working;
    bool busy
    {
        get => working;
        set { working = value; UpdateActions(); }
    }
    CancellationTokenSource? transfer;
    Point? origin;
    Item? heldItem;
    Item[]? dragSelection;
    ListBoxItem? hover;
    long total, lastUpdate;

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            Root.Margin = new Thickness(max ? 7 : 0);
            MaxButton.Content = max ? "\uE923" : "\uE922";
        };
        PcName.Text = Environment.MachineName;
        Loaded += (_, _) =>
        {
            try
            {
                hub = new Hub(DataDir);
                hub.Changed += () => Dispatcher.InvokeAsync(Sync);
                hub.Start();
                Sync();
                _ = Task.Run(CleanCache);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动近传，请检查是否已打开另一个窗口。\n" + ex.Message, "近传");
                Close();
            }
        };
        Closed += (_, _) => { transfer?.Cancel(); hub?.Dispose(); };
    }
    void Exit(object sender, RoutedEventArgs e) => Close();
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ?
        WindowState.Normal : WindowState.Maximized;
    static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    static SolidColorBrush Color(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    void Sync()
    {
        if (!IsLoaded) return;
        var phones = hub.Phones;
        var active = phones.FirstOrDefault(p => p.Id == selected) ??
            phones.FirstOrDefault(p => hub.Find(p.Id) != null) ?? phones.FirstOrDefault();
        selected = active?.Id;
        Peers.Children.Clear();
        if (phones.Length == 0)
            Peers.Children.Add(new TextBlock { Text = "暂无已配对设备", Foreground = Color("#88898E"),
                Margin = new Thickness(11, 7, 0, 0), FontSize = 13 });
        foreach (var phone in phones)
        {
            bool online = hub.Find(phone.Id) != null;
            var panel = new DockPanel();
            var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7,
                Fill = Color(online ? "#22865C" : "#B7B8BB"), ToolTip = online ? "已连接" : "离线" };
            DockPanel.SetDock(dot, Dock.Right);
            panel.Children.Add(dot);
            panel.Children.Add(new TextBlock { Text = "\uE8EA", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 17, Margin = new Thickness(0, 0, 10, 0) });
            panel.Children.Add(new TextBlock { Text = phone.Name, Margin = new Thickness(0, 0, 6, 0) });
            var button = new Button { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 10, 14, 10), Background = selected == phone.Id ? Color("#EAEAEC") : Brushes.Transparent };
            button.Click += (_, _) => { if (!busy) { selected = phone.Id; Sync(); } };
            button.ContextMenu = DeviceMenu(phone);
            Peers.Children.Add(button);
        }
        var requests = hub.Waiting;
        Badge.Visibility = Show(requests.Length != 0);
        if (Overlay.IsVisible && !pairing)
        {
            var old = Requests.SelectedItem as Request;
            if (!Requests.Items.Cast<Request>().SequenceEqual(requests))
            {
                Requests.ItemsSource = requests;
                Requests.SelectedItem = requests.FirstOrDefault(r => ReferenceEquals(r, old)) ?? requests.FirstOrDefault();
            }
            SingleRequest.Visibility = Show(requests.Length == 1);
            SingleRequest.Text = requests.FirstOrDefault()?.ToString();
            Requests.Visibility = Show(requests.Length > 1);
            PairHint.Text = requests.Length > 0 ? "验证码有效期为 2 分钟" : "正在等待手机发起连接…";
            CheckCode();
        }
        var session = selected == null ? null : hub.Find(selected);
        Browser.Visibility = Show(session != null);
        Footer.Visibility = Show(session != null);
        Welcome.Visibility = Show(session == null);
        Headline.Text = active == null ? "连接你的手机" : active.Name + " 已离线";
        Hint.Text = active == null ? "在同一局域网内打开手机端近传，选择这台电脑。\n拿到验证码后，在这里添加设备。"
            : "请在手机上开启共享，并连接同一局域网。\n设备上线后将自动连接。";
        Connect.Content = active == null ? "添加设备" : "删除设备";
        if (current == session) return;
        ResetDrag();
        current = session;
        folder = "";
        ResetGallery();
        Files.ItemsSource = null;
        if (session != null)
        {
            DeviceTitle.Text = active!.Name;
            if (!busy) ResumeBrowser(session);
        }
    }

    void Add(object sender, RoutedEventArgs e)
    {
        if (sender == Connect && selected != null)
        {
            if (hub.Phones.FirstOrDefault(p => p.Id == selected) is Phone phone) RemoveDevice(phone);
            return;
        }
        if (busy) return;
        Overlay.Visibility = Visibility.Visible;
        Code.Clear();
        Sync();
        Code.Focus();
    }
    void Dismiss(object sender, RoutedEventArgs? e)
    {
        if (!pairing) Overlay.Visibility = Visibility.Collapsed;
    }
    void RequestChanged(object sender, SelectionChangedEventArgs e) { if (Code != null) Code.Clear(); CheckCode(); }
    void Validate(object sender, TextChangedEventArgs e) => CheckCode();
    void CheckCode()
    {
        if (Pair != null) Pair.IsEnabled = !pairing && Requests.SelectedItem != null &&
            Code.Text.Length == 6 && Code.Text.All(char.IsAsciiDigit);
    }
    async void Confirm(object sender, RoutedEventArgs e)
    {
        if (Requests.SelectedItem is not Request req || pairing) return;
        pairing = true; CheckCode();
        Requests.IsEnabled = Code.IsEnabled = false;
        PairHint.Text = "正在验证…";
        req.Input.TrySetResult(Code.Text);
        string? id = await req.Result.Task;
        pairing = false;
        Requests.IsEnabled = Code.IsEnabled = true;
        if (id != null) { selected = id; Dismiss(sender, e); }
        Sync();
        if (id == null) { Code.Clear(); PairHint.Text = "验证码有误或已过期，请在手机上重新连接。"; }
    }
    ContextMenu DeviceMenu(Phone phone)
    {
        var menu = new ContextMenu();
        var details = new MenuItem { Header = "属性" };
        details.Click += (_, _) =>
        {
            var session = hub.Find(phone.Id);
            var state = session == null ? "离线" : "已连接\n正在共享" +
                (session.HasFiles && session.HasAlbum ? "文件夹和相册" : session.HasFiles ? "文件夹" : "相册");
            MessageBox.Show(this, $"{phone.Name}\nAndroid · {state}", "设备属性");
        };
        var remove = new MenuItem { Header = "删除设备" };
        menu.Opened += (_, _) => remove.IsEnabled = !busy;
        remove.Click += (_, _) => RemoveDevice(phone);
        menu.Items.Add(details);
        menu.Items.Add(remove);
        return menu;
    }
    void RemoveDevice(Phone phone)
    {
        if (busy) return;
        if (MessageBox.Show(this, $"删除设备「{phone.Name}」并断开连接？\n文件会保留，下次连接需要重新配对。", "删除设备",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
        {
            try { hub.Remove(phone.Id); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法删除设备"); }
        }
    }

    void Breadcrumbs()
    {
        Crumbs.Children.Clear();
        string path = "";
        void Append(string name, string target)
        {
            var link = new Button { Content = name, Padding = new Thickness(8, 6, 8, 6),
                FontSize = 13, Foreground = Color(target == folder ? "#1D1E21" : "#76797E") };
            link.Click += async (_, _) => await Navigate(target);
            Crumbs.Children.Add(link);
        }
        Append("共享目录", "");
        if (folder.Length > 0)
            foreach (var part in folder.Split('/'))
            {
                Crumbs.Children.Add(new TextBlock { Text = "›", Foreground = Brushes.Gray });
                path = Wire.Join(path, part);
                Append(part, path);
            }
        Back.IsEnabled = folder.Length > 0;
        Trail.ScrollToRightEnd();
    }

    async Task Navigate(string target)
    {
        if (busy || current == null) return;
        busy = true;
        Status.Text = "正在读取文件夹…";
        var session = current;
        try
        {
            var list = await session.Run(w => w.List(target));
            if (current != session) return;
            folder = target;
            Breadcrumbs();
            Files.ItemsSource = list;
            Empty.Text = "文件夹为空，将文件拖到这里";
            Empty.Visibility = Show(list.Count == 0);
            if (list.Count > 0) Files.ScrollIntoView(list[0]);
            Count();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Ready(session); }
    }
    void Ready(Session session)
    {
        busy = false;
        if (current != null && current != session) ResumeBrowser(current);
    }
    void Count() => Status.Text = Active.SelectedItems.Count == 0 ?
        albumMode ? $"{filtered.Count} 项　 ·　双击预览，拖入照片或视频可导入手机相册" :
        $"{Files.Items.Count} 个项目　 ·　拖入文件上传，或将选中项拖到资源管理器" :
        $"已选 {Active.SelectedItems.Count} 项　 ·　Ctrl+C 复制到电脑　　Ctrl+V " +
            (albumMode ? "导入相册" : "上传到当前目录");
    void UpdateActions()
    {
        ExportButton.IsEnabled = DeleteButton.IsEnabled = !busy && current != null && Active.SelectedItems.Count > 0;
    }
    void Selection(object sender, SelectionChangedEventArgs e)
    {
        if (sender != Active) return;
        UpdateActions();
        if (!busy) Count();
    }
    void SelectForMenu(object sender, MouseButtonEventArgs e)
    {
        Active.ContextMenu = null;
        if (busy || Row(e.OriginalSource) is not ListBoxItem row) return;
        e.Handled = true;
        if (!row.IsSelected) Active.SelectedItem = row.DataContext;
        var menu = new ContextMenu();
        var export = new MenuItem { Header = albumMode ? "导出相册…" : "导出文件…" };
        var delete = new MenuItem { Header = "删除" };
        export.Click += ExportSelected;
        delete.Click += DeleteSelected;
        menu.Items.Add(export);
        menu.Items.Add(delete);
        Active.ContextMenu = menu;
    }
    void Reload(object sender, RoutedEventArgs e) => Browse(albumMode);
    void Up(object sender, RoutedEventArgs e) => _ = Navigate(folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "");
    ListBoxItem? Row(object source) => source is DependencyObject obj ?
        ItemsControl.ContainerFromElement(Active, obj) as ListBoxItem : null;
    void Open(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Row(e.OriginalSource)?.DataContext is Item item) OpenItem(item);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Overlay.IsVisible)
        {
            if (e.Key == Key.Escape) Dismiss(sender, e);
            return;
        }
        if (current == null || busy) return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.C) Copy(false);
            else if (e.Key == Key.V)
            {
                try
                {
                    var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (paths.Length > 0) Send(paths, folder);
                    else Status.Text = "请先在资源管理器中复制文件或文件夹。";
                }
                catch (Exception ex) { Status.Text = ex.Message; }
            }
            else if (e.Key == Key.A) Active.SelectAll();
            else return;
        }
        else if (e.Key == Key.F5) Reload(sender, e);
        else if (e.Key == Key.Back && !albumMode) Up(sender, e);
        else if (e.Key == Key.Enter && Active.SelectedItem is Item item) OpenItem(item);
        else return;
        e.Handled = true;
    }
    void Choose(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var dlg = new OpenFileDialog { Multiselect = true, Title = "上传到手机" };
        if (albumMode) { dlg.Title = "导入手机相册"; dlg.Filter = MediaFilter; }
        if (dlg.ShowDialog(this) == true) Send(dlg.FileNames, folder);
    }
    void LeaveFiles(object sender, DragEventArgs e)
    {
        if (hover != null) hover.Tag = null;
        hover = null;
        DropOutline.Visibility = Visibility.Collapsed;
    }
    void DragOverFiles(object sender, DragEventArgs e)
    {
        LeaveFiles(sender, e);
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (busy || !e.Data.GetDataPresent(DataFormats.FileDrop) || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
        e.Effects = DragDropEffects.Copy;
        var row = Row(e.OriginalSource);
        if (row?.DataContext is Item { IsDirectory: true })
        {
            hover = row;
            row.Tag = "target";
        }
        else DropOutline.Visibility = Visibility.Visible;
    }
    void DropFiles(object sender, DragEventArgs e)
    {
        LeaveFiles(sender, e);
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (busy || !e.AllowedEffects.HasFlag(DragDropEffects.Copy) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Effects = DragDropEffects.Copy;
        string parent = Row(e.OriginalSource)?.DataContext is Item { IsDirectory: true } sub ?
            Wire.Join(folder, sub.Name) : folder;
        Send(paths, parent);
    }
    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        ResetDrag();
        if (busy || e.ClickCount != 1 || Row(e.OriginalSource) is not ListBoxItem row) return;
        origin = e.GetPosition(Active);
        // Extended selection normally collapses on mouse-down, before a drag can start.
        if (row.IsSelected && Active.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            Active.CaptureMouse();
            heldItem = (Item)row.DataContext;
            dragSelection = SelectedItems();
        }
    }
    void ResetDrag()
    {
        origin = null;
        dragSelection = null;
        heldItem = null;
    }
    void LostDrag(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == sender) ResetDrag();
    }
    void EndDrag(object sender, MouseButtonEventArgs e)
    {
        var item = heldItem;
        ResetDrag();
        if (item == null) return;
        e.Handled = true;
        Active.ReleaseMouseCapture();
        Active.UnselectAll();
        Active.SelectedItem = item;
        (Active.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }
    void MoveDrag(object sender, MouseEventArgs e)
    {
        if (origin == null || e.LeftButton != MouseButtonState.Pressed || busy) return;
        var delta = origin.Value - e.GetPosition(Active);
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var items = dragSelection ?? SelectedItems();
        ResetDrag();
        Active.ReleaseMouseCapture();
        e.Handled = true;
        Copy(true, items);
    }

    void Progress(string name, long bytes)
    {
        transfer!.Token.ThrowIfCancellationRequested();
        total += bytes;
        long now = Environment.TickCount64;
        if (now - lastUpdate < 120) return;
        lastUpdate = now;
        var label = $"正在传输 {name}　 ·　{Item.FormatSize(total)}";
        Dispatcher.InvokeAsync(() => { if (transfer != null) Status.Text = label; });
    }
    Session BeginTransfer()
    {
        transfer = new CancellationTokenSource();
        busy = true;
        total = lastUpdate = 0;
        Stop.Visibility = Visibility.Visible;
        Status.Text = "正在准备传输…";
        return current!;
    }
    void Finish(Session session)
    {
        Stop.Visibility = Visibility.Collapsed;
        transfer!.Dispose();
        transfer = null;
        Ready(session);
    }
    void CancelTransfer(object sender, RoutedEventArgs e)
    {
        transfer?.Cancel();
        current?.Close();
    }
    async void Send(string[] paths, string parent)
    {
        if (busy || current == null) return;
        bool import = albumMode;
        if (import && paths.Any(p => !SupportedMedia(p)))
        {
            Status.Text = "相册只接受支持的照片和视频文件，请移除文件夹或其他格式。";
            return;
        }
        var session = BeginTransfer();
        try
        {
            if (import)
            {
                var media = await session.Run(w =>
                {
                    foreach (var path in paths) w.Upload(path, "", Progress, true);
                    return w.Gallery();
                });
                if (session != current) return;
                gallery = media;
                album = gallery.Any(m => m.Album == "近传") ? "近传" : null;
                kind = AllMedia;
                ShowPage(0);
                Status.Text = $"已导入手机相册 {paths.Length} 项　 ·　{Item.FormatSize(total)}";
                return;
            }
            var list = await session.Run(w =>
            {
                foreach (var path in paths) w.Upload(path, parent, Progress);
                return w.List(folder);
            });
            if (session != current) return;
            Files.ItemsSource = list;
            Empty.Visibility = Show(list.Count == 0);
            Status.Text = $"已上传 {paths.Length} 项　 ·　{Item.FormatSize(total)}";
        }
        catch (Exception ex) { Failed(ex); }
        finally { Finish(session); }
    }
    void Failed(Exception ex)
    {
        Status.Text = transfer!.IsCancellationRequested ? "已取消传输" : "传输失败 · " + ex.Message;
        if (!transfer.IsCancellationRequested) MessageBox.Show(this, Status.Text, "近传", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    Item[] SelectedItems() => Active.SelectedItems.Cast<Item>().ToArray();
    async void Copy(bool drag, Item[]? snapshot = null)
    {
        var items = snapshot ?? SelectedItems();
        if (items.Length == 0 || busy || current == null) return;
        var session = BeginTransfer();
        string staging = Path.Combine(Cache, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            string path = folder;
            var download = session.Run(w => items.Select(item => w.Download(path, item, staging, Progress)).ToArray());
            if (drag)
            {
                var data = new DataObject(new DeferredFiles(download));
                var result = DragDrop.DoDragDrop(Active, data, DragDropEffects.Copy);
                var paths = await download;
                Status.Text = result == DragDropEffects.None ? "已取消拖放" : $"已拖出 {paths.Length} 项";
            }
            else
            {
                var paths = await download;
                var list = new StringCollection();
                list.AddRange(paths);
                Clipboard.SetFileDropList(list);
                Status.Text = $"已复制 {paths.Length} 项　 ·　在资源管理器中按 Ctrl+V 粘贴";
            }
        }
        catch (Exception ex) { Failed(ex); }
        finally
        {
            Finish(session);
        }
    }
    static void CleanCache()
    {
        if (!Directory.Exists(Cache)) return;
        foreach (var dir in Directory.EnumerateDirectories(Cache))
        {
            try
            {
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _) &&
                    Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddDays(-1))
                    Directory.Delete(dir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
