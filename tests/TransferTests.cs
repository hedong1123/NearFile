using System.Buffers.Binary;
using NearFile;

static class TransferTests
{
    // Write the phone's replies, then read them back while capturing the PC's requests.
    sealed class Channel : MemoryStream
    {
        public readonly MemoryStream Requests = new();
        public bool Reading;
        public override void Write(byte[] data, int offset, int count)
        {
            if (Reading) Requests.Write(data, offset, count);
            else base.Write(data, offset, count);
        }
        public void Number(int n)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, n);
            Write(bytes, 0, bytes.Length);
        }
    }

    public static void Run(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "导出")).FullName;
        File.WriteAllText(Path.Combine(dir, "样本.jpg"), "original");
        using var channel = new Channel();
        var wire = new Wire(channel);
        void Content(byte b)
        {
            wire.Send("OK");
            channel.Number(1);
            channel.WriteByte(b);
            channel.Number(0);
        }
        wire.Send("OK");
        channel.Number(1);
        wire.Send("文件.txt");
        channel.Write(new byte[17], 0, 17);
        Content(1);
        Content(2);
        Content(3);
        wire.Send("OK");
        channel.Number(10);
        channel.WriteByte(4); // Simulate an interrupted download.
        channel.Position = 0;
        channel.Reading = true;
        wire.Export("共享", [new Item("子目录", true, 0, 0)], dir, (_, _) => {});
        wire.Export("", [new MediaItem("i1", "样本.jpg", "a", 1, 0, 0),
                         new MediaItem("i2", "样本.jpg", "b", 1, 0, 0)], dir, (_, _) => {});
        try
        {
            wire.Export("", [new Item("中断.bin", false, 10, 0)], dir, (_, _) => {});
            throw new Exception("Truncated download accepted");
        }
        catch (EndOfStreamException) { }
        if (Directory.GetFileSystemEntries(dir).Length != 4 ||
            File.ReadAllText(Path.Combine(dir, "样本.jpg")) != "original" ||
            File.ReadAllBytes(Path.Combine(dir, "子目录", "文件.txt")).Single() != 1 ||
            File.ReadAllBytes(Path.Combine(dir, "样本 (2).jpg")).Single() != 2 ||
            File.ReadAllBytes(Path.Combine(dir, "样本 (3).jpg")).Single() != 3)
            throw new Exception("Incomplete batch, destination overwritten or partial files left behind");
        channel.Requests.Position = 0;
        var request = new Wire(channel.Requests);
        foreach (string field in new[] { "LIST", "共享/子目录", "GET", "共享/子目录/文件.txt",
                                         "MEDIA", "i1", "MEDIA", "i2", "GET", "中断.bin" })
            if (request.Read() != field) throw new Exception("Wrong export selection");
        Console.WriteLine("Directory export, duplicate media names and interruption cleanup passed.");
    }
}
