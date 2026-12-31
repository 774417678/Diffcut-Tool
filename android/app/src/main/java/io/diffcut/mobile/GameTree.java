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
    boolean dcp;
    final boolean nw;
    private DcpPack dcpPack;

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
        String prefix = "";
        if (type == null) {
            for (String candidate : new String[]{"www","package.nw","package.nw/www"}) {
                Entry dir = navigate(folder,candidate);
                if (dir == null || !dir.folder) continue;
                String previous = root;
                root = dir.id;
                type = detect();
                if (type != null) { prefix = candidate + "/"; break; }
                root = previous;
            }
        }
        if (type == null) {
            if (hasDcpPack()) throw new IOException("检测到 NW.js DCP 加密游戏包，但找不到可识别的游戏入口");
            throw new IOException("未识别 MV / MZ，请选择含 index.html、js 和 data 的目录或其 www / package.nw 上一级");
        }
        delta = !dcp && exists("js/cgt-index.json");
        if (!delta && !dcp && exists("js/cgt-delta.js")) throw new IOException("差分索引缺失");
        engine = type;
        rootPrefix = root.equals(folder) ? "" : prefix;
        nw = rootPrefix.startsWith("package.nw/") || "package.nw".equalsIgnoreCase(title);
    }
    private Entry navigate(String base,String path) throws IOException {
        String current=base;
        Entry last=null;
        for(String name:path.split("/")) {
            Entry e=child(current,name);
            if(e==null || !e.folder) return null;
            current=e.id; last=e;
        }
        return last;
    }
    private boolean hasDcpPack() throws IOException {
        Entry pack=child(folder,"package.nw");
        if(pack==null || !pack.folder) return false;
        Entry js=navigate(pack.id,"js");
        Entry bin=js==null?null:child(js.id,"DCP_AssetProtection.bin");
        Entry dcp=child(folder,"game.dcp");
        return (bin!=null && !bin.folder) || (dcp!=null && !dcp.folder);
    }
    /** Return a user-visible reason when the explicitly selected overlay cannot be applied. */
    String mountExe(String name) {
        if(name==null || name.isEmpty()) return null;
        archive=null; overlayDir=null;
        File temp=null;
        try {
            if(name.indexOf('/')>=0 || name.indexOf('\\')>=0 || !name.toLowerCase(Locale.ROOT).endsWith(".exe"))
                return "启动 EXE 文件名无效。";
            Entry exe=child(folder,name);
            if(exe==null || exe.folder) return "找不到所选 EXE：「"+name+"」。";
            File cache=new File(context.getCacheDir(),"evb-v2");
            if(!cache.mkdirs() && !cache.isDirectory()) throw new IOException("无法创建缓存目录");
            temp=File.createTempFile("source-",".tmp",cache);
            String digest;
            try(InputStream in=resolver.openInputStream(document(exe.id))) {
                if(in==null) throw new IOException("无法打开 EXE");
                digest=ExeCache.copyDigest(in,temp);
            }
            File dir=new File(cache,digest), cached=new File(dir,"archive.bin");
            if(!cached.isFile() || cached.length()!=temp.length()) {
                if(EvbArchive.open(temp)==null) return "所选 EXE 不含可用的 EnigmaVB 资源：「"+name+"」。";
                if(!dir.mkdirs() && !dir.isDirectory()) throw new IOException("无法创建资源缓存目录");
                if(!temp.renameTo(cached)) throw new IOException("无法缓存 EXE");
            }
            EvbArchive parsed=EvbArchive.open(cached);
            if(parsed==null) throw new IOException("缓存中的 EnigmaVB 资源无效");
            boolean relevant=false;
            for(String path:parsed.files().keySet()) {
                if(path.startsWith(rootPrefix) && path.length()>rootPrefix.length()
                    && !path.startsWith(rootPrefix+"__diffcut/")) { relevant=true; break; }
            }
            if(!relevant) return "所选 EXE 没有可覆盖当前游戏目录的资源：「"+name+"」。";
            archive=parsed; overlayDir=dir;
            EvbArchive.Node entry=overlayNode("index.html");
            if(entry!=null) overlayFile(entry);
            return null;
        } catch(Exception e) {
            android.util.Log.w("Diffcut","EXE overlay unavailable",e);
            archive=null; overlayDir=null;
            return "无法挂载所选 EXE：「"+name+"」。请检查文件完整性和可用空间。";
        } finally {
            if(temp!=null) temp.delete();
        }
    }
    private EvbArchive.Node overlayNode(String path) {
        EvbArchive current=archive;
        if(current==null || path==null || path.regionMatches(true,0,"__diffcut/",0,10)) return null;
        return current.files().get((rootPrefix+path).toLowerCase(Locale.ROOT));
    }
    private File overlayFile(EvbArchive.Node node) throws IOException {
        File dir=overlayDir;
        if(dir==null) throw new IOException("EXE archive unavailable");
        File target=new File(dir,ExeCache.resourceKey(node.path)+".bin");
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
    private boolean diskExists(String path) throws IOException {
        try { find(path); return true; } catch(FileNotFoundException ignored) { return false; }
    }
    private String detect() throws IOException {
        if (!diskExists("index.html")) return null;
        String type=null;
        if (diskExists("data/System.json")) type=diskExists("js/rmmz_core.js")?"MZ":diskExists("js/rpg_core.js")?"MV":null;
        if (type==null && hasDcpPack()) {
            type=diskExists("js/rmmz_core.js")?"MZ":diskExists("js/rpg_core.js")?"MV":null;
            if (type!=null) dcp=true;
        }
        return type;
    }
    LinkedSaves linkedSaves(java.util.function.Consumer<String> notice) {
        if(!"com.android.externalstorage.documents".equals(tree.getAuthority())) return null;
        String base=DocumentsContract.getTreeDocumentId(tree);
        Uri grant=DocumentsContract.buildTreeDocumentUri(tree.getAuthority(),base);
        for(android.content.UriPermission p:resolver.getPersistedUriPermissions())
            if(grant.equals(p.getUri()) && p.isWritePermission() && p.isReadPermission())
                return new LinkedSaves(resolver,tree,folder,"MV".equals(engine),notice);
        return null;
    }
    private Uri document(String id) { return DocumentsContract.buildDocumentUriUsingTree(tree,id); }
    Uri treeUri() { return tree; }
    String folderId() { return folder; }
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
        try { find(path); return true; } catch(FileNotFoundException ignored) { }
        return dcp && dcpPack().contains(path);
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
        EvbArchive.Node node=overlayNode(path);
        return node==null?document(find(path).id):Uri.fromFile(overlayFile(node));
    }
    long size(String path) throws IOException {
        EvbArchive.Node node=overlayNode(path);
        if(node!=null) return node.originalSize;
        try { return resource(path).size; }
        catch(FileNotFoundException e) {
            DcpPack.Entry entry=dcp?dcpPack().entry(path):null;
            if(entry!=null) return entry.size-28;
            throw e;
        }
    }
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
        EvbArchive.Node node=overlayNode(path);
        if(node!=null) return new FileInputStream(overlayFile(node));
        try {
            InputStream in=resolver.openInputStream(document(resource(path).id));
            if(in==null) throw new FileNotFoundException(path);
            return in;
        } catch(FileNotFoundException e) {
            if(dcp) {
                byte[] data=dcpPack().read(path);
                return new ByteArrayInputStream(data);
            }
            throw e;
        }
    }
    /** Return a user-facing reason when the desktop-generated key file is missing or invalid. */
    String dcpKeyProblem() {
        if(!dcp) return null;
        try {
            Entry keyDoc=child(folder,"dcp-key.txt");
            if(keyDoc==null || keyDoc.folder) return "缺少 dcp-key.txt";
            if(keyDoc.size>4096) return "dcp-key.txt 过大";
            DcpKeyStore.resolve(new String(readAll(keyDoc),java.nio.charset.StandardCharsets.UTF_8));
            return null;
        } catch(Exception e) {
            return e.getMessage()==null?"无法读取 dcp-key.txt":e.getMessage();
        }
    }
    private byte[] readAll(Entry entry) throws IOException {
        try(InputStream in=resolver.openInputStream(document(entry.id))) {
            if(in==null) throw new IOException("无法读取 DCP 资源");
            ByteArrayOutputStream out=new ByteArrayOutputStream();
            byte[] buf=new byte[65536]; int n;
            while((n=in.read(buf))>0) out.write(buf,0,n);
            return out.toByteArray();
        }
    }
    private synchronized DcpPack dcpPack() throws IOException {
        if(dcpPack!=null) return dcpPack;
        if(!dcp) throw new FileNotFoundException("DCP");
        Entry packDoc=child(folder,"game.dcp"), packageDoc=child(folder,"package.nw");
        if(packDoc==null || packageDoc==null) throw new IOException("找不到 DCP 游戏数据");
        Entry jsDoc=navigate(packageDoc.id,"js");
        Entry binDoc=jsDoc==null?null:child(jsDoc.id,"DCP_AssetProtection.bin");
        if(binDoc==null) throw new IOException("找不到 DCP_AssetProtection.bin");
        Entry keyDoc=child(folder,"dcp-key.txt");
        if(keyDoc==null || keyDoc.folder) throw new IOException("缺少 DCP 解密密钥：请在桌面端运行解密工具，将 dcp-key.txt 放入游戏目录");
        String keyText=new String(readAll(keyDoc),java.nio.charset.StandardCharsets.UTF_8);
        try {
            byte[] key=DcpKeyStore.resolve(keyText);
            File dir=new File(context.getCacheDir(),"dcp");
            if(!dir.isDirectory() && !dir.mkdirs()) throw new IOException("无法创建解密缓存目录");
            File cache=new File(dir,"pack-"+Integer.toHexString(tree.toString().hashCode())+".dcp");
            File temp=File.createTempFile("pack-", ".tmp",dir);
            try(InputStream in=resolver.openInputStream(document(packDoc.id)); OutputStream out=new FileOutputStream(temp)) {
                if(in==null) throw new IOException("无法打开 game.dcp");
                byte[] buf=new byte[1024*1024]; int n;
                while((n=in.read(buf))>0) out.write(buf,0,n);
            } catch(IOException e) { temp.delete(); throw e; }
            if(cache.exists() && !cache.delete()) { temp.delete(); throw new IOException("无法替换解密缓存"); }
            if(!temp.renameTo(cache)) { temp.delete(); throw new IOException("无法写入解密缓存"); }
            dcpPack=new DcpPack(new FileInputStream(cache).getChannel(),key);
            return dcpPack;
        } catch(IOException e) { throw e; }
          catch(Exception e) { throw new IOException("无法读取 DCP 资源包："+e.getMessage(),e); }
    }
}
