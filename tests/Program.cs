using NearFile;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

Exception? failure = null;
var sta = new Thread(() =>
{
    try
    {
        var ready = new TaskCompletionSource<string[]>();
        var deferred = new System.Windows.DataObject(new DeferredFiles(ready.Task));
        var native = (IDataObject)deferred;
        var format = new FORMATETC { cfFormat = 15, tymed = TYMED.TYMED_HGLOBAL, lindex = -1, dwAspect = DVASPECT.DVASPECT_CONTENT };
        if (native.QueryGetData(ref format) != 0) throw new Exception("CF_HDROP missing");
        string[] paths = ["中文测试.txt", "目录", "照片 2.jpg", "视频.mp4"];
        paths = paths.Select(Path.GetFullPath).ToArray();
        _ = Task.Run(async () => { await Task.Delay(150); ready.SetResult(paths); });
        native.GetData(ref format, out var medium);
        try
        {
            var text = new System.Text.StringBuilder(1024);
            if (DragQueryFile(medium.unionmember, uint.MaxValue, text, text.Capacity) != paths.Length)
                throw new Exception("Explorer drag item count mismatch");
            for (uint i = 0; i < paths.Length; i++)
                if (DragQueryFile(medium.unionmember, i, text, text.Capacity) == 0 || text.ToString() != paths[i])
                    throw new Exception("Explorer drag path mismatch");
        }
        finally { ReleaseStgMedium(ref medium); }
    }
    catch (Exception e) { failure = e; }
});
sta.SetApartmentState(ApartmentState.STA);
sta.Start();
if (!sta.Join(5000)) throw new TimeoutException("Shell data object timed out");
if (failure != null) throw failure;
Console.WriteLine("Explorer CF_HDROP delayed rendering passed.");

[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
static extern uint DragQueryFile(IntPtr drop, uint index, System.Text.StringBuilder name, int length);
[DllImport("ole32.dll")]
static extern void ReleaseStgMedium(ref STGMEDIUM medium);

string work = Directory.CreateTempSubdirectory("NearFile-").FullName;
try
{
    foreach (string name in new[] { @"..\a", "NUL.txt", "a:b", "a.", "C:\\test", "   " })
    {
        string safe = Wire.Destination(work, name);
        if (Path.GetDirectoryName(Path.GetFullPath(safe)) != work || Path.GetFileName(safe) == name)
            throw new Exception("Unsafe Windows path");
    }
    Console.WriteLine("Windows path tests passed.");
    TransferTests.Run(work);
    VideoTests.Run(work);
    foreach (string sample in args.Where(x => x.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)))
        Console.WriteLine($"{Path.GetFileName(sample)}: {VideoOrientation.Read(sample)}");
    await PairTests.Run(work);
    if (!args.Contains("--phone") && !args.Contains("--album") && !args.Contains("--idle")) return;
    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NearFile");
    using var hub = new Hub(dir);
    hub.Start();
    Console.WriteLine("Waiting for phone...");
    var deadline = DateTime.UtcNow.AddMinutes(6);
    while (hub.Phones.All(p => hub.Find(p.Id) == null))
    {
        if (DateTime.UtcNow > deadline) throw new TimeoutException();
        if (hub.Waiting.FirstOrDefault() is { } req)
        {
            Console.WriteLine($"Request {req}. Enter the phone code.");
            string? code = Console.ReadLine();
            req.Input.TrySetResult(code ?? "");
            Console.WriteLine(await req.Result.Task == null ? "Pairing failed" : "Paired");
        }
        else await Task.Delay(200);
    }
    var phone = hub.Phones.Single(p => hub.Find(p.Id) != null);
    var session = hub.Find(phone.Id)!;
    Console.WriteLine("Connected: " + phone.Name);
    if (args.Contains("--idle"))
    {
        // Leave long idle intervals so background heartbeats must keep the original TLS session alive.
        for (int i = 0; i <= 6; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(30));
            if (hub.Find(phone.Id) != session) throw new IOException("Unexpected reconnect");
            var count = await session.Run(w => session.HasFiles ? w.List("").Count : w.Gallery().Count);
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} same session, read {count} items");
        }
        return;
    }
    if (args.Contains("--album"))
    {
        if (!session.HasAlbum) throw new Exception("Enable album sharing first");
        await session.Run(w =>
        {
            var media = w.Gallery();
            foreach (string file in new[] { "NearFile-Test-Grid.jpg", "NearFile-Test-Clip.mp4" })
            {
                string source = Path.Combine(".tools", "albumTest", file);
                byte[] hash = SHA256.HashData(File.ReadAllBytes(source));
                var item = media.Single(m => m.Name == file && m.Album == "NearFile-Samples");
                if (item.Video != file.EndsWith(".mp4") || (item.Video && item.Duration < 2500))
                    throw new Exception("Media type or duration mismatch");
                foreach (bool large in new[] { false, true })
                {
                    using var image = new MemoryStream(w.Preview(item, large));
                    var jpeg = new System.Windows.Media.Imaging.JpegBitmapDecoder(image,
                        System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    if (jpeg.Frames[0].PixelWidth == 0) throw new Exception("Thumbnail failed");
                }
                var path = w.Download("", item, work, (_, _) => {});
                if (!SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash)) throw new Exception("Source mismatch");
                string name = "NearFile-Roundtrip-" + Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(file);
                string upload = Path.Combine(work, name);
                File.Copy(source, upload);
                w.Upload(upload, "", (_, _) => {}, true);
                Console.WriteLine("Imported " + name);
                var result = w.Gallery().Single(m => m.Name == name);
                string copy = w.Download("", result, work, (_, _) => {});
                if (!SHA256.HashData(File.ReadAllBytes(copy)).SequenceEqual(hash)) throw new Exception("Roundtrip mismatch");
                Console.WriteLine($"Preview, download, import and SHA256 verified: {file}");
            }
            return true;
        });
        return;
    }
    await session.Run(w =>
    {
        Console.WriteLine($"Directory listing OK. Items: {w.List("").Count}");
        string name = "近传测试-" + Guid.NewGuid().ToString("N")[..8];
        var from = Directory.CreateDirectory(Path.Combine(work, name));
        Directory.CreateDirectory(Path.Combine(from.FullName, "空目录"));
        string sub = from.CreateSubdirectory("嵌套").FullName;
        File.WriteAllBytes(Path.Combine(sub, "hello.bin"), RandomNumberGenerator.GetBytes(4194327));
        File.WriteAllText(Path.Combine(sub, "空.txt"), "");
        File.WriteAllText(Path.Combine(from.FullName, "使用说明.txt"), "NearFile test ✓");
        var dest = Directory.CreateDirectory(Path.Combine(work, "return"));
        w.Upload(from.FullName, "", (_, _) => {});
        var remote = w.List("").Single(f => f.Name == name && f.IsDirectory);
        string path = w.Download("", remote, dest.FullName, (_, _) => {});
        if (!Directory.Exists(Path.Combine(path, "空目录"))) throw new Exception("Missing empty directory");
        foreach (var f in from.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(path, Path.GetRelativePath(from.FullName, f.FullName));
            if (!SHA256.HashData(File.ReadAllBytes(copy)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(f.FullName))))
                throw new Exception("File content mismatch");
        }
        Console.WriteLine($"Roundtrip verified: {name}");
        return true;
    });
}
finally { Directory.Delete(work, true); }
