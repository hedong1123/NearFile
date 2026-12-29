using NearFile;
using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

static class PairTests
{
    static string RandomHex() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static async Task Run(string dir)
    {
        var id = RandomHex();
        var key = RandomHex();
        const string correct = "023456";
        string pin;
        using (var hub = new Hub(dir, loopbackOnly: true))
        {
            hub.Start();
            pin = hub.Pin;
            foreach (string typed in new[] { "000000", correct })
            {
                using var client = Connect(hub, id, "", out var wire);
                string salt = RandomHex();
                wire.Send(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(pin + salt + correct))));
                if (!SpinWait.SpinUntil(() => hub.Waiting.Length == 1, 5000)) throw new Exception("Missing pairing request");
                var request = hub.Waiting.Single();
                request.Input.SetResult(typed);
                if (wire.Read() != typed) throw new Exception("Code mismatch");
                wire.Send(salt); wire.Send(key);
                string? paired = await request.Result.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (typed != correct)
                {
                    if (paired != null || hub.Phones.Length != 0) throw new Exception("Invalid code accepted");
                }
                else if (paired != id || wire.Read() != "OK") throw new Exception("Pairing failed");
            }
        }
        using var restarted = new Hub(dir, loopbackOnly: true);
        restarted.Start();
        if (restarted.Pin != pin) throw new Exception("Certificate changed");
        using (var bad = Connect(restarted, id, RandomHex(), out var denied))
            if (denied.Read() != "GONE") throw new Exception("Unpaired token accepted");
        using (var latest = Connect(restarted, id, key, out var phone, "NearFile/3"))
        {
            if (phone.Read() != "OK" || restarted.Find(id) is not { CanDelete: true, HasFiles: true, HasAlbum: true } pc)
                throw new Exception("Missing shared content or delete capability");
            var remove = pc.Run(w =>
            {
                w.DeleteFile("目录", new Item("样本.txt", false, 5, 10));
                return true;
            });
            if (phone.Read() != "DELETE" || phone.Read() != "目录/样本.txt") throw new Exception("Wrong delete target");
            byte[] metadata = new byte[17];
            latest.ReadExactly(metadata);
            if (metadata[0] != 0 || BinaryPrimitives.ReadInt64BigEndian(metadata.AsSpan(1)) != 5 ||
                BinaryPrimitives.ReadInt64BigEndian(metadata.AsSpan(9)) != 10)
                throw new Exception("Missing file safety checks");
            phone.Send("项目已变化");
            try { await remove; throw new Exception("Deletion rejection ignored"); }
            catch (RemoteError) { }
            foreach (bool legacyApproval in new[] { false, true })
            foreach (bool accept in new[] { false, true })
            {
                int prompts = 0;
                var batch = pc.Run(w =>
                {
                    w.DeleteMedia([new("i7", "1.jpg", "", 1, 0, 0), new("v9", "2.mp4", "", 2, 0, 3)], () => prompts++);
                    return true;
                });
                if (phone.Read() != "DELETE_MEDIA") throw new Exception("Expected media deletion");
                byte[] count = new byte[4];
                latest.ReadExactly(count);
                if (BinaryPrimitives.ReadInt32BigEndian(count) != 2 ||
                    phone.Read() != "i7" || phone.Read() != "v9") throw new Exception("Wrong media selection");
                for (int i = 0; legacyApproval && i < 2; i++)
                {
                    phone.Send("WAIT");
                    if (phone.Read() != "POLL") throw new Exception("Lost confirmation session");
                }
                string response = accept ? "OK" : legacyApproval ? "手机已取消删除" : "请授权 DCIM/Camera/";
                phone.Send(response);
                try { await batch; if (!accept) throw new Exception("Deletion failure ignored"); }
                catch (RemoteError ex) when (!accept && ex.Message == response) { }
                if (prompts != (legacyApproval ? 1 : 0)) throw new Exception("Unexpected mobile approval prompt count");
            }
            Console.WriteLine("File guards, desktop-only album deletion, missing grants and legacy approvals passed.");
        }
        using (var good = Connect(restarted, id, key, out var session))
        {
            if (session.Read() != "OK" || restarted.Find(id)?.CanDelete != false) throw new Exception("Legacy reconnect failed");
            restarted.Remove(id);
            if (session.Read() != "FORGET") throw new Exception("Missing removal notification");
        }
        using var old = Connect(restarted, id, key, out var revoked);
        if (revoked.Read() != "GONE" || restarted.Phones.Length != 0) throw new Exception("Removed token accepted");
        Console.WriteLine("Pairing, rejection, restart, deletion and revocation passed.");
    }

    static SslStream Connect(Hub hub, string id, string token, out Wire wire, string version = "NearFile/1")
    {
        var client = new TcpClient("127.0.0.1", hub.ListeningPort);
        var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
            cert != null && Convert.ToHexStringLower(SHA256.HashData(cert.GetRawCertData())) == hub.Pin);
        tls.ReadTimeout = tls.WriteTimeout = 5000;
        tls.AuthenticateAsClient("NearFile");
        wire = new Wire(tls);
        wire.Send(version); wire.Send(id); wire.Send("Phone"); wire.Send(token);
        if (version != "NearFile/1") wire.Send("FA");
        return tls;
    }
}
