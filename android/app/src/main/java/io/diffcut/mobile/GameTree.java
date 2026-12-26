package io.diffcut.mobile;

import android.content.ContentResolver;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import java.io.*;
import java.util.*;

/** Only resolves children returned by the user-selected DocumentsProvider. */
final class GameTree {
    private final ContentResolver resolver;
    private final Uri tree;
    private final Map<String,Map<String,Entry>> index = new HashMap<>();
    private String root;
    private final String folder;
    final boolean delta;
    final String title, engine;

    static final class Entry {
        final String id;
        final boolean folder;
        final long size;
        Entry(Cursor c) {
            id = c.getString(0);
            folder = Document.MIME_TYPE_DIR.equals(c.getString(2));
            size = c.isNull(3) ? -1 : c.getLong(3);
        }
    }

    GameTree(Context context, Uri uri) throws IOException {
        resolver = context.getContentResolver();
        tree = uri;
        if (!"content".equals(tree.getScheme()) || !DocumentsContract.isTreeUri(tree))
            throw new IOException("请使用系统文件夹选择器授权");
        folder = root = DocumentsContract.isDocumentUri(context,tree)
            ? DocumentsContract.getDocumentId(tree) : DocumentsContract.getTreeDocumentId(tree);
        try (Cursor c = resolver.query(document(root),new String[]{Document.COLUMN_DISPLAY_NAME},null,null,null)) {
            if (c == null || !c.moveToFirst()) throw new IOException("无法访问文件夹，请重新授权");
            title = c.getString(0);
        }
        String type = detect();
        if (type == null) {
            Entry www = child(root,"www");
            if (www != null && www.folder) { root = www.id; type = detect(); }
        }
        if (type == null) throw new IOException("未识别 MV / MZ，请选择含 index.html、js 和 data 的目录或其 www 上一级");
        delta = exists("js/cgt-index.json");
        if (!delta && exists("js/cgt-delta.js")) throw new IOException("差分索引缺失");
        engine = type;
    }
    boolean shared() throws IOException {
        return child(folder,".diffcut-nw")!=null || child(folder,".diffcut-nw.json")!=null || child(folder,".diffcut-loader")!=null;
    }
    private String detect() throws IOException {
        if (!exists("index.html") || !exists("data/System.json")) return null;
        if (exists("js/rmmz_core.js")) return "MZ";
        return exists("js/rpg_core.js") ? "MV" : null;
    }
    LinkedSaves linkedSaves(java.util.function.Consumer<String> notice) {
        if(!"com.android.externalstorage.documents".equals(tree.getAuthority())) return null;
        String base=DocumentsContract.getTreeDocumentId(tree);
        Uri grant=DocumentsContract.buildTreeDocumentUri(tree.getAuthority(),base);
        for(android.content.UriPermission p:resolver.getPersistedUriPermissions())
            if(grant.equals(p.getUri()) && p.isWritePermission() && p.isReadPermission())
                return new LinkedSaves(resolver,tree,root,"MV".equals(engine),notice);
        return null;
    }
    private Uri document(String id) { return DocumentsContract.buildDocumentUriUsingTree(tree,id); }
    private synchronized Entry child(String parent,String name) throws IOException {
        Map<String,Entry> children = index.get(parent);
        if (children == null) {
            children = new HashMap<>();
            Uri list = DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
            String[] cols={Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE,Document.COLUMN_SIZE};
            try (Cursor c = resolver.query(list,cols,null,null,null)) {
                if (c == null) throw new IOException("目录读取失败");
                while(c.moveToNext()) {
                    String key=c.getString(1);
                    if(key!=null) children.put(key,new Entry(c));
                }
            }
            index.put(parent, children);
        }
        Entry hit=children.get(name);
        if(hit!=null) return hit;
        for (Map.Entry<String,Entry> e : children.entrySet()) {
            if (name.equalsIgnoreCase(e.getKey())) {
                if(hit!=null) return null;
                hit=e.getValue();
            }
        }
        return hit;
    }
    private Entry find(String path) throws IOException {
        if(path==null || path.length()>4096 || path.indexOf('\\')>=0 || path.indexOf(0)>=0) throw new FileNotFoundException();
        String current=root;
        String[] parts=path.split("/",-1);
        if(parts.length>48) throw new FileNotFoundException();
        for(int i=0;i<parts.length;i++) {
            String s=parts[i];
            if(s.isEmpty() || s.equals(".") || s.equals("..")) throw new FileNotFoundException();
            Entry e=child(current,s);
            if(e==null || e.folder!=(i<parts.length-1)) throw new FileNotFoundException(path);
            if(!e.folder) return e;
            current=e.id;
        }
        throw new FileNotFoundException();
    }
    boolean exists(String path) throws IOException {
        try { find(path); return true; } catch(FileNotFoundException ignored) { return false; }
    }
    // Only this named sidecar is visible outside www, never a generic parent path.
    private Entry resource(String path) throws IOException {
        if (!path.equals("__diffcut/translation.json")) return find(path);
        Entry dict=child(folder,"diffcut-translation.json");
        if(dict==null || dict.folder || dict.size<0 || dict.size>32*1024*1024 || child(folder,"diffcut-translation.off")!=null)
            throw new FileNotFoundException();
        return dict;
    }
    Uri videoUri(String path) throws IOException {
        return document(find(path).id);
    }
    long size(String path) throws IOException { return resource(path).size; }
    static final class SizeStats {
        final long bytes,files;
        SizeStats(long bytes,long files) { this.bytes=bytes; this.files=files; }
    }
    /** Sum the whole game folder (original plus any generated files) without reading file bodies. */
    SizeStats sizeStats() throws IOException {
        long bytes=0,files=0;
        ArrayDeque<String> pending=new ArrayDeque<>();
        pending.add(folder);
        String[] cols={Document.COLUMN_DOCUMENT_ID,Document.COLUMN_MIME_TYPE,Document.COLUMN_SIZE};
        while(!pending.isEmpty()) {
            String parent=pending.removeFirst();
            Uri list=DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
            try (Cursor c=resolver.query(list,cols,null,null,null)) {
                if(c==null) throw new IOException("目录读取失败");
                while(c.moveToNext()) {
                    if(Document.MIME_TYPE_DIR.equals(c.getString(1))) pending.addLast(c.getString(0));
                    else {
                        files++;
                        if(!c.isNull(2) && c.getLong(2)>0) bytes+=c.getLong(2);
                    }
                }
            }
        }
        return new SizeStats(bytes,files);
    }
    InputStream open(String path) throws IOException {
        InputStream in=resolver.openInputStream(document(resource(path).id));
        if(in==null) throw new FileNotFoundException(path);
        return in;
    }
}
