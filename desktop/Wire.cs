using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.ComponentModel;

namespace NearFile;

sealed class RemoteError(string message) : IOException(message);
record Item(string Name, bool IsDirectory, long Size, long Time)
{
    public string SizeLabel => IsDirectory ? "—" : FormatSize(Size);
    public string Date => Time is > 0 and < 253402300800000
        ? DateTimeOffset.FromUnixTimeMilliseconds(Time).LocalDateTime.ToString("yyyy/MM/dd   HH:mm") : "—";
    public static string FormatSize(long bytes) => bytes switch {
        >= 1073741824 => $"{bytes / 1073741824d:0.##} GB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
}

record MediaItem(string Key, string FileName, string Album, long Length, long Taken, long Duration)
    : Item(FileName, false, Length, Taken), INotifyPropertyChanged
{
    public bool Video => Key.StartsWith('v');
    public string Badge => Video ? "▶  " + (Duration > 0 ?
        $"{Duration / 60000}:{Duration / 1000 % 60:00}" : "视频") : "";
    public string Info => $"{Name}\n{Album}  ·  {SizeLabel}\n{Date}";
    public event PropertyChangedEventHandler? PropertyChanged;
    public BitmapSource? Thumbnail { get; private set; }
    public void SetImage(BitmapSource image)
    {
        Thumbnail = image;
        PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
    }
    // The thumbnail changes as the gallery loads. Keep list selection and hashing stable.
    public virtual bool Equals(MediaItem? other) => Key == other?.Key;
    public override int GetHashCode() => Key.GetHashCode();
}

sealed class Wire(Stream stream)
{
    readonly byte[] buffer = new byte[131072];

    int Int()
    {
        stream.ReadExactly(buffer, 0, 4);
        return BinaryPrimitives.ReadInt32BigEndian(buffer);
    }
    long Long()
    {
        stream.ReadExactly(buffer, 0, 8);
        return BinaryPrimitives.ReadInt64BigEndian(buffer);
    }
    public string Read()
    {
        int n = Int();
        if (n is < 0 or > 65536) throw new InvalidDataException();
        stream.ReadExactly(buffer, 0, n);
        return Encoding.UTF8.GetString(buffer, 0, n);
    }
    public void Send(string value)
    {
        int n = Encoding.UTF8.GetBytes(value, buffer.AsSpan(4));
        if (n > 65536) throw new InvalidDataException("路径过长");
        BinaryPrimitives.WriteInt32BigEndian(buffer, n);
        stream.Write(buffer, 0, n + 4);
    }
    public void Check()
    {
        string response = Read();
        if (response != "OK") throw new RemoteError(response);
    }
    static string Name(string name) =>
        name is "" or "." or ".." || name.Contains('/') || name.Contains('\0')
        ? throw new InvalidDataException("无效文件名") : name;
    public static string Join(string parent, string child) => parent == "" ? Name(child) : parent + "/" + Name(child);
    public List<Item> List(string path)
    {
        Send("LIST"); Send(path); Check();
        int n = Int();
        if (n is < 0 or > 200000) throw new InvalidDataException("目录过大");
        var result = new List<Item>(n);
        for (int i = 0; i < n; i++)
        {
            string name = Name(Read());
            bool directory = stream.ReadByte() == 1;
            result.Add(new(name, directory, Long(), Long()));
        }
        return result.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    public List<MediaItem> Gallery()
    {
        Send("GALLERY"); Check();
        int n = Int();
        if (n is < 0 or > 200000) throw new InvalidDataException("相册项目过多");
        var result = new List<MediaItem>(n);
        for (int i = 0; i < n; i++)
        {
            string key = Read();
            if (key.Length is < 2 or > 21 || key[0] is not ('v' or 'i') ||
                !long.TryParse(key.AsSpan(1), out _)) throw new InvalidDataException("媒体编号无效");
            result.Add(new(key, Name(Read()), Read(), Long(), Long(), Long()));
        }
        return result.OrderByDescending(f => f.Time).ToList();
    }
    public byte[] Preview(MediaItem item, bool large)
    {
        Send(large ? "PREVIEW" : "THUMB"); Send(item.Key); Check();
        int size = Int();
        if (size is < 1 or > 16777216) throw new InvalidDataException("无效的预览数据");
        var bytes = new byte[size];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public void DeleteFile(string parent, Item item)
    {
        if (item is MediaItem) throw new ArgumentException("请通过相册删除媒体");
        var path = Join(parent, item.Name);
        Send("DELETE"); Send(path);
        buffer[0] = item.IsDirectory ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(1), item.Size);
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(9), item.Time);
        stream.Write(buffer, 0, 17);
        Check();
    }

    public void DeleteMedia(MediaItem[] items, Action waiting)
    {
        if (items.Length is < 1 or > 40) throw new ArgumentOutOfRangeException(nameof(items));
        Send("DELETE_MEDIA");
        BinaryPrimitives.WriteInt32BigEndian(buffer, items.Length);
        stream.Write(buffer, 0, 4);
        foreach (var item in items) Send(item.Key);
        bool notified = false;
        while (true)
        {
            string response = Read();
            if (response == "OK") return;
            if (response != "WAIT") throw new RemoteError(response);
            if (!notified) { waiting(); notified = true; }
            Send("POLL");
        }
    }

    public void Upload(string source, string parent, Action<string, long> progress, bool album = false)
    {
        var flags = File.GetAttributes(source);
        if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持符号链接或联接点");
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        progress(name, 0);
        if (flags.HasFlag(FileAttributes.Directory))
        {
            if (album) throw new RemoteError("请直接选择照片或视频文件。");
            Send("MKDIR"); Send(parent); Send(Name(name)); Check();
            string sub = Join(parent, Read());
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                Upload(child, sub, progress);
            return;
        }
        using var file = File.OpenRead(source);
        Send(album ? "IMPORT" : "PUT");
        if (!album) Send(parent);
        Send(Name(name));
        long left = file.Length;
        BinaryPrimitives.WriteInt64BigEndian(buffer, left);
        stream.Write(buffer, 0, 8);
        if (album) Check();
        while (left > 0)
        {
            int n = (int)Math.Min(left, buffer.Length);
            file.ReadExactly(buffer, 0, n);
            stream.Write(buffer, 0, n);
            left -= n;
            progress(name, n);
        }
        Check();
        if (!album) Name(Read());
    }

    // The phone is an untrusted source of filenames, even after pairing.
    public static string Destination(string root, string original)
    {
        string safe = string.Concat(Name(original).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
            .TrimEnd(' ', '.');
        if (safe.Length == 0 || Regex.IsMatch(safe, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) safe = "_" + safe;
        string candidate = Path.Combine(root, safe);
        for (int i = 2; Path.Exists(candidate); i++)
            candidate = Path.Combine(root, $"{Path.GetFileNameWithoutExtension(safe)} ({i}){Path.GetExtension(safe)}");
        return candidate;
    }

    // Stage on the target volume so each completed top-level item appears in one move.
    public void Export(string parent, Item[] items, string root, Action<string, long> progress)
    {
        string staging = Path.Combine(root, ".nearfile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var item in items)
            {
                string source = Download(parent, item, staging, progress);
                string destination = Destination(root, item.Name);
                if (item.IsDirectory) Directory.Move(source, destination);
                else File.Move(source, destination);
            }
        }
        finally
        {
            try { Directory.Delete(staging, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public string Download(string parent, Item item, string root, Action<string, long> progress, int depth = 0)
    {
        if (depth > 128) throw new IOException("目录层级过深");
        string target = Destination(root, item.Name);
        string remote = Join(parent, item.Name);
        progress(item.Name, 0);
        if (item.IsDirectory)
        {
            Directory.CreateDirectory(target);
            foreach (var child in List(remote)) Download(remote, child, target, progress, depth + 1);
        }
        else
        {
            if (item is MediaItem media) { Send("MEDIA"); Send(media.Key); }
            else { Send("GET"); Send(remote); }
            Check();
            using (var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int count;
                while ((count = Int()) != 0)
                {
                    if (count < 0 || count > buffer.Length) throw new InvalidDataException();
                    stream.ReadExactly(buffer, 0, count);
                    dest.Write(buffer, 0, count);
                    progress(item.Name, count);
                }
            }
            if (item.Time is > 0 and < 253402300800000)
                File.SetLastWriteTimeUtc(target, DateTimeOffset.FromUnixTimeMilliseconds(item.Time).UtcDateTime);
        }
        return target;
    }
}
