package app.nearby;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.*;
import java.util.*;
import java.util.concurrent.*;
import javax.net.ssl.*;

/** The phone always initiates the connection. Only a pinned PC can issue commands. */
final class Link implements Closeable {
    static final int PORT = 43582;
    static final String VERSION = "NearFile/1";
    private static final SecureRandom RNG = new SecureRandom();
    private final Socket socket = new Socket();
    private volatile long waitingSince;

    // The PC sends a heartbeat every five seconds while idle. Do not time out
    // active transfers or slow document providers just because discovery stopped.
    boolean missedHeartbeats() {
        long start = waitingSince;
        // Time spent suspended is not evidence of a failed connection.
        return start > 0 && android.os.SystemClock.uptimeMillis() - start >= 30000;
    }
    private DataInputStream in;
    private DataOutputStream out;
    private final byte[] buffer = new byte[128 * 1024];

    static final class Entry {
        final String name;
        final boolean dir;
        final long size, time;
        Entry(String name, boolean dir, long size, long time) {
            this.name = name; this.dir = dir; this.size = size; this.time = time;
        }
    }

    interface Storage {
        List<Entry> list(String path) throws Exception;
        InputStream read(String path) throws Exception;
        void delete(String path, boolean directory, long size, long modified) throws Exception;
        String mkdir(String parent, String name) throws Exception;
        String write(String parent, String name, InputStream source, long length) throws Exception;
    }
    interface Events {
        void code(String value);
        void connected(String secret);
        void forgotten();
        void requestDelete(Approval request);
    }

    static final class Approval {
        final String id = randomId();
        final android.app.PendingIntent intent;
        final int count;
        final CompletableFuture<Boolean> result = new CompletableFuture<>();
        Approval(android.app.PendingIntent intent, int count) {
            this.intent = intent;
            this.count = count;
        }
    }

    private void approve(Events events, android.app.PendingIntent intent, int count) throws Exception {
        Approval request = new Approval(intent, count);
        events.requestDelete(request);
        try {
            long until = android.os.SystemClock.elapsedRealtime() + 120000;
            while (!request.result.isDone()) {
                if (android.os.SystemClock.elapsedRealtime() >= until)
                    throw new IOException("确认超时，请在手机上检查结果");
                // Keep the ordered stream alive and detect a disconnected PC.
                send("WAIT"); out.flush();
                if (!"POLL".equals(receive())) throw new IOException("删除请求中断");
                try { request.result.get(2, TimeUnit.SECONDS); }
                catch (TimeoutException ignored) {}
            }
            if (!request.result.get()) throw new IOException("手机已取消删除");
        } finally { request.result.complete(false); }
    }

    static String hex(byte[] data) {
        StringBuilder s = new StringBuilder();
        for (byte b : data) s.append(Integer.toHexString(256 + (b & 255)).substring(1));
        return s.toString();
    }

    static String hash(byte[] data) throws GeneralSecurityException {
        return hex(MessageDigest.getInstance("SHA-256").digest(data));
    }

    static String randomId() {
        byte[] b = new byte[32]; RNG.nextBytes(b); return hex(b);
    }

    private void send(String s) throws IOException {
        byte[] b = s.getBytes(StandardCharsets.UTF_8);
        if (b.length > 65536) throw new IOException("字段过长");
        out.writeInt(b.length); out.write(b);
    }

    private String receive() throws IOException {
        int n = in.readInt();
        if (n < 0 || n > 65536) throw new IOException("无效消息");
        byte[] b = new byte[n]; in.readFully(b);
        return new String(b, StandardCharsets.UTF_8);
    }

    static void copy(InputStream source, OutputStream dest, long length) throws IOException {
        byte[] buf = new byte[131072];
        while (length > 0) {
            int count = source.read(buf, 0, (int)Math.min(length, buf.length));
            if (count < 0) throw new EOFException();
            dest.write(buf, 0, count); length -= count;
        }
    }

    void run(String host, String pin, String id, String name, String secret,
             Storage storage, Gallery gallery, Events events) throws Exception {
        socket.connect(new InetSocketAddress(host, PORT), 5000);
        socket.setSoTimeout(10000);
        socket.setTcpNoDelay(true);
        socket.setKeepAlive(true);
        SSLContext ctx = SSLContext.getInstance("TLS");
        ctx.init(null, new TrustManager[] { new X509TrustManager() {
            public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            public void checkClientTrusted(X509Certificate[] c, String type) throws CertificateException {
                throw new CertificateException();
            }
            public void checkServerTrusted(X509Certificate[] c, String type) throws CertificateException {
                try {
                    c[0].checkValidity();
                    if (!hash(c[0].getEncoded()).equals(pin)) throw new CertificateException("电脑指纹不匹配");
                } catch (GeneralSecurityException e) { throw new CertificateException(e); }
            }
        } }, RNG);
        SSLSocket tls = (SSLSocket)ctx.getSocketFactory().createSocket(socket, host, PORT, true);
        tls.startHandshake();
        in = new DataInputStream(new BufferedInputStream(tls.getInputStream(), 65536));
        out = new DataOutputStream(new BufferedOutputStream(tls.getOutputStream(), 65536));
        send("NearFile/3"); send(id); send(name); send(secret);
        send(gallery == null ? "F" : storage == null ? "A" : "FA");
        if (secret.isEmpty()) {
            String code = String.format(Locale.ROOT, "%06d", RNG.nextInt(1000000));
            String salt = randomId();
            send(hash((pin + salt + code).getBytes(StandardCharsets.US_ASCII)));
            out.flush();
            tls.setSoTimeout(125000);
            events.code(code);
            String typed = receive();
            if (!MessageDigest.isEqual(code.getBytes(StandardCharsets.US_ASCII),
                                       typed.getBytes(StandardCharsets.UTF_8)))
                throw new IOException("验证码不正确，请重新连接");
            secret = randomId();
            send(salt); send(secret);
        }
        out.flush();
        tls.setSoTimeout(60000);
        String status = receive();
        if ("GONE".equals(status)) { events.forgotten(); return; }
        if (!"OK".equals(status)) throw new IOException("连接请求已失效");
        events.connected(secret);
        while (true) {
            waitingSince = android.os.SystemClock.uptimeMillis();
            String op = receive();
            waitingSince = 0;
            if ("FORGET".equals(op)) { events.forgotten(); return; }
            if ("PING".equals(op)) send("OK");
            else if (gallery != null && "GALLERY".equals(op)) {
                List<Gallery.Media> media;
                try { media = gallery.list(); }
                catch (Exception e) { error(e); continue; }
                send("OK"); out.writeInt(media.size());
                for (Gallery.Media m : media) {
                    send(m.key); send(m.name); send(m.album);
                    out.writeLong(m.size); out.writeLong(m.time); out.writeLong(m.duration);
                }
            } else if (gallery != null && "DELETE_MEDIA".equals(op)) {
                int count = in.readInt();
                if (count < 1 || count > 40) throw new IOException("无效的相册选择");
                List<String> keys = new ArrayList<>();
                for (int i = 0; i < count; i++) keys.add(receive());
                try { gallery.delete(keys, (intent, n) -> approve(events, intent, n)); }
                catch (Exception e) { error(e); continue; }
                send("OK");
            } else if (gallery != null && ("THUMB".equals(op) || "PREVIEW".equals(op))) {
                String key = receive();
                byte[] image;
                try { image = gallery.preview(key, "PREVIEW".equals(op)); }
                catch (Exception e) { error(e); continue; }
                send("OK"); out.writeInt(image.length); out.write(image);
            } else if (gallery != null && "IMPORT".equals(op)) {
                String filename = receive(), type;
                long length = in.readLong();
                try {
                    if (length <= 0) throw new IOException("媒体文件为空");
                    type = gallery.mime(filename);
                } catch (Exception e) { error(e); continue; }
                // Complete the preflight before the PC starts sending bytes.
                send("OK"); out.flush();
                try { gallery.insert(filename, type, in, length); }
                catch (Exception e) { error(e); throw e; }
                send("OK");
            } else if (storage != null && "LIST".equals(op)) {
                String path = receive();
                List<Entry> files;
                try { files = storage.list(path); }
                catch (Exception e) { error(e); continue; }
                send("OK"); out.writeInt(files.size());
                for (Entry f : files) {
                    send(f.name); out.writeBoolean(f.dir); out.writeLong(f.size); out.writeLong(f.time);
                }
            } else if (storage != null && "DELETE".equals(op)) {
                String path = receive();
                boolean directory = in.readBoolean();
                long size = in.readLong(), modified = in.readLong();
                try { storage.delete(path, directory, size, modified); }
                catch (Exception e) { error(e); continue; }
                send("OK");
            } else if ((storage != null && "GET".equals(op)) || (gallery != null && "MEDIA".equals(op))) {
                String path = receive();
                InputStream stream;
                try { stream = Objects.requireNonNull("MEDIA".equals(op) ? gallery.read(path) : storage.read(path)); }
                catch (Exception e) { error(e); continue; }
                try (InputStream file = stream) {
                    send("OK");
                    int n;
                    while ((n = file.read(buffer)) != -1) {
                        if (n > 0) { out.writeInt(n); out.write(buffer, 0, n); }
                    }
                }
                out.writeInt(0);
            } else if (storage != null && ("MKDIR".equals(op) || "PUT".equals(op))) {
                String parent = receive(), filename = receive();
                String actual;
                if ("PUT".equals(op)) {
                    long size = in.readLong();
                    if (size < 0) throw new IOException("文件长度无效");
                    // A failed write may leave unread bytes, so close this connection.
                    try { actual = storage.write(parent, filename, in, size); }
                    catch (Exception e) { error(e); throw e; }
                } else {
                    try { actual = storage.mkdir(parent, filename); }
                    catch (Exception e) { error(e); continue; }
                }
                send("OK"); send(actual);
            } else throw new IOException("不支持的操作");
            out.flush();
        }
    }

    private void error(Exception e) throws IOException {
        send("手机无法完成操作。 " + (e.getMessage() == null ? "请检查授权和剩余空间。" : e.getMessage()));
        out.flush();
    }
    public void close() {
        try { socket.close(); } catch (IOException ignored) {}
    }
}
