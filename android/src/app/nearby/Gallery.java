package app.nearby;

import android.Manifest.permission;
import android.app.PendingIntent;
import android.app.RecoverableSecurityException;
import android.content.*;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.net.Uri;
import android.os.Build;
import android.provider.MediaStore;
import android.provider.MediaStore.MediaColumns;
import android.util.Size;
import android.webkit.MimeTypeMap;
import java.io.*;
import java.util.*;

/** One index per authenticated connection. Only indexed image and video IDs can be read. */
final class Gallery {
    private final Context context;
    private final ContentResolver resolver;
    private final Set<String> visible = new HashSet<>();

    Gallery(Context context) {
        this.context = context;
        resolver = context.getContentResolver();
    }

    static String[] permissions() {
        if (Build.VERSION.SDK_INT >= 34) return new String[]{permission.READ_MEDIA_IMAGES,
            permission.READ_MEDIA_VIDEO, permission.READ_MEDIA_VISUAL_USER_SELECTED};
        if (Build.VERSION.SDK_INT >= 33) return new String[]{permission.READ_MEDIA_IMAGES, permission.READ_MEDIA_VIDEO};
        if (Build.VERSION.SDK_INT >= 29) return new String[]{permission.READ_EXTERNAL_STORAGE};
        return new String[]{permission.READ_EXTERNAL_STORAGE, permission.WRITE_EXTERNAL_STORAGE};
    }

    static boolean allowed(Context c, boolean video) {
        if (Build.VERSION.SDK_INT < 33) return c.checkSelfPermission(permission.READ_EXTERNAL_STORAGE) == 0;
        return c.checkSelfPermission(video ? permission.READ_MEDIA_VIDEO : permission.READ_MEDIA_IMAGES) == 0 ||
            (Build.VERSION.SDK_INT >= 34 && c.checkSelfPermission(permission.READ_MEDIA_VISUAL_USER_SELECTED) == 0);
    }
    static boolean available(Context c) { return allowed(c, true) || allowed(c, false); }
    static boolean limited(Context c) {
        return Build.VERSION.SDK_INT >= 33 && (c.checkSelfPermission(permission.READ_MEDIA_IMAGES) != 0 ||
            c.checkSelfPermission(permission.READ_MEDIA_VIDEO) != 0);
    }

    static final class Media {
        String key, name, album;
        long size, time, duration;
    }

    private static Uri collection(boolean video) {
        return video ? MediaStore.Video.Media.EXTERNAL_CONTENT_URI : MediaStore.Images.Media.EXTERNAL_CONTENT_URI;
    }

    List<Media> list() throws IOException {
        visible.clear();
        List<Media> result = new ArrayList<>();
        if (!available(context)) throw new IOException("请在手机上重新授权相册");
        for (boolean video : new boolean[]{false, true}) {
            if (!allowed(context, video)) continue;
            String[] columns = { "_id", "_display_name", "_size", "date_modified",
                "bucket_display_name", "datetaken", video ? "duration" : "width" };
            try (Cursor c = resolver.query(collection(video), columns, null, null, null)) {
                if (c == null) throw new IOException("相册读取失败");
                while (c.moveToNext()) {
                    String name = c.getString(1);
                    if (name == null || name.isEmpty() || name.equals(".") || name.equals("..") ||
                        name.contains("/") || name.indexOf(0) >= 0) continue;
                    if (result.size() >= 200000) throw new IOException("相册超过 20 万项，请缩小授权范围");
                    Media m = new Media();
                    m.key = (video ? "v" : "i") + c.getLong(0);
                    m.name = name; m.size = c.getLong(2);
                    m.time = c.getLong(5) > 0 ? c.getLong(5) : c.getLong(3) * 1000;
                    m.album = c.isNull(4) ? "其他" : c.getString(4);
                    m.duration = video ? c.getLong(6) : 0;
                    visible.add(m.key);
                    result.add(m);
                }
            }
        }
        return result;
    }

    private Uri resolve(String key) throws IOException {
        boolean video = key.startsWith("v");
        if (!visible.contains(key) || !allowed(context, video)) throw new IOException("请刷新相册");
        return ContentUris.withAppendedId(collection(video), Long.parseLong(key.substring(1)));
    }
    InputStream read(String key) throws IOException {
        return resolver.openInputStream(resolve(key));
    }

    interface Confirm {
        void request(PendingIntent intent, int count) throws Exception;
    }

    void delete(List<String> keys, Confirm confirm) throws Exception {
        Set<Uri> targets = new LinkedHashSet<>();
        for (String key : keys) targets.add(resolve(key));
        if (Build.VERSION.SDK_INT >= 30) {
            // On Android 11+ the system performs the deletion before returning RESULT_OK.
            confirm.request(MediaStore.createDeleteRequest(resolver, targets), targets.size());
        } else {
            for (Uri uri : targets) {
                if (Build.VERSION.SDK_INT == 29) deleteOnQ(uri, confirm);
                else deleteOne(uri);
            }
        }
        visible.removeAll(keys);
    }

    private void deleteOnQ(Uri uri, Confirm confirm) throws Exception {
        try { deleteOne(uri); }
        catch (RecoverableSecurityException e) {
            confirm.request(e.getUserAction().getActionIntent(), 1);
            deleteOne(uri);
        }
    }

    private void deleteOne(Uri uri) throws IOException {
        if (resolver.delete(uri, null, null) != 1) throw new IOException("无法删除，请刷新相册");
    }

    byte[] preview(String key, boolean large) throws IOException {
        Uri uri = resolve(key);
        Bitmap bitmap;
        if (Build.VERSION.SDK_INT >= 29) {
            int side = large ? 1920 : 320;
            bitmap = resolver.loadThumbnail(uri, new Size(side, side), null);
        } else {
            long id = ContentUris.parseId(uri);
            bitmap = key.startsWith("v")
                ? MediaStore.Video.Thumbnails.getThumbnail(resolver, id, MediaStore.Video.Thumbnails.MINI_KIND, null)
                : MediaStore.Images.Thumbnails.getThumbnail(resolver, id, MediaStore.Images.Thumbnails.MINI_KIND, null);
        }
        if (bitmap == null) throw new IOException("无法读取预览");
        try {
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            if (!bitmap.compress(Bitmap.CompressFormat.JPEG, large ? 91 : 80, bytes))
                throw new IOException("预览生成失败");
            return bytes.toByteArray();
        } finally { bitmap.recycle(); }
    }

    String mime(String name) throws IOException {
        if (!available(context)) throw new IOException("请授权相册");
        if (Build.VERSION.SDK_INT < 29 && context.checkSelfPermission(permission.WRITE_EXTERNAL_STORAGE) != 0)
            throw new IOException("请授权写入媒体文件");
        if (name.contains("/") || name.contains("\\") || name.indexOf(0) >= 0 || name.lastIndexOf('.') < 1)
            throw new IOException("无效的文件名");
        String ext = name.substring(name.lastIndexOf('.') + 1).toLowerCase(Locale.ROOT);
        String type = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
        if (type == null || (!type.startsWith("image/") && !type.startsWith("video/")))
            throw new IOException("仅支持照片和视频");
        return type;
    }

    void insert(String name, String type, InputStream in, long length) throws IOException {
        ContentValues values = new ContentValues();
        values.put(MediaColumns.DISPLAY_NAME, name);
        values.put(MediaColumns.MIME_TYPE, type);
        if (Build.VERSION.SDK_INT >= 29) {
            values.put(MediaColumns.RELATIVE_PATH, "DCIM/近传/");
            values.put(MediaColumns.IS_PENDING, 1);
        }
        Uri item = resolver.insert(collection(type.startsWith("video/")), values);
        if (item == null) throw new IOException("无法创建媒体文件");
        boolean published = false;
        try {
            try (OutputStream out = Objects.requireNonNull(resolver.openOutputStream(item, "w"))) {
                Link.copy(in, out, length);
            }
            if (Build.VERSION.SDK_INT >= 29) {
                values.clear();
                values.put(MediaColumns.IS_PENDING, 0);
                if (resolver.update(item, values, null, null) != 1) throw new IOException("无法保存到系统相册");
            }
            published = true;
        } finally {
            if (!published) resolver.delete(item, null, null);
        }
    }
}
