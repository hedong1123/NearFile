package app.nearby;

import android.app.*;
import android.content.*;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.net.wifi.WifiManager;
import android.os.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

public final class Sharing extends Service {
    private static final long DISCOVERY_TTL = 10000;
    static final class Computer {
        String pin, name, advertisedName, ip, token = "", code = "", error = "";
        long seen, nextRetry;
        String lastHost = "";
        Link link;
        boolean online;
        boolean saved() { return !token.isEmpty(); }
        String status() {
            if (online) return "已连接";
            return saved() && seen == 0 ? "离线" : "待连接";
        }
    }
    final Map<String, Computer> devices = new LinkedHashMap<>();
    final Handler ui = new Handler(Looper.getMainLooper());
    private volatile DatagramSocket udp;
    private volatile boolean stopped;
    private SharedPreferences prefs;
    private String id;
    private PowerManager.WakeLock cpu;
    private WifiManager.WifiLock wifi;
    Runnable changed;
    Link.Approval pending;
    Computer requester;
    String folder;
    boolean sharing, album, searching = true, refreshing;

    public final class Local extends Binder { Sharing get() { return Sharing.this; } }
    public IBinder onBind(Intent intent) { return new Local(); }
    public void onCreate() {
        prefs = getSharedPreferences("peers", MODE_PRIVATE);
        folder = prefs.getString("folder", "");
        album = prefs.getBoolean("album", false) && Gallery.available(this);
        ui.postDelayed(() -> { searching = false; if (devices.isEmpty()) refresh(); }, 9000);
        ui.postDelayed(this::checkPresence, 1000);
        id = prefs.getString("id", Link.randomId());
        prefs.edit().putString("id", id).apply();
        for (String pin : prefs.getAll().keySet()) {
            if (!pin.matches("[0-9a-f]{64}")) continue;
            Computer c = new Computer();
            c.pin = pin; c.token = prefs.getString(pin, "");
            c.name = prefs.getString("name" + pin, "Windows"); c.ip = "";
            c.lastHost = prefs.getString("host" + pin, "");
            devices.put(pin, c);
        }
        new Thread(this::discover, "discovery").start();
    }
    public int onStartCommand(Intent intent, int flags, int startId) {
        // Only the system may restart a previously started sticky service with a null intent.
        if ((intent != null && "stop".equals(intent.getAction())) || (folder.isEmpty() && !album)) {
            pause();
            return START_NOT_STICKY;
        }
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel("share", "局域网共享", NotificationManager.IMPORTANCE_LOW));
        PendingIntent home = PendingIntent.getActivity(this, 0, new Intent(this, Main.class), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 1, new Intent(this, Sharing.class).setAction("stop"), PendingIntent.FLAG_IMMUTABLE);
        startForeground(11, new Notification.Builder(this, "share")
            .setSmallIcon(android.R.drawable.stat_sys_upload).setContentTitle("近传 · 正在共享")
            .setContentText("已配对的电脑可访问" + (folder.isEmpty() ? "相册" : album ? "文件夹和相册" : "共享文件夹"))
            .setOngoing(true).setContentIntent(home)
            .addAction(new Notification.Action.Builder(null, "停止共享", stop).build()).build());
        sharing = true;
        holdNetwork();
        for (Computer c : devices.values()) if (c.saved() && c.seen != 0) connect(c);
        refresh();
        return START_STICKY;
    }
    private void holdNetwork() {
        // A partial lock keeps the service processing TLS requests without lighting the screen.
        if (cpu == null) {
            cpu = getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "NearFile:sharing");
            cpu.setReferenceCounted(false);
        }
        if (!cpu.isHeld()) cpu.acquire();
        WifiManager manager = getApplicationContext().getSystemService(WifiManager.class);
        if (manager == null) return;
        if (wifi == null) {
            wifi = manager.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "NearFile:wifi");
            wifi.setReferenceCounted(false);
        }
        if (!wifi.isHeld()) wifi.acquire();
    }
    private void releaseNetwork() {
        if (wifi != null && wifi.isHeld()) wifi.release();
        if (cpu != null && cpu.isHeld()) cpu.release();
    }
    void pause() {
        sharing = false;
        for (Computer c : devices.values()) disconnect(c);
        releaseNetwork();
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
        refresh();
    }
    void setFolder(String value) {
        for (Computer c : devices.values()) disconnect(c);
        prefs.edit().putString("folder", value).apply();
        folder = value; refresh();
    }
    void setAlbum(boolean value) {
        for (Computer c : devices.values()) disconnect(c);
        album = value && Gallery.available(this);
        prefs.edit().putBoolean("album", album).apply();
        if (!album && folder.isEmpty()) pause();
        else refresh();
    }
    void refresh() { if (changed != null) changed.run(); }
    private void checkPresence() {
        if (stopped) return;
        long now = SystemClock.elapsedRealtime();
        if (expireBefore(now - DISCOVERY_TTL)) refresh();
        // Some access points suppress broadcasts to sleeping phones. Retry the last
        // authenticated address directly, still verifying the pinned TLS certificate.
        if (sharing) for (Computer c : devices.values()) {
            if (!c.saved() || c.link != null || c.lastHost.isEmpty() || now < c.nextRetry) continue;
            c.nextRetry = now + 15000;
            ConnectivityManager net = getSystemService(ConnectivityManager.class);
            NetworkCapabilities caps = net.getNetworkCapabilities(net.getActiveNetwork());
            if (caps != null && (caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
                caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))) connect(c, c.lastHost, c.name);
        }
        ui.postDelayed(this::checkPresence, 1000);
    }
    // All mutations of the device list run on the main thread, even when
    // the network interface disappears and the discovery loop is retrying.
    private boolean expireBefore(long cutoff) {
        boolean changed = false;
        for (Iterator<Computer> it = devices.values().iterator(); it.hasNext();) {
            Computer c = it.next();
            if (c.seen != 0 && c.seen >= cutoff) continue;
            if (c.online && c.link.missedHeartbeats()) {
                disconnect(c);
                changed = true;
            }
            if (c.seen != 0) {
                c.seen = 0;
                changed = true;
            }
            if (!c.saved() && c.link == null) { it.remove(); changed = true; }
        }
        return changed;
    }
    void scanNow() {
        if (refreshing || stopped) return;
        refreshing = true;
        long started = SystemClock.elapsedRealtime();
        refresh();
        Set<String> known = new HashSet<>();
        for (Computer c : devices.values()) if (!c.ip.isEmpty()) known.add(c.ip);
        // Probe saved addresses as well as the LAN. Never recycle the TLS
        // connection: a refresh must not interrupt an upload or pairing.
        new Thread(() -> {
            DatagramSocket socket = udp;
            if (socket == null || socket.isClosed()) return;
            try { probe(socket, known); } catch (Exception ignored) {}
        }, "manual-discovery").start();
        ui.postDelayed(() -> {
            expireBefore(started);
            searching = refreshing = false;
            refresh();
        }, 3000);
    }
    private void probe(DatagramSocket socket, Set<String> known) throws Exception {
        byte[] question = (Link.VERSION + "?").getBytes(StandardCharsets.UTF_8);
        Set<InetAddress> addresses = new HashSet<>();
        addresses.add(InetAddress.getByName("255.255.255.255"));
        for (String host : known) addresses.add(InetAddress.getByName(host));
        for (NetworkInterface iface : Collections.list(NetworkInterface.getNetworkInterfaces())) {
            if (!iface.isUp() || iface.isLoopback()) continue;
            for (InterfaceAddress address : iface.getInterfaceAddresses())
                if (address.getBroadcast() != null) addresses.add(address.getBroadcast());
        }
        for (InetAddress ip : addresses) {
            try { socket.send(new DatagramPacket(question, question.length, ip, Link.PORT)); }
            catch (java.io.IOException ignored) {}
        }
    }
    private void discover() {
        while (!stopped) {
            try (DatagramSocket s = new DatagramSocket()) {
                udp = s; s.setBroadcast(true); s.setSoTimeout(1000);
                long next = 0;
                while (!stopped) {
                    if (SystemClock.elapsedRealtime() >= next) {
                        next = SystemClock.elapsedRealtime() + 3000;
                        probe(s, Collections.emptySet());
                    }
                    DatagramPacket p = new DatagramPacket(new byte[512], 512);
                    try { s.receive(p); } catch (SocketTimeoutException timeout) { continue; }
                    String[] data = new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8).split("[|]", 3);
                    if (data.length == 3 && data[0].equals(Link.VERSION) && data[1].matches("[0-9a-f]{64}") &&
                            data[2].matches("[^\\p{Cntrl}]{1,64}") && p.getPort() == Link.PORT)
                        ui.post(() -> found(data[1], data[2], p.getAddress().getHostAddress()));
                }
            } catch (Exception e) { SystemClock.sleep(1500); }
        }
    }
    private void found(String pin, String name, String host) {
        if (stopped || (!devices.containsKey(pin) && devices.size() >= 100)) return;
        Computer c = devices.computeIfAbsent(pin, k -> new Computer());
        boolean update = !host.equals(c.ip) || c.seen == 0;
        if (c.online && !host.equals(c.ip)) return;
        c.seen = SystemClock.elapsedRealtime(); c.pin = pin; c.ip = host;
        c.advertisedName = name;
        if (!name.equals(c.name) && (!c.saved() || c.online)) {
            c.name = name;
            if (c.saved()) prefs.edit().putString("name" + pin, name).apply();
            update = true;
        }
        if (sharing && c.saved() && c.link == null) connect(c);
        else if (update) refresh();
    }
    void connect(Computer c) {
        connect(c, c.ip, c.advertisedName);
    }
    private void connect(Computer c, String host, String name) {
        if (c.link != null || (folder.isEmpty() && !album) || !sharing) return;
        Link link = new Link();
        c.link = link; c.error = ""; refresh();
        String token = c.token;
        Tree tree = folder.isEmpty() ? null : new Tree(getContentResolver(), folder);
        Gallery gallery = album && Gallery.available(this) ? new Gallery(this) : null;
        if (tree == null && gallery == null) { disconnect(c); return; }
        new Thread(() -> {
            try (Link client = link) {
                client.run(host, c.pin, id, Build.MODEL, token, tree, gallery, new Link.Events() {
                    public void requestDelete(Link.Approval request) {
                        ui.post(() -> {
                            if ((pending != null && !pending.result.isDone()) || c.link != link || request.result.isDone()) {
                                request.result.complete(false);
                                return;
                            }
                            pending = request;
                            requester = c;
                            request.result.whenComplete((ok, error) -> ui.post(() -> {
                                if (pending == request) {
                                    pending = null;
                                    requester = null;
                                    refresh();
                                }
                            }));
                            refresh();
                        });
                    }
                    public void code(String value) {
                        ui.post(() -> { if (c.link == link) { c.code = value; refresh(); } });
                    }
                    public void connected(String key) {
                        ui.post(() -> {
                            if (c.link != link) return;
                            c.name = c.advertisedName = name; c.ip = c.lastHost = host;
                            c.seen = SystemClock.elapsedRealtime();
                            c.code = ""; c.online = true; c.token = key;
                            prefs.edit().putString(c.pin, key).putString("name" + c.pin, c.name)
                                .putString("host" + c.pin, host).apply();
                            refresh();
                        });
                    }
                    public void forgotten() {
                        ui.post(() -> { if (c.link == link) forget(c); });
                    }
                });
            } catch (Exception e) {
                ui.post(() -> {
                    if (c.link != link) return;
                    if (c.online) { c.seen = 0; c.nextRetry = SystemClock.elapsedRealtime() + 1500; }
                    c.error = c.saved() ? "" : (c.code.isEmpty() ? "连接失败，请检查网络" : "验证码错误或已过期");
                    disconnect(c); refresh();
                });
            }
        }, "phone-" + host).start();
    }
    void disconnect(Computer c) {
        if (requester == c && pending != null) pending.result.complete(false);
        c.code = ""; c.online = false;
        if (c.link != null) c.link.close();
        c.link = null;
    }
    void forget(Computer c) {
        disconnect(c); c.token = ""; c.error = "";
        c.lastHost = "";
        prefs.edit().remove(c.pin).remove("name" + c.pin).remove("host" + c.pin).apply();
        refresh();
    }
    public void onDestroy() {
        stopped = true;
        releaseNetwork();
        if (udp != null) udp.close();
        ui.removeCallbacksAndMessages(null);
        for (Computer c : devices.values()) disconnect(c);
        super.onDestroy();
    }
}
