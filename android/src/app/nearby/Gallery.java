package app.nearby;

import android.Manifest.permission;
import android.content.*;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.net.Uri;
import android.os.Build;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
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
    private final Map<String, Media> visible = new HashMap<>();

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
        long size, time, duration, modified;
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
                    m.modified = c.getLong(3);
                    m.time = c.getLong(5) > 0 ? c.getLong(5) : m.modified * 1000;
                    m.album = c.isNull(4) ? "其他" : c.getString(4);
                    m.duration = video ? c.getLong(6) : 0;
                    visible.put(m.key, m);
                    result.add(m);
                }
            }
        }
        return result;
    }

    private Uri resolve(String key) throws IOException {
        boolean video = key.startsWith("v");
        if (!visible.containsKey(key) || !allowed(context, video)) throw new IOException("请刷新相册");
        return ContentUris.withAppendedId(collection(video), Long.parseLong(key.substring(1)));
    }
    InputStream read(String key) throws IOException {
        return resolver.openInputStream(resolve(key));
    }

    static boolean localTree(Uri uri) {
        return "com.android.externalstorage.documents".equals(uri.getAuthority()) &&
            DocumentsContract.isTreeUri(uri);
    }

    static Set<Uri> writableTrees(ContentResolver resolver) {
        Set<Uri> result = new LinkedHashSet<>();
        for (UriPermission grant : resolver.getPersistedUriPermissions()) {
            if (grant.isReadPermission() && grant.isWritePermission() && localTree(grant.getUri()))
                result.add(grant.getUri());
        }
        return result;
    }

    void delete(List<String> keys) throws IOException {
        // Resolve the entire batch before making any changes. A mixed selection
        // with a missing grant must not delete the already writable items.
        Set<Uri> trees = writableTrees(resolver);
        Map<String, Uri> targets = new LinkedHashMap<>();
        Set<String> missing = new LinkedHashSet<>();
        for (String key : new LinkedHashSet<>(keys)) {
            Uri media = resolve(key);
            Uri target = deletionTarget(media, visible.get(key), trees, missing);
            if (target != null) targets.put(key, target);
        }
        if (!missing.isEmpty()) {
            throw new IOException("请在手机「近传 → 相册 → 相册授权」中选择 " +
                String.join("、", missing) + " 或其上级目录，再在电脑重试");
        }
        for (Map.Entry<String, Uri> entry : targets.entrySet()) {
            Uri uri = entry.getValue();
            boolean deleted = localTree(uri) ? DocumentsContract.deleteDocument(resolver, uri) :
                resolver.delete(uri, null, null) == 1;
            if (!deleted) throw new IOException("无法删除，请刷新相册");
            visible.remove(entry.getKey());
        }
    }

    private Uri deletionTarget(Uri media, Media item, Set<Uri> trees, Set<String> missing) throws IOException {
        boolean scoped = Build.VERSION.SDK_INT >= 29;
        String[] columns = scoped ?
            new String[]{"_display_name", "_size", "date_modified", "owner_package_name", "relative_path", "volume_name"} :
            new String[]{"_display_name", "_size", "date_modified"};
        String path, volume;
        try (Cursor c = resolver.query(media, columns, null, null, null)) {
            if (c == null || !c.moveToFirst() || !item.name.equals(c.getString(0)) ||
                item.size != c.getLong(1) || item.modified != c.getLong(2))
                throw new IOException("项目已变化，请刷新相册");
            if (!scoped || context.getPackageName().equals(c.getString(3))) return media;
            path = c.getString(4);
            volume = c.getString(5);
        }
        // Let Android match the exact media URI to a persisted tree. Never
        // construct a filesystem path from a display name or a LAN message.
        Uri doc = null;
        if (!trees.isEmpty()) {
            try { doc = MediaStore.getDocumentUri(context, media); }
            catch (SecurityException | IllegalArgumentException ignored) { }
        }
        if (doc == null || !localTree(doc) || !trees.contains(DocumentsContract.buildTreeDocumentUri(
                doc.getAuthority(), DocumentsContract.getTreeDocumentId(doc)))) {
            doc = findGrantedDocument(media, trees, volume, path, item.name);
            if (doc == null) {
                missing.add(path == null || path.isEmpty() ? item.album : path);
                return null;
            }
        }
        String[] fields = {Document.COLUMN_DISPLAY_NAME, Document.COLUMN_SIZE, Document.COLUMN_MIME_TYPE};
        try (Cursor c = resolver.query(doc, fields, null, null, null)) {
            if (c == null || !c.moveToFirst() || !item.name.equals(c.getString(0)) ||
                item.size != c.getLong(1) || Document.MIME_TYPE_DIR.equals(c.getString(2)))
                throw new IOException("原文件已变化，请刷新相册");
        }
        return doc;
    }

    // Some providers return a plain document URI or use different casing for
    // the same folder. A matching prefix alone never authorizes deletion.
    private Uri findGrantedDocument(Uri media, Set<Uri> trees, String volume, String path, String name)
            throws IOException {
        if (volume == null || path == null || !path.endsWith("/")) return null;
        String storage = "external_primary".equals(volume) ? "primary" : volume;
        for (Uri root : trees) {
            String id = DocumentsContract.getTreeDocumentId(root);
            int colon = id.indexOf(':');
            if (colon < 0 || !storage.equalsIgnoreCase(id.substring(0, colon))) continue;
            String prefix = id.substring(colon + 1);
            if (!prefix.isEmpty() && !prefix.endsWith("/")) prefix += "/";
            if (!path.regionMatches(true, 0, prefix, 0, prefix.length())) continue;
            Uri doc;
            try {
                doc = new Tree(resolver, root.toString()).findMediaDocument(path.substring(prefix.length()), name);
            } catch (FileNotFoundException e) { continue; }
            try (android.os.ParcelFileDescriptor source = resolver.openFileDescriptor(media, "r");
                 android.os.ParcelFileDescriptor target = resolver.openFileDescriptor(doc, "r")) {
                if (source == null || target == null) continue;
                android.system.StructStat a = android.system.Os.fstat(source.getFileDescriptor());
                android.system.StructStat b = android.system.Os.fstat(target.getFileDescriptor());
                if (a.st_dev == b.st_dev && a.st_ino == b.st_ino) return doc;
            } catch (android.system.ErrnoException e) { throw new IOException("无法核对相册原件", e); }
        }
        return null;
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
