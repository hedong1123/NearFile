using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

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
    public void Upload(string source, string parent, Action<string, long> progress)
    {
        var flags = File.GetAttributes(source);
        if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持符号链接或联接点");
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        progress(name, 0);
        if (flags.HasFlag(FileAttributes.Directory))
        {
            Send("MKDIR"); Send(parent); Send(Name(name)); Check();
            string sub = Join(parent, Read());
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                Upload(child, sub, progress);
            return;
        }
        using var file = File.OpenRead(source);
        Send("PUT"); Send(parent); Send(Name(name));
        long left = file.Length;
        BinaryPrimitives.WriteInt64BigEndian(buffer, left);
        stream.Write(buffer, 0, 8);
        while (left > 0)
        {
            int n = (int)Math.Min(left, buffer.Length);
            file.ReadExactly(buffer, 0, n);
            stream.Write(buffer, 0, n);
            left -= n;
            progress(name, n);
        }
        Check(); Name(Read());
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
            Send("GET"); Send(remote); Check();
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
