using NearFile;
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
        using (var good = Connect(restarted, id, key, out var session))
        {
            if (session.Read() != "OK") throw new Exception("Reconnect failed");
            restarted.Remove(id);
            if (session.Read() != "FORGET") throw new Exception("Missing removal notification");
        }
        using var old = Connect(restarted, id, key, out var revoked);
        if (revoked.Read() != "GONE" || restarted.Phones.Length != 0) throw new Exception("Removed token accepted");
        Console.WriteLine("Pairing, rejection, restart, deletion and revocation passed.");
    }

    static SslStream Connect(Hub hub, string id, string token, out Wire wire)
    {
        var client = new TcpClient("127.0.0.1", hub.ListeningPort);
        var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
            cert != null && Convert.ToHexStringLower(SHA256.HashData(cert.GetRawCertData())) == hub.Pin);
        tls.ReadTimeout = tls.WriteTimeout = 5000;
        tls.AuthenticateAsClient("NearFile");
        wire = new Wire(tls);
        wire.Send("NearFile/1"); wire.Send(id); wire.Send("Phone"); wire.Send(token);
        return tls;
    }
}
