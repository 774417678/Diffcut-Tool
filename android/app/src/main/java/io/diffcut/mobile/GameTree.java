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
    private final Context context;
    private final ContentResolver resolver;
    private final Uri tree;
    private final Map<String,Map<String,Entry>> index = new HashMap<>();
    private String root;
    private final String folder;
    private final String rootPrefix;
    private EvbArchive archive;
    private File overlayDir;
    private final Object overlayLock=new Object();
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
        this.context = context;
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
        rootPrefix = root.equals(folder) ? "" : "www/";
    }
    /** Overlay files embedded in a selected Enigma Virtual Box EXE on top of loose game files. */
    void mountExe(String name) {
        if(name==null || name.isEmpty() || name.indexOf('/')>=0 || name.indexOf('\\')>=0
            || !name.toLowerCase(Locale.ROOT).endsWith(".exe")) return;
        try {
            Entry exe=child(folder,name);
            if(exe==null || exe.folder || exe.size<=0) return;
            String key=Integer.toHexString((tree.toString()+"|"+folder+"|"+name+"|"+exe.size).hashCode());
            File dir=new File(context.getCacheDir(),"evb-"+key);
            if(!dir.isDirectory() && !dir.mkdirs()) return;
            File cached=new File(dir,"archive.bin");
            if(!cached.isFile() || cached.length()!=exe.size) {
                File temp=new File(dir,"archive.tmp");
                try(InputStream in=resolver.openInputStream(document(exe.id));
                    OutputStream out=new FileOutputStream(temp)) {
                    if(in==null) throw new IOException("无法打开 EXE");
                    byte[] buffer=new byte[65536];
                    for(int n;(n=in.read(buffer))!=-1;) out.write(buffer,0,n);
                }
                if(!temp.renameTo(cached)) { temp.delete(); return; }
            }
            EvbArchive parsed=EvbArchive.open(cached);
            if(parsed==null) return;
            archive=parsed;
            overlayDir=dir;
        } catch(Exception e) {
            android.util.Log.w("Diffcut","EXE overlay unavailable",e);
            archive=null;
            overlayDir=null;
        }
    }
    private EvbArchive.Node overlayNode(String path) {
        EvbArchive current=archive;
        if(current==null || path==null || path.startsWith("__diffcut/")) return null;
        return current.files().get((rootPrefix+path).toLowerCase(Locale.ROOT));
    }
    private File overlayFile(EvbArchive.Node node) throws IOException {
        File dir=overlayDir;
        if(dir==null) throw new IOException("EXE archive unavailable");
        File target=new File(dir,Integer.toHexString((node.path+"|"+node.originalSize).hashCode())+".bin");
        if(target.isFile() && target.length()==node.originalSize) return target;
        synchronized(overlayLock) {
            if(target.isFile() && target.length()==node.originalSize) return target;
            EvbArchive current=archive;
            if(current==null) throw new IOException("EXE archive unavailable");
            File temp=new File(dir,"extract-"+UUID.randomUUID()+".tmp");
            try {
                current.extract(node,temp);
                if(!temp.renameTo(target)) throw new IOException("无法缓存 EXE 文件");
            } finally {
                if(temp.exists()) temp.delete();
            }
        }
        return target;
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
    static List<String> findExeFiles(Context context,Uri folderUri) throws IOException {
        ContentResolver resolver=context.getContentResolver();
        String folder=DocumentsContract.isDocumentUri(context,folderUri)
            ? DocumentsContract.getDocumentId(folderUri) : DocumentsContract.getTreeDocumentId(folderUri);
        Uri list=DocumentsContract.buildChildDocumentsUriUsingTree(folderUri,folder);
        List<String> result=new ArrayList<>();
        String[] cols={Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE};
        try(Cursor c=resolver.query(list,cols,null,null,null)) {
            if(c==null) throw new IOException("目录读取失败");
            while(c.moveToNext()) {
                String name=c.getString(0), mime=c.getString(1);
                if(name==null || name.startsWith(".") || Document.MIME_TYPE_DIR.equals(mime)) continue;
                if(!name.toLowerCase(Locale.ROOT).endsWith(".exe")) continue;
                if(name.equalsIgnoreCase("notification_helper.exe")) continue;
                result.add(name);
            }
        }
        result.sort((a,b)->a.compareToIgnoreCase(b));
        return result;
    }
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
        if(overlayNode(path)!=null) return true;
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
    long size(String path) throws IOException {
        EvbArchive.Node node=overlayNode(path);
        return node!=null?node.originalSize:resource(path).size;
    }
    InputStream open(String path) throws IOException {
        EvbArchive.Node node=overlayNode(path);
        if(node!=null) return new FileInputStream(overlayFile(node));
        InputStream in=resolver.openInputStream(document(resource(path).id));
        if(in==null) throw new FileNotFoundException(path);
        return in;
    }
}
