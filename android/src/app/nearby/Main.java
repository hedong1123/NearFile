package app.nearby;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.*;
import android.provider.DocumentsContract;
import android.view.*;
import android.view.animation.*;
import android.widget.*;

public final class Main extends Activity {
    private static final int INK = 0xff1c1d20, MUTED = 0xff70737a, LIGHT = 0xfff5f6f7;
    private LinearLayout page;
    private Sharing service;
    private static final int SHARE_FOLDER = 1, DELETE_FOLDER = 5;
    private static final int READ_WRITE = Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION;
    private final ServiceConnection binding = new ServiceConnection() {
        public void onServiceConnected(ComponentName name, IBinder binder) {
            service = ((Sharing.Local)binder).get();
            service.changed = Main.this::render;
            render();
        }
        public void onServiceDisconnected(ComponentName name) { service = null; }
    };

    protected void onCreate(Bundle state) {
        super.onCreate(state);
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Color.WHITE);
        scroll.setOnApplyWindowInsetsListener((v, in) -> {
            v.setPadding(in.getSystemWindowInsetLeft(), in.getSystemWindowInsetTop(),
                in.getSystemWindowInsetRight(), in.getSystemWindowInsetBottom());
            return in;
        });
        page = new LinearLayout(this); page.setOrientation(LinearLayout.VERTICAL);
        page.setPadding(dp(24), dp(26), dp(24), dp(36));
        scroll.addView(page); setContentView(scroll);
        bindService(new Intent(this, Sharing.class), binding, BIND_AUTO_CREATE);
    }
    protected void onDestroy() {
        if (service != null) service.changed = null;
        unbindService(binding); super.onDestroy();
    }
    private int dp(int px) { return Math.round(getResources().getDisplayMetrics().density * px); }
    private GradientDrawable rounded(int color, int radius) {
        GradientDrawable bg = new GradientDrawable(); bg.setColor(color); bg.setCornerRadius(dp(radius)); return bg;
    }
    private LinearLayout row(LinearLayout box, boolean horizontal, int top) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(horizontal ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        if (horizontal) r.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(top); box.addView(r, lp); return r;
    }
    private TextView text(ViewGroup parent, String label, int size, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(label); t.setTextSize(size); t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setPadding(0, dp(3), 0, dp(3)); t.setLineSpacing(dp(2), 1);
        parent.addView(t); return t;
    }
    private void grow(View v) { v.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1)); }
    private void button(ViewGroup box, String label, boolean primary, Runnable click) {
        TextView t = text(box, label, 14, primary ? Color.WHITE : INK, true);
        t.setPadding(dp(16), dp(12), dp(16), dp(12)); t.setGravity(Gravity.CENTER);
        t.setBackground(rounded(primary ? INK : 0xffebedef, 24));
        t.setOnClickListener(v -> click.run());
    }
    private LinearLayout panel() {
        LinearLayout card = row(page, false, 12); card.setBackground(rounded(LIGHT, 18));
        card.setPadding(dp(18), dp(15), dp(18), dp(17)); return card;
    }
    private void panelHeader(LinearLayout card, String title, String status, String details) {
        card.setPadding(dp(18), dp(2), dp(6), dp(10));
        LinearLayout header = row(card, true, 0);
        header.setGravity(Gravity.TOP);
        LinearLayout labels = row(header, false, 0);
        grow(labels);
        labels.setPadding(0, dp(8), 0, 0);
        text(labels, title, 16, INK, true);
        text(labels, status, 14, MUTED, false);
        ImageButton more = new ImageButton(this) {
            private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
            @Override protected void onDraw(Canvas canvas) {
                paint.setColor(MUTED);
                for (int i = -1; i <= 1; i++)
                    canvas.drawCircle(getWidth() / 2f, getHeight() / 2f + i * dp(6), dp(2), paint);
            }
        };
        String caption = title + "共享说明";
        more.setContentDescription(caption);
        more.setBackground(new android.graphics.drawable.RippleDrawable(
            android.content.res.ColorStateList.valueOf(0x18000000), null, rounded(Color.WHITE, 24)));
        more.setOnClickListener(v -> new AlertDialog.Builder(this).setTitle(caption)
            .setMessage(details).setPositiveButton("知道了", null).show());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(dp(48), dp(48));
        header.addView(more, lp);
    }
    private void start() {
        startForegroundService(new Intent(this, Sharing.class));
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS") != 0)
            requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"}, 3);
    }
    private void enableAlbum() {
        if (service == null) return;
        if (!Gallery.available(this)) {
            toast("未授权相册，请在系统应用权限中允许访问照片和视频");
            return;
        }
        service.setAlbum(true);
        start();
    }
    private void chooseAlbum() {
        if (Gallery.available(this) && !Gallery.limited(this)) enableAlbum();
        else requestPermissions(Gallery.permissions(), 4);
    }
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(request, permissions, results);
        if (request == 4 && results.length > 0) enableAlbum();
    }
    protected void onResume() {
        super.onResume();
        if (service != null && service.album && !Gallery.available(this)) service.setAlbum(false);
    }
    private ViewGroup cardActions(LinearLayout card) {
        ViewGroup actions = new ViewGroup(this) {
            private int arrange(int width, boolean layout) {
                int x = 0, y = 0, lineHeight = 0;
                for (int i = 0; i < getChildCount(); i++) {
                    View child = getChildAt(i);
                    if (!layout) child.measure(MeasureSpec.makeMeasureSpec(width, MeasureSpec.AT_MOST),
                        MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED));
                    int w = child.getMeasuredWidth(), h = child.getMeasuredHeight();
                    if (x > 0 && x + w > width) {
                        y += lineHeight + dp(6);
                        x = lineHeight = 0;
                    }
                    if (layout) child.layout(x, y, x + w, y + h);
                    x += w + dp(8);
                    lineHeight = Math.max(lineHeight, h);
                }
                return y + lineHeight;
            }
            @Override protected void onMeasure(int widthSpec, int heightSpec) {
                int width = MeasureSpec.getSize(widthSpec);
                setMeasuredDimension(width, resolveSize(arrange(width, false), heightSpec));
            }
            @Override protected void onLayout(boolean changed, int l, int t, int r, int b) {
                arrange(r - l, true);
            }
        };
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(5);
        lp.rightMargin = dp(12);
        card.addView(actions, lp);
        return actions;
    }
    private void pick(int request) {
        startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE)
            .addFlags(READ_WRITE | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION), request);
    }
    private void release(Uri uri) {
        try {
            getContentResolver().releasePersistableUriPermission(uri, READ_WRITE);
        } catch (SecurityException e) { toast("请检查系统目录授权"); }
    }
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if ((request != SHARE_FOLDER && request != DELETE_FOLDER) || result != RESULT_OK ||
            data == null || data.getData() == null || (service == null && request == SHARE_FOLDER)) return;
        Uri uri = data.getData();
        if (request == DELETE_FOLDER && !Gallery.localTree(uri)) {
            toast("请选择手机存储或 SD 卡中的相册目录");
            return;
        }
        try {
            getContentResolver().takePersistableUriPermission(uri, READ_WRITE);
            if (request == DELETE_FOLDER) {
                if (service != null) render();
                toast("已授权，可在电脑上重试删除");
                return;
            }
            String old = service.folder;
            service.setFolder(uri.toString());
            if (!old.isEmpty() && !old.equals(service.folder)) release(Uri.parse(old));
            start();
        } catch (SecurityException e) { toast("请授予目录的读写权限"); }
    }
    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    private void computerHeading(Sharing s) {
        LinearLayout title = row(page, true, 16);
        grow(text(title, "我的电脑", 18, INK, true));
        if (s.refreshing) text(title, "刷新中…", 13, MUTED, false);
        ImageButton scan = new ImageButton(this);
        scan.setImageResource(android.R.drawable.ic_popup_sync);
        scan.setColorFilter(s.refreshing ? MUTED : INK);
        scan.setBackgroundResource(android.R.drawable.list_selector_background);
        scan.setContentDescription("刷新电脑列表并搜索附近的电脑");
        scan.setTooltipText("刷新电脑列表");
        scan.setEnabled(!s.refreshing);
        scan.setOnClickListener(v -> s.scanNow());
        title.addView(scan, dp(48), dp(48));
        if (s.refreshing) {
            RotateAnimation rotate = new RotateAnimation(0, 360, Animation.RELATIVE_TO_SELF, 0.5f,
                Animation.RELATIVE_TO_SELF, 0.5f);
            rotate.setDuration(900);
            rotate.setInterpolator(new LinearInterpolator());
            rotate.setRepeatCount(Animation.INFINITE);
            scan.startAnimation(rotate);
        }
    }

    private void render() {
        Sharing s = service;
        page.removeAllViews();
        LinearLayout heading = row(page, true, 0);
        grow(text(heading, "近传", 30, INK, true));
        text(heading, s.sharing ? "●  正在共享" : "○  未共享", 13, s.sharing ? 0xff15845a : MUTED, false);
        text(page, Build.MODEL + "   /   Android " + Build.VERSION.RELEASE, 14, MUTED, false);
        LinearLayout share = panel();
        boolean empty = s.folder.isEmpty();
        panelHeader(share, "文件夹", empty ? "未选择文件夹" : DocumentsContract.getTreeDocumentId(Uri.parse(s.folder)),
            "共享期间，已配对的电脑可在「文件」中查看、写入和删除此目录及子目录中的各类文件。\n\n同时共享相册时，近传会复用此目录的读写权限，无需重复授权。");
        ViewGroup actions = cardActions(share);
        button(actions, empty ? "选择文件夹" : "更换目录", empty && !s.album, () -> pick(SHARE_FOLDER));
        if (!empty) {
            button(actions, "取消授权", false, () -> {
                String old = s.folder;
                s.setFolder("");
                if (!s.album) s.pause();
                else if (s.sharing) start();
                release(Uri.parse(old));
                render();
            });
        }
        LinearLayout gallery = panel();
        String albumDetails = "开启后，已配对的电脑可以浏览、下载和导入照片与视频。";
        if (Build.VERSION.SDK_INT >= 29)
            albumDetails += "\n\n通过近传导入的照片和视频可直接在电脑上删除。要删除其他照片或视频，请点「相册授权」，选择原件所在的目录（如 DCIM/Camera）。"
                + "\n\n授权后，删除该目录及子目录中的相册原件只需在已配对的电脑上确认。授权不会将目录添加到「文件」。已共享的文件夹无需重复授权。";
        panelHeader(gallery, "相册", s.album ? (Gallery.limited(this) ? "已授权部分照片或视频" :
            "已授权照片和视频") : "未开启相册共享", albumDetails);
        ViewGroup controls = cardActions(gallery);
        if (!s.album) button(controls, "共享相册", true, this::chooseAlbum);
        else {
            button(controls, "关闭相册", false, () -> {
                s.setAlbum(false);
                if (s.sharing) start();
            });
            if (Build.VERSION.SDK_INT >= 29)
                button(controls, "相册授权", false, () -> pick(DELETE_FOLDER));
            if (Gallery.limited(this)) button(controls, "重新选择", false, this::chooseAlbum);
        }
        if (Build.VERSION.SDK_INT >= 29) {
            for (Uri root : Gallery.writableTrees(getContentResolver())) {
                boolean shared = root.toString().equals(s.folder);
                if (shared && !s.album) continue;
                LinearLayout grant = row(gallery, true, 5);
                grant.setPadding(0, 0, dp(12), 0);
                grow(text(grant, DocumentsContract.getTreeDocumentId(root), 13, INK, false));
                if (shared) text(grant, "共享文件夹", 13, MUTED, false);
                else button(grant, "撤销", false, () -> { release(root); render(); });
            }
        }
        if (!empty || s.album) {
            LinearLayout bar = row(page, true, 16);
            button(bar, s.sharing ? "停止共享" : "开始共享", !s.sharing, () -> {
                if (s.sharing) s.pause(); else start();
            });
            grow(bar.getChildAt(0));
        }
        for (Sharing.Computer c : s.devices.values()) {
            if (c.code.isEmpty()) continue;
            LinearLayout code = panel();
            text(code, "正在连接 " + c.name, 15, INK, true);
            TextView digits = text(code, c.code, 36, INK, true); digits.setLetterSpacing(0.16f);
            text(code, "请在电脑上点击「添加设备」，两分钟内输入验证码。仅向你信任的电脑提供。", 14, MUTED, false);
            button(row(code, true, 10), "取消配对", false, () -> { s.disconnect(c); render(); });
        }
        computerHeading(s);
        for (boolean paired : new boolean[]{true, false}) {
            int count = 0;
            for (Sharing.Computer c : s.devices.values()) {
                if (c.saved() != paired) continue;
                if (++count == 1 && !paired) text(row(page, false, 12), "附近的电脑", 16, INK, true);
                LinearLayout item = row(page, true, 0);
                item.setPadding(0, dp(8), 0, dp(8));
                TextView icon = text(item, "PC", 14, INK, true);
                icon.setGravity(Gravity.CENTER); icon.setBackground(rounded(LIGHT, 13));
                icon.setLayoutParams(new LinearLayout.LayoutParams(dp(46), dp(46)));
                LinearLayout labels = row(item, false, 0); grow(labels);
                labels.setPadding(dp(14), 0, dp(8), 0);
                text(labels, c.name, 16, INK, true);
                text(labels, c.status(), 13, c.online ? 0xff15845a : MUTED, false);
                if (!paired) text(labels, c.error.isEmpty() ? c.ip : c.error, 12, MUTED, false);
                text(item, paired ? "详情  ›" : "连接  ›", 14, INK, false);
                item.setBackgroundResource(android.R.drawable.list_selector_background);
                item.setOnClickListener(v -> {
                    if (paired) details(c);
                    else if (empty && !s.album) toast("请先选择文件夹或共享相册");
                    else if (!s.sharing) toast("请先开始共享");
                    else s.connect(c);
                });
            }
            if (!paired && count == 0 && s.devices.isEmpty() && !s.refreshing) {
                text(page, s.searching ? "正在查找附近的电脑…" : "暂未发现附近的电脑", 15, INK, true);
                text(page, "让手机和电脑连接同一局域网，并打开 Windows 版近传。", 14, MUTED, false);
            }
        }
    }
    private void details(Sharing.Computer c) {
        new AlertDialog.Builder(this).setTitle(c.name)
            .setMessage("Windows  ·  " + c.status() +
                    (c.ip.isEmpty() ? "" : "\n" + (c.seen == 0 && !c.online ? "上次地址  " : "") + c.ip) +
                    "\n\n设备指纹\n" + c.pin)
            .setPositiveButton("关闭", null)
            .setNegativeButton("删除设备", (d, w) -> new AlertDialog.Builder(this)
                .setTitle("删除这台电脑？").setMessage("将立即断开连接，之后需要重新配对。")
                .setNegativeButton("取消", null).setPositiveButton("删除", (a,b) -> service.forget(c)).show())
            .show();
    }
}
