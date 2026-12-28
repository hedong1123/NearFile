package app.nearby;

import android.app.*;
import android.content.*;
import android.os.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

public final class Sharing extends Service {
    static final class Computer {
        String pin, name, ip, token = "", code = "", error = "";
        long seen;
        Link link;
        boolean online;
        boolean saved() { return !token.isEmpty(); }
    }
    final Map<String, Computer> devices = new LinkedHashMap<>();
    final Handler ui = new Handler(Looper.getMainLooper());
    private volatile DatagramSocket udp;
    private volatile boolean stopped;
    private SharedPreferences prefs;
    private String id;
    Runnable changed;
    String folder;
    boolean sharing, album, searching = true;

    public final class Local extends Binder { Sharing get() { return Sharing.this; } }
    public IBinder onBind(Intent intent) { return new Local(); }
    public void onCreate() {
        prefs = getSharedPreferences("peers", MODE_PRIVATE);
        folder = prefs.getString("folder", "");
        album = prefs.getBoolean("album", false) && Gallery.available(this);
        ui.postDelayed(() -> { searching = false; if (devices.isEmpty()) refresh(); }, 9000);
        id = prefs.getString("id", Link.randomId());
        prefs.edit().putString("id", id).apply();
        for (String pin : prefs.getAll().keySet()) {
            if (!pin.matches("[0-9a-f]{64}")) continue;
            Computer c = new Computer();
            c.pin = pin; c.token = prefs.getString(pin, "");
            c.name = prefs.getString("name" + pin, "Windows"); c.ip = "";
            devices.put(pin, c);
        }
        new Thread(this::discover, "discovery").start();
    }
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null || "stop".equals(intent.getAction())) { pause(); return START_NOT_STICKY; }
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
        for (Computer c : devices.values()) if (c.saved() && recent(c)) connect(c);
        refresh();
        return START_NOT_STICKY;
    }
    void pause() {
        sharing = false;
        for (Computer c : devices.values()) disconnect(c);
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
    static boolean recent(Computer c) { return SystemClock.elapsedRealtime() - c.seen < 10000 && c.seen > 0; }
    private void discover() {
        byte[] question = (Link.VERSION + "?").getBytes(StandardCharsets.UTF_8);
        while (!stopped) {
            try (DatagramSocket s = new DatagramSocket()) {
                udp = s; s.setBroadcast(true); s.setSoTimeout(1000);
                long next = 0;
                while (!stopped) {
                    if (SystemClock.elapsedRealtime() >= next) {
                        next = SystemClock.elapsedRealtime() + 3000;
                        Set<InetAddress> addresses = new HashSet<>();
                        addresses.add(InetAddress.getByName("255.255.255.255"));
                        for (NetworkInterface iface : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                            if (!iface.isUp() || iface.isLoopback()) continue;
                            for (InterfaceAddress address : iface.getInterfaceAddresses())
                                if (address.getBroadcast() != null) addresses.add(address.getBroadcast());
                        }
                        for (InetAddress ip : addresses) {
                            try { s.send(new DatagramPacket(question, question.length, ip, Link.PORT)); }
                            catch (Exception ignored) {}
                        }
                        ui.post(() -> {
                            if (devices.values().removeIf(c -> !recent(c) && !c.saved() && c.link == null)) refresh();
                        });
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
        boolean update = !host.equals(c.ip) || !recent(c);
        c.seen = SystemClock.elapsedRealtime(); c.pin = pin; c.ip = host;
        if (!c.saved()) c.name = name;
        if (sharing && c.saved() && c.link == null) connect(c);
        else if (update) refresh();
    }
    void connect(Computer c) {
        if (c.link != null || (folder.isEmpty() && !album) || !sharing) return;
        Link link = new Link();
        c.link = link; c.error = ""; refresh();
        String host = c.ip, token = c.token;
        Tree tree = folder.isEmpty() ? null : new Tree(getContentResolver(), folder);
        Gallery gallery = album && Gallery.available(this) ? new Gallery(this) : null;
        if (tree == null && gallery == null) { disconnect(c); return; }
        new Thread(() -> {
            try (Link client = link) {
                client.run(host, c.pin, id, Build.MODEL, token, tree, gallery, new Link.Events() {
                    public void code(String value) {
                        ui.post(() -> { if (c.link == link) { c.code = value; refresh(); } });
                    }
                    public void connected(String key) {
                        ui.post(() -> {
                            if (c.link != link) return;
                            c.code = ""; c.online = true; c.token = key;
                            prefs.edit().putString(c.pin, key).putString("name" + c.pin, c.name).apply();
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
                    c.error = c.online ? "" : (c.code.isEmpty() ? "连接失败，请检查网络" : "验证码错误或已过期");
                    disconnect(c); refresh();
                });
            }
        }, "phone-" + host).start();
    }
    void disconnect(Computer c) {
        c.code = ""; c.online = false;
        if (c.link != null) c.link.close();
        c.link = null;
    }
    void forget(Computer c) {
        disconnect(c); c.token = ""; c.error = "";
        prefs.edit().remove(c.pin).remove("name" + c.pin).apply();
        refresh();
    }
    public void onDestroy() {
        stopped = true;
        if (udp != null) udp.close();
        ui.removeCallbacksAndMessages(null);
        for (Computer c : devices.values()) disconnect(c);
        super.onDestroy();
    }
}
