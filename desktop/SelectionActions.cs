using Microsoft.Win32;
using System.Windows;

namespace NearFile;

public partial class MainWindow
{
    async void ExportSelected(object sender, RoutedEventArgs e)
    {
        if (busy || current is not Session session) return;
        var items = SelectedItems();
        if (items.Length == 0) return;
        var picker = new OpenFolderDialog { Title = albumMode ? "选择相册导出位置" : "选择下载位置" };
        if (picker.ShowDialog(this) != true || current != session || busy) return;
        string destination = picker.FolderName, parent = folder;
        BeginTransfer();
        try
        {
            await session.Run(w =>
            {
                w.Export(parent, items, destination, Progress);
                return true;
            });
            Status.Text = $"已保存 {items.Length} 项到 {destination}";
        }
        catch (Exception ex) { Failed(ex); }
        finally { Finish(session); }
    }

    async void DeleteSelected(object sender, RoutedEventArgs e)
    {
        if (busy || current is not Session session) return;
        var items = SelectedItems();
        if (items.Length == 0) return;
        if (!session.CanDelete)
        {
            MessageBox.Show(this, "请将手机端近传更新至最新版后再删除。", "需要更新手机端");
            return;
        }
        string target = items.Length == 1 ? $"「{items[0].Name}」" : $"选中的 {items.Length} 项";
        string warning = items.Any(i => i.IsDirectory) ? "所选文件夹内的全部内容也将删除。\n" : "";
        if (MessageBox.Show(this, $"从手机「{DeviceTitle.Text}」删除{target}？\n{warning}删除后可能无法恢复。",
                "删除手机原件", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
                != MessageBoxResult.OK || session != current || busy) return;

        busy = true;
        generation++;
        Status.Text = $"正在删除 {items.Length} 项…";
        int deleted = 0;
        string? error = null;
        try
        {
            if (albumMode)
            {
                var media = items.Cast<MediaItem>().ToArray();
                try
                {
                    await session.Run(w =>
                    {
                        w.DeleteMedia(media, () => Dispatcher.InvokeAsync(() =>
                        {
                            if (session == current) Status.Text = "旧版手机端正在等待确认，请在手机上处理。更新手机端后可改用目录授权。";
                        }));
                        return true;
                    });
                }
                catch (RemoteError ex) { error = ex.Message; }
                var updated = await session.Run(w => w.Gallery());
                if (session != current) return;
                gallery = updated;
                var remaining = updated.Select(m => m.Key).ToHashSet();
                deleted = media.Count(m => !remaining.Contains(m.Key));
                if (!gallery.Any(m => m.Album == album)) album = null;
                ShowPage(page);
            }
            else
            {
                string parent = folder;
                var updated = await session.Run(w =>
                {
                    foreach (var item in items)
                    {
                        try { w.DeleteFile(parent, item); deleted++; }
                        catch (RemoteError ex) { error ??= $"{item.Name} · {ex.Message}"; }
                    }
                    return w.List(parent);
                });
                if (session != current) return;
                Files.ItemsSource = updated;
                Empty.Visibility = Show(updated.Count == 0);
            }
            Status.Text = $"已删除 {deleted} 项" + (deleted == items.Length ? "" : $"，未删除 {items.Length - deleted} 项");
            if (error != null) Status.Text = deleted == 0 ? error : Status.Text + " · " + error;
            if (deleted != items.Length || error != null)
                MessageBox.Show(this, Status.Text, "删除未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            if (session == current)
            {
                Status.Text = $"无法确认删除结果，请刷新检查 · {error ?? ex.Message}";
                MessageBox.Show(this, Status.Text, "无法确认删除结果", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally { Ready(session); }
    }
}
