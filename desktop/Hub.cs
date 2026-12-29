using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace NearFile;

record Phone(string Id, string Name, string Token);
record Request(string Name, string Address)
{
    public TaskCompletionSource<string> Input { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override string ToString() => $"{Name}   ·   {Address}";
}

sealed class Hub : IDisposable
{
    public const int Port = 43582;
    const string Version = "NearFile/1";
    readonly TcpListener listener;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim capacity = new(24);
    readonly X509Certificate2 cert;
    readonly string file;
    readonly object gate = new();
    readonly Dictionary<string, Phone> saved;
    readonly Dictionary<string, Session> online = new();
    readonly List<Request> waiting = new();
    UdpClient? udp;
    public string Pin { get; }
    public event Action? Changed;
    public Request[] Waiting { get { lock (gate) return waiting.ToArray(); } }
    public Phone[] Phones { get { lock (gate) return saved.Values.ToArray(); } }
    public Session? Find(string id) { lock (gate) return online.GetValueOrDefault(id); }

    static byte[] Load(string path) =>
        ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
    static void Save(string path, byte[] contents)
    {
        File.WriteAllBytes(path + ".new", ProtectedData.Protect(contents, null, DataProtectionScope.CurrentUser));
        File.Move(path + ".new", path, true);
    }
    public int ListeningPort => ((IPEndPoint)listener.LocalEndpoint).Port;
    public Hub(string dir, bool loopbackOnly = false)
    {
        listener = loopbackOnly ? new TcpListener(IPAddress.Loopback, 0) : new TcpListener(IPAddress.Any, Port);
        Directory.CreateDirectory(dir);
        file = Path.Combine(dir, "phones.dat");
        saved = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Phone>>(Load(file))! : new();
        string key = Path.Combine(dir, "identity.dat");
        if (!File.Exists(key))
        {
            using var rsa = RSA.Create(3072);
            var req = new CertificateRequest("CN=NearFile", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var id = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            Save(key, id.Export(X509ContentType.Pfx));
        }
        cert = X509CertificateLoader.LoadPkcs12(Load(key), (string?)null, X509KeyStorageFlags.UserKeySet);
        Pin = Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
    }
    public void Start()
    {
        listener.Start();
        if (ListeningPort == Port)
        {
            udp = new UdpClient(Port);
            _ = Discover(udp, stop.Token);
        }
        _ = Listen(stop.Token);
    }
    async Task Discover(UdpClient socket, CancellationToken ct)
    {
        byte[] response = Encoding.UTF8.GetBytes($"{Version}|{Pin}|{Environment.MachineName}");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var packet = await socket.ReceiveAsync(ct);
                if (packet.Buffer.AsSpan().SequenceEqual("NearFile/1?"u8))
                    await socket.SendAsync(response, packet.RemoteEndPoint, ct);
            }
            catch (SocketException) { await Task.Delay(250, ct); }
        }
    }
    async Task Listen(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var tcp = await listener.AcceptTcpClientAsync(ct);
            if (!capacity.Wait(0)) { tcp.Dispose(); continue; }
            _ = Task.Run(() => Handle(tcp, ct));
        }
    }
    void Handle(TcpClient tcp, CancellationToken ct)
    {
        Request? request = null;
        Session? session = null;
        string id = "";
        try
        {
            using var cancel = ct.Register(tcp.Dispose);
            using var tls = new SslStream(tcp.GetStream());
            tcp.NoDelay = true;
            tls.ReadTimeout = tls.WriteTimeout = 10000;
            tls.AuthenticateAsServer(cert);
            var wire = new Wire(tls);
            string hello = wire.Read();
            if (hello is not (Version or "NearFile/2" or "NearFile/3")) return;
            id = wire.Read();
            string name = wire.Read(), token = wire.Read();
            string shares = hello == Version ? "F" : wire.Read();
            if (shares is not ("FA" or "A" or "F")) return;
            if (!IsId(id) || name.Length is < 1 or > 80 || name.Any(char.IsControl)) return;
            if (token == "")
            {
                string commitment = wire.Read();
                if (!IsId(commitment)) return;
                request = new Request(name, ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.ToString());
                lock (gate) waiting.Add(request);
                Changed?.Invoke();
                var input = request.Input.Task;
                var until = DateTime.UtcNow.AddMinutes(2);
                while (!input.Wait(400, ct))
                    if (DateTime.UtcNow >= until || tcp.Client.Poll(0, SelectMode.SelectRead) && tcp.Available == 0) return;
                string code = input.Result;
                wire.Send(code);
                string salt = wire.Read();
                token = wire.Read();
                if (!IsId(salt) || !IsId(token) ||
                    Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Pin + salt + code))) != commitment) return;
            }
            lock (gate)
            {
                if (request != null)
                {
                    var updated = new Phone(id, name, token);
                    Persist(id, updated);
                    waiting.Remove(request);
                }
                else if (!saved.TryGetValue(id, out var peer) || !IsId(token) ||
                         !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(peer.Token), Convert.FromHexString(token)))
                {
                    wire.Send("GONE");
                    return;
                }
                if (online.Remove(id, out var old)) old.Close();
                online[id] = session = new Session(tcp, wire, shares, hello == "NearFile/3");
            }
            wire.Send("OK");
            tls.ReadTimeout = tls.WriteTimeout = 60000;
            request?.Result.TrySetResult(id);
            Changed?.Invoke();
            session.Serve(ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
            or System.Security.Authentication.AuthenticationException or ObjectDisposedException) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            lock (gate)
            {
                if (request != null) waiting.Remove(request);
                if (session != null && online.GetValueOrDefault(id) == session) online.Remove(id);
            }
            request?.Result.TrySetResult(null);
            session?.Close();
            tcp.Dispose();
            capacity.Release();
            Changed?.Invoke();
        }
    }
    static bool IsId(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);
    void Persist(string id, Phone? value)
    {
        var next = new Dictionary<string, Phone>(saved);
        if (value == null) next.Remove(id);
        else next[id] = value;
        Save(file, JsonSerializer.SerializeToUtf8Bytes(next));
        if (value == null) saved.Remove(id);
        else saved[id] = value;
    }
    public void Remove(string id)
    {
        lock (gate)
        {
            Persist(id, null);
            if (online.Remove(id, out var connected)) connected.Forget();
        }
        Changed?.Invoke();
    }
    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        udp?.Dispose();
        cert.Dispose();
    }
}

// One ordered stream per phone. Heartbeats must never interleave with file bytes.
sealed class Session(TcpClient tcp, Wire wire, string shares, bool canDelete)
{
    public bool CanDelete => canDelete;
    public bool HasFiles => shares.Contains('F');
    public bool HasAlbum => shares.Contains('A');
    readonly BlockingCollection<Action> jobs = new();
    volatile bool closed;
    public Task<T> Run<T>(Func<Wire, T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            jobs.Add(() =>
            {
                if (closed) { result.TrySetException(new IOException("手机已断开连接")); return; }
                try { result.TrySetResult(action(wire)); }
                catch (Exception ex)
                {
                    if (ex is not RemoteError) Close();
                    result.TrySetException(ex);
                }
            });
        }
        catch (InvalidOperationException) { result.TrySetException(new IOException("连接已关闭")); }
        return result.Task;
    }
    public void Serve(CancellationToken ct)
    {
        try
        {
            while (!closed && !ct.IsCancellationRequested)
            {
                if (jobs.TryTake(out var job, 5000, ct)) job();
                else if (!closed) { wire.Send("PING"); wire.Check(); }
            }
        }
        finally
        {
            Close();
            while (jobs.TryTake(out var job)) job();
        }
    }
    public void Forget() => _ = Run(w => { w.Send("FORGET"); Close(); return true; });
    public void Close()
    {
        closed = true;
        jobs.CompleteAdding();
        tcp.Dispose();
    }
}
