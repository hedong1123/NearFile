using NearFile;
using System.Buffers.Binary;
using System.Text;

static class VideoTests
{
    static byte[] Box(string type, params byte[][] parts)
    {
        var bytes = new byte[8 + parts.Sum(p => p.Length)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, bytes.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        int offset = 8;
        foreach (byte[] part in parts) { part.CopyTo(bytes, offset); offset += part.Length; }
        return bytes;
    }

    public static void Run(string work)
    {
        string path = Path.Combine(work, "orientation.mp4");
        foreach (byte version in new byte[] { 0, 1 })
        foreach (int rotation in new[] { 0, 90, 180, 270 })
        {
            int matrix = version == 0 ? 40 : 52;
            byte[] header = new byte[matrix + 44];
            header[0] = version;
            int a = rotation switch { 0 => 1, 180 => -1, _ => 0 };
            int b = rotation switch { 90 => 1, 270 => -1, _ => 0 };
            void Put(int index, int value) =>
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(matrix + index * 4), value << 16);
            Put(0, a); Put(1, b); Put(3, -b); Put(4, a); Put(9, 1920); Put(10, 1080);
            byte[] Track(string type) => Box("trak", Box("tkhd", header),
                Box("mdia", Box("hdlr", new byte[8], Encoding.ASCII.GetBytes(type))));
            File.WriteAllBytes(path, Box("moov", Track("soun"), Track("vide")));
            var info = VideoOrientation.Read(path);
            if (info.ForPlayer(1920, 1080) != rotation ||
                (b != 0 && info.ForPlayer(1080, 1920) != 0))
                throw new Exception($"Incorrect orientation v{version}, {rotation}");
        }
        File.WriteAllBytes(path, [0,0,0,1,109,111,111,118,255,255,255,255,255,255,255,255]);
        if (VideoOrientation.Read(path) != default) throw new Exception("Invalid box was accepted");
        Console.WriteLine("Video orientation and decoder correction passed.");
    }
}
