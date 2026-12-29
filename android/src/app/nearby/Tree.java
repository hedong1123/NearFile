package app.nearby;

import android.content.*;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.webkit.MimeTypeMap;
import java.io.*;
import java.util.*;

/** Resolve every path component through the granted tree, never accept a document ID from the LAN. */
final class Tree implements Link.Storage {
    private final ContentResolver resolver;
    private final Uri root;
    Tree(ContentResolver resolver, String uri) {
        this.resolver = resolver;
        root = Uri.parse(uri);
    }
    private static final String[] COLUMNS = {
        Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE,
        Document.COLUMN_SIZE, Document.COLUMN_LAST_MODIFIED
    };
    private static void validate(String name) throws IOException {
        if (name.isEmpty() || name.equals(".") || name.equals("..") ||
            name.indexOf('/') >= 0 || name.indexOf(0) >= 0) throw new IOException("无效的文件名");
    }
    private Uri doc(String id) { return DocumentsContract.buildDocumentUriUsingTree(root, id); }
    private Cursor children(String id) throws IOException {
        Cursor c = resolver.query(DocumentsContract.buildChildDocumentsUriUsingTree(root, id),
                                  COLUMNS, null, null, null);
        if (c == null) throw new IOException("无法查看目录");
        return c;
    }
    private String resolve(String path) throws IOException {
        String id = DocumentsContract.getTreeDocumentId(root);
        if (path.isEmpty()) return id;
        for (String name : path.split("/", -1)) {
            validate(name);
            try (Cursor c = children(id)) {
                String found = null;
                while (c.moveToNext()) {
                    if (name.equals(c.getString(1))) {
                        if (found != null) throw new IOException("目录中有同名项目");
                        found = c.getString(0);
                    }
                }
                if (found == null) throw new FileNotFoundException(name);
                id = found;
            }
        }
        return id;
    }
    public List<Link.Entry> list(String path) throws IOException {
        List<Link.Entry> files = new ArrayList<>();
        try (Cursor c = children(resolve(path))) {
            while (c.moveToNext()) files.add(new Link.Entry(c.getString(1),
                Document.MIME_TYPE_DIR.equals(c.getString(2)), c.getLong(3), c.getLong(4)));
        }
        return files;
    }
    public InputStream read(String path) throws IOException {
        return resolver.openInputStream(doc(resolve(path)));
    }

    Uri findMediaDocument(String relativePath, String name) throws IOException {
        validate(name);
        return doc(resolve(relativePath + name));
    }

    public void delete(String path, boolean directory, long size, long modified) throws IOException {
        if (path.isEmpty()) throw new IOException("不能删除共享目录");
        String id = resolve(path);
        if (id.equals(DocumentsContract.getTreeDocumentId(root))) throw new IOException("不能删除共享目录");
        Uri uri = doc(id);
        try (Cursor c = resolver.query(uri, COLUMNS, null, null, null)) {
            if (c == null || !c.moveToFirst() || !id.equals(c.getString(0)) ||
                !path.substring(path.lastIndexOf('/') + 1).equals(c.getString(1)) ||
                directory != Document.MIME_TYPE_DIR.equals(c.getString(2)) ||
                size != c.getLong(3) || modified != c.getLong(4))
                throw new IOException("项目已变化，请刷新后重试");
        }
        if (!DocumentsContract.deleteDocument(resolver, uri)) throw new IOException("文件提供方拒绝删除");
    }

    private Uri create(String parent, String name, String mime) throws IOException {
        validate(name);
        Uri uri = DocumentsContract.createDocument(resolver, doc(resolve(parent)), mime, name);
        if (uri == null) throw new IOException("不能创建 " + name);
        return uri;
    }
    private String displayName(Uri uri) throws IOException {
        try (Cursor c = resolver.query(uri, new String[]{Document.COLUMN_DISPLAY_NAME}, null, null, null)) {
            if (c == null || !c.moveToFirst()) throw new IOException("无法获取文件名");
            return c.getString(0);
        }
    }
    public String mkdir(String parent, String name) throws IOException {
        return displayName(create(parent, name, Document.MIME_TYPE_DIR));
    }
    public String write(String parent, String name, InputStream source, long length) throws Exception {
        String ext = name.substring(name.lastIndexOf('.') + 1).toLowerCase(Locale.ROOT);
        String mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
        Uri uri = create(parent, name, mime == null ? "application/octet-stream" : mime);
        try {
            try (OutputStream dest = Objects.requireNonNull(resolver.openOutputStream(uri, "w"))) {
                Link.copy(source, dest, length);
            }
            return displayName(uri);
        } catch (Exception failure) {
            try { DocumentsContract.deleteDocument(resolver, uri); } catch (Exception ignored) {}
            throw failure;
        }
    }
}
