using System.Buffers.Binary;

namespace NearFile;

// ISO BMFF / QuickTime track display matrix. Read only headers and skip the media data.
readonly record struct VideoOrientation(int Clockwise, int Width, int Height)
{
    public int ForPlayer(int width, int height)
    {
        // Some decoders already rotate the frames before presenting them to WPF.
        if (Clockwise is 90 or 270 && width > 0 && height > 0 && Width != Height &&
            (width > height) != (Width > Height)) return 0;
        return Clockwise;
    }

    public static VideoOrientation Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            int budget = 8192;
            foreach (var box in Children(file, 0, file.Length))
            {
                if (--budget == 0) break;
                if (box.Type != Moov) continue;
                foreach (var track in Children(file, box.Start, box.End))
                {
                    if (--budget == 0) return default;
                    if (track.Type != Trak) continue;
                    bool video = false;
                    Box header = default;
                    foreach (var child in Children(file, track.Start, track.End))
                    {
                        if (--budget == 0) return default;
                        if (child.Type == Tkhd) header = child;
                        if (child.Type != Mdia) continue;
                        foreach (var field in Children(file, child.Start, child.End))
                        {
                            if (--budget == 0) return default;
                            if (field.Type != Hdlr || field.End - field.Start < 12) continue;
                            file.Position = field.Start + 8;
                            video = UInt(file) == Vide;
                            break;
                        }
                    }
                    if (video && header.End > header.Start) return Matrix(file, header);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return default;
    }

    private static VideoOrientation Matrix(Stream file, Box header)
    {
        file.Position = header.Start;
        int offset = file.ReadByte() switch { 0 => 40, 1 => 52, _ => -1 };
        if (offset < 0 || header.End - header.Start < offset + 44) return default;
        file.Position = header.Start + offset;
        double a = (int)UInt(file), b = (int)UInt(file);
        file.Position += 4;
        double c = (int)UInt(file), d = (int)UInt(file);
        if (a * d - b * c <= 0) return default;
        double turns = Math.Atan2(b, a) / (Math.PI / 2);
        int nearest = (int)Math.Round(turns);
        if (Math.Abs(turns - nearest) > .01) return default;
        file.Position = header.Start + offset + 36;
        return new VideoOrientation((nearest + 4) % 4 * 90, (int)(UInt(file) >> 16), (int)(UInt(file) >> 16));
    }

    const uint Moov = 0x6d6f6f76, Trak = 0x7472616b, Tkhd = 0x746b6864;
    const uint Mdia = 0x6d646961, Hdlr = 0x68646c72, Vide = 0x76696465;
    readonly record struct Box(uint Type, long Start, long End);
    static uint UInt(Stream file)
    {
        Span<byte> bytes = stackalloc byte[4];
        file.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }
    static IEnumerable<Box> Children(Stream file, long start, long end)
    {
        while (end - start >= 8)
        {
            file.Position = start;
            long size = UInt(file);
            uint type = UInt(file);
            if (size == 0) size = end - start;
            else if (size == 1)
            {
                if (end - start < 16) yield break;
                size = ((long)UInt(file) << 32) | UInt(file);
            }
            if (size < file.Position - start || size > end - start) yield break;
            yield return new Box(type, file.Position, start + size);
            start += size;
        }
    }
}
