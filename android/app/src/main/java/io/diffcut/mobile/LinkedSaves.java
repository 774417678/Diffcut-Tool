package io.diffcut.mobile;

import android.content.ContentResolver;
import android.database.Cursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.webkit.JavascriptInterface;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.function.Consumer;
import org.json.JSONObject;

/** A capability for this game's save directory only. No arbitrary paths or Node emulation. */
public final class LinkedSaves {
    private static final int LIMIT=4*1024*1024;
    private final ContentResolver cr;
    private final Uri tree;
    private final String root;
    private final boolean mv;
    private final Consumer<String> notice;
    private volatile boolean closed;
    // One short-lived directory snapshot for the engine's synchronous slot probes.
    // Save payload reads and all disk changes still resolve the actual documents.
    private static final long SNAPSHOT_MS=1500;
    private long snapshotUntil;
    private Map<String,Boolean> slots;
    private Uri indexDocument;
    private String globalIndex;
    private boolean globalCached;

    private void invalidate() {
        snapshotUntil=0;slots=null;indexDocument=null;globalIndex=null;globalCached=false;
    }
    void refreshOnResume() { refreshRequested=true; }
    private volatile boolean refreshRequested;

    private void snapshot() throws Exception {
        long now=android.os.SystemClock.elapsedRealtime();
        if(slots!=null && now<snapshotUntil) return;
        invalidate();
        Uri index=null;
        Map<String,Boolean> names=new HashMap<>();
        Uri dir=directory(false);
        if(dir!=null) {
            Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,DocumentsContract.getDocumentId(dir));
            String[] cols={Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE,Document.COLUMN_DOCUMENT_ID};
            try(Cursor c=cr.query(children,cols,null,null,null)) {
                if(c==null) throw new IOException("Cannot list saves");
                while(c.moveToNext()) {
                    String n=c.getString(0);
                    if(n==null) continue;
                    String key=n.toLowerCase(Locale.ROOT);
                    if(!(key.endsWith(".rpgsave") || key.endsWith(".rmmzsave") || key.endsWith(".diffcut-swap"))) continue;
                    if(names.size()>=20000) throw new IOException("Too many saves");
                    boolean valid=!Document.MIME_TYPE_DIR.equals(c.getString(1));
                    if(mv && valid && "global.rpgsave".equals(n)) index=uri(c.getString(2));
                    names.put(n,valid && !names.containsKey(n));
                    if(!n.equals(key)) names.put("!"+key,false);
                }
            }
        }
        slots=names; indexDocument=index;
        long end=android.os.SystemClock.elapsedRealtime();
        snapshotUntil=end+SNAPSHOT_MS;
        if(end-now>100) android.util.Log.i("Diffcut","Save directory scan ms="+(end-now));
    }

    private boolean snapshotExists(String filename) throws Exception {
        String key=filename.toLowerCase(Locale.ROOT);
        Boolean hit=slots.get(filename);
        if(slots.containsKey("!"+key)) {
            // Mixed-case names are rare; use normal lookup for exact conflict resolution.
            return exactExists(filename);
        }
        if(Boolean.TRUE.equals(hit)) return true;
        if(Boolean.FALSE.equals(hit)) throw new IOException("Conflicting save filename");
        if(slots.containsKey("!"+key+".diffcut-swap")) return exactExists(filename);
        Boolean swap=slots.get(filename+".diffcut-swap");
        if(Boolean.FALSE.equals(swap)) throw new IOException("Conflicting save recovery file");
        return Boolean.TRUE.equals(swap);
    }
    private boolean exactExists(String filename) throws Exception {
        Uri dir=directory(false);
        return dir!=null && active(DocumentsContract.getDocumentId(dir),filename)!=null;
    }

    LinkedSaves(ContentResolver cr,Uri tree,String root,boolean mv,Consumer<String> notice) {
        this.cr=cr;this.tree=tree;this.root=root;this.mv=mv;this.notice=notice;
    }
    void close() { closed=true; }

    // WebView JavascriptInterface calls block JS until they return. One MZ write at a
    // time; polling must never acquire the SAF lock held by access(). Gecko uses fetch.
    private final Object writeLock=new Object();
    private int writeId;
    private String writeResult="!";
    @JavascriptInterface public int startWrite(String entry,String data) {
        synchronized(writeLock) {
            if(mv || closed || writeResult==null || data==null || data.length()>LIMIT) return 0;
            if(++writeId<=0) writeId=1;
            writeResult=null;
            new Thread(()->{
                String result="!";
                try { result=access("write",entry,data); }
                finally { synchronized(writeLock) { writeResult=result; } }
            },"mz-save").start();
            return writeId;
        }
    }
    @JavascriptInterface public String writeStatus(int id) {
        synchronized(writeLock) {
            return id!=writeId?"!":writeResult==null?"":writeResult;
        }
    }
    private Uri uri(String id) { return DocumentsContract.buildDocumentUriUsingTree(tree,id); }
    private String name(String entry) throws IOException {
        if(closed || entry==null || !(mv ? entry.matches("(?:file[1-9][0-9]{0,3}|global|config|drill_global[A-Za-z0-9_]{0,40})\\.rpgsave") :
            entry.matches("[A-Za-z0-9][A-Za-z0-9_-]{0,63}\\.rmmzsave"))) throw new IOException("Unsupported save name");
        return entry;
    }
    private Uri lookup(String parent,String name,boolean directory) throws IOException {
        Uri rows=DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
        String[] cols={Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE};
        Uri hit=null;
        try(Cursor c=cr.query(rows,cols,null,null,null)) {
            if(c==null) throw new IOException("Cannot list saves");
            while(c.moveToNext()) if(name.equalsIgnoreCase(c.getString(1))) {
                if(hit!=null || !name.equals(c.getString(1)) || directory!=Document.MIME_TYPE_DIR.equals(c.getString(2)))
                    throw new IOException("Conflicting save filename");
                hit=uri(c.getString(0));
            }
        }
        return hit;
    }
    private Uri directory(boolean create) throws Exception {
        Uri existing=lookup(root,"save",true);
        return existing!=null || !create ? existing : create(root,"save",true);
    }
    private Uri create(String parent,String name,boolean directory) throws Exception {
        Uri created=DocumentsContract.createDocument(cr,uri(parent),directory?Document.MIME_TYPE_DIR:"application/octet-stream",name);
        if(created==null) throw new IOException("Cannot create save");
        try { checkName(created,name); }
        catch(IOException e) { DocumentsContract.deleteDocument(cr,created); throw e; }
        return created;
    }
    private void checkName(Uri doc,String expected) throws IOException {
        try(Cursor c=cr.query(doc,new String[]{Document.COLUMN_DISPLAY_NAME},null,null,null)) {
            if(c==null || !c.moveToFirst() || !expected.equals(c.getString(0))) throw new IOException("Unexpected save name");
        }
    }
    private Uri rename(Uri source,String target) throws Exception {
        Uri result=DocumentsContract.renameDocument(cr,source,target);
        if(result==null) throw new IOException("Cannot rename save");
        checkName(result,target);
        return result;
    }
    private void delete(Uri doc) throws Exception {
        if(doc!=null && !DocumentsContract.deleteDocument(cr,doc)) throw new IOException("Cannot remove save");
    }
    private Uri active(String parent,String filename) throws Exception {
        Uri doc=lookup(parent,filename,false);
        if(doc!=null) return doc;
        // Only an interrupted replacement is recovered; previous backups and old WebView saves never resurrect deletions.
        Uri swap=lookup(parent,filename+".diffcut-swap",false);
        return swap==null?null:rename(swap,filename);
    }
    private byte[] bytes(Uri doc) throws IOException {
        try(InputStream in=cr.openInputStream(doc);ByteArrayOutputStream out=new ByteArrayOutputStream()) {
            if(in==null) throw new IOException("Cannot read save");
            byte[] b=new byte[8192];int n;
            while((n=in.read(b))!=-1) {
                if(out.size()+n>LIMIT) throw new IOException("Save exceeds size limit");
                out.write(b,0,n);
            }
            return out.toByteArray();
        }
    }
    private void stage(Uri doc,byte[] data) throws IOException {
        ParcelFileDescriptor fd=cr.openFileDescriptor(doc,"wt");
        if(fd==null) throw new IOException("Cannot open save for writing");
        try(FileOutputStream out=new ParcelFileDescriptor.AutoCloseOutputStream(fd)) {
            out.write(data);out.getFD().sync();
        }
        if(!Arrays.equals(data,bytes(doc))) throw new IOException("Save verification failed");
    }
    private void finalizeSwap(String parent,String filename) throws Exception {
        Uri swap=lookup(parent,filename+".diffcut-swap",false);
        if(swap!=null) {
            String previous=filename+".diffcut-prev";
            delete(lookup(parent,previous,false));
            rename(swap,previous);
        }
    }
    private void replace(String parent,String filename,byte[] data) throws Exception {
        Uri old=active(parent,filename);
        if(old!=null && Arrays.equals(bytes(old),data)) return;
        finalizeSwap(parent,filename);
        String pending="diffcut-"+UUID.randomUUID()+".tmp";
        Uri tmp=create(parent,pending,false);
        Uri rollback=null;
        try {
            stage(tmp,data);
            if(old!=null) rollback=rename(old,filename+".diffcut-swap");
            rename(tmp,filename);
            tmp=null;
        } catch(Exception e) {
            if(rollback!=null && lookup(parent,filename,false)==null) rename(rollback,filename);
            throw e;
        } finally { if(tmp!=null) try {delete(tmp);} catch(Exception ignored) {} }
        try {finalizeSwap(parent,filename);} catch(Exception e) {
            // A verified current file is already in place. Keep the recovery copy if promotion failed.
            android.util.Log.w("Diffcut","Save previous-copy promotion deferred");
        }
    }
    // Send only numbered MV slots. Negative IDs require the normal conflict/recovery
    // path if requested, so an unrelated malformed slot cannot break the list.
    private static final java.util.regex.Pattern SLOT=java.util.regex.Pattern.compile(
        "!?file([1-9][0-9]{0,3})\\.rpgsave(?:\\.diffcut-swap)?");
    private String mvIndex() throws Exception {
        snapshot();
        String global=readIndex();
        BitSet present=new BitSet(), check=new BitSet();
        for(Map.Entry<String,Boolean> entry:slots.entrySet()) {
            java.util.regex.Matcher m=SLOT.matcher(entry.getKey());
            if(!m.matches()) continue;
            int id=Integer.parseInt(m.group(1));
            (entry.getValue()?present:check).set(id);
        }
        org.json.JSONArray ids=new org.json.JSONArray();
        present.andNot(check);
        for(int i=present.nextSetBit(1);i>=0;i=present.nextSetBit(i+1)) ids.put(i);
        for(int i=check.nextSetBit(1);i>=0;i=check.nextSetBit(i+1)) ids.put(-i);
        return "["+(global.isEmpty()?"null":global)+","+ids+"]";
    }
    private String readIndex() throws Exception {
        if(globalCached) return globalIndex;
        String filename="global.rpgsave";
        Uri doc=indexDocument;
        if(slots.containsKey("!"+filename) || Boolean.FALSE.equals(slots.get(filename)) ||
            (doc==null && (slots.containsKey(filename+".diffcut-swap") || slots.containsKey("!"+filename+".diffcut-swap")))) {
            Uri dir=directory(false);
            doc=dir==null?null:active(DocumentsContract.getDocumentId(dir),filename);
        }
        return rememberIndex(doc==null?"":JSONObject.quote(new String(bytes(doc),StandardCharsets.UTF_8)));
    }
    private String rememberIndex(String answer) {
        globalIndex=answer;globalCached=true;return answer;
    }
    private String failed(Exception e) {
        android.util.Log.w("Diffcut","Linked save operation failed: "+e.getClass().getSimpleName());
        notice.accept("存档同步失败：请检查目录权限、可用空间或文件名冲突。");
        return "!";
    }
    @JavascriptInterface public synchronized String access(String op,String entry,String data) {
        try {
            if(closed) return "!";
            if(refreshRequested) { refreshRequested=false; invalidate(); }
            if("mode".equals(op)) {
                // Snapshot before writing any migrated old phone saves.
                Uri dir=directory(false);
                if(dir==null) return "empty";
                Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,DocumentsContract.getDocumentId(dir));
                try(Cursor c=cr.query(children,new String[]{Document.COLUMN_DISPLAY_NAME},null,null,null)) {
                    if(c==null) throw new IOException("Cannot list saves");
                    while(c.moveToNext()) {
                        String n=c.getString(0);
                        if(n!=null && (n.endsWith(mv?".rpgsave":".rmmzsave") || n.endsWith(".diffcut-swap"))) return "existing";
                    }
                }
                return "empty";
            }
            if(mv && "mvIndex".equals(op)) {
                if("refresh".equals(entry)) invalidate();
                return mvIndex();
            }
            String filename=name(entry);
            boolean writing="write".equals(op)||"archive".equals(op)||"seed".equals(op);
            if(!writing && !"read".equals(op) && !"exists".equals(op) && !"remove".equals(op)) return "!";
            if(writing && (data==null || data.isEmpty() || data.length()>LIMIT || !StandardCharsets.UTF_8.newEncoder().canEncode(data)))
                throw new IOException("Invalid save data");
            if("exists".equals(op)) {
                snapshot();
                return snapshotExists(filename)?"+":"";
            }
            boolean indexRead=mv && "read".equals(op) && "global.rpgsave".equals(filename);
            if(indexRead) {
                snapshot();
                return readIndex();
            }
            if(writing || "remove".equals(op)) invalidate();
            Uri dir=directory(writing);
            if(dir==null) return "";
            String parent=DocumentsContract.getDocumentId(dir);
            if("archive".equals(op)) {
                Uri archive=lookup(parent,"Diffcut-Mobile-Legacy",true);
                if(archive==null) archive=create(parent,"Diffcut-Mobile-Legacy",true);
                parent=DocumentsContract.getDocumentId(archive);
            }
            if(writing) {
                byte[] encoded=data.getBytes(StandardCharsets.UTF_8);
                if(encoded.length>LIMIT) throw new IOException("Save exceeds size limit");
                if(!"write".equals(op) && active(parent,filename)!=null) return "+";
                replace(parent,filename,encoded);
                return "+";
            }
            Uri doc=active(parent,filename);
            if(doc==null) return "";
            if("remove".equals(op)) {
                // Retain a user-recoverable previous file even for an intentional in-game deletion.
                finalizeSwap(parent,filename);
                String previous=filename+".diffcut-prev";
                delete(lookup(parent,previous,false));
                rename(doc,previous);
                return "+";
            }
            return JSONObject.quote(new String(bytes(doc),StandardCharsets.UTF_8));
        } catch(Exception e) { return failed(e); }
    }
}
