package io.diffcut.mobile;

import android.content.ContentResolver;
import android.content.Context;
import android.content.SharedPreferences;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.webkit.JavascriptInterface;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import org.json.JSONArray;
import org.json.JSONObject;

/** Auto-save snapshots stored in the game directory under DTAutoSave. */
final class AutoSaveStore {
    private final ContentResolver resolver;
    private final Uri tree;
    private final String gameFolder;
    private final String gameId;
    private final SharedPreferences prefs;
    private String dirId;

    AutoSaveStore(Context context,String gameId,GameTree tree) {
        this.resolver=context.getContentResolver();
        this.tree=tree.treeUri();
        this.gameFolder=tree.folderId();
        this.gameId=gameId;
        this.prefs=context.getSharedPreferences("game_input",Context.MODE_PRIVATE);
    }

    private static String childId(ContentResolver resolver,Uri tree,String parent,String name) throws IOException {
        Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
        try(Cursor c=resolver.query(children,new String[]{Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME},null,null,null)) {
            if(c==null) return null;
            while(c.moveToNext()) if(name.equalsIgnoreCase(c.getString(1))) return c.getString(0);
        }
        return null;
    }
    private synchronized String directory() throws IOException {
        if(dirId!=null) return dirId;
        String id=childId(resolver,tree,gameFolder,"DTAutoSave");
        if(id==null) {
            Uri parent=DocumentsContract.buildDocumentUriUsingTree(tree,gameFolder);
            Uri created=DocumentsContract.createDocument(resolver,parent,Document.MIME_TYPE_DIR,"DTAutoSave");
            if(created==null) throw new IOException("无法创建自动存档目录");
            id=DocumentsContract.getDocumentId(created);
        }
        dirId=id;
        return dirId;
    }
    private Uri doc(String id) { return DocumentsContract.buildDocumentUriUsingTree(tree,id); }
    private static boolean valid(String name) { return name!=null && name.matches("auto-[0-9]{10,19}\\.json"); }
    private int limit() {
        int value=prefs.getInt("autosave."+gameId+".limit",20);
        return Math.max(1,Math.min(200,value));
    }

    @JavascriptInterface public synchronized String list() {
        try {
            String dir=directory();
            Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,dir);
            List<JSONObject> rows=new ArrayList<>();
            try(Cursor c=resolver.query(children,new String[]{Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_SIZE,Document.COLUMN_LAST_MODIFIED},null,null,null)) {
                if(c==null) return "[]";
                while(c.moveToNext()) {
                    String name=c.getString(1);
                    if(!valid(name)) continue;
                    long time=c.isNull(3)?0:c.getLong(3);
                    long size=c.isNull(2)?0:c.getLong(2);
                    rows.add(new JSONObject().put("name",name).put("time",time).put("size",size));
                }
            }
            rows.sort((a,b)->{
                int cmp=Long.compare(b.optLong("time",0),a.optLong("time",0));
                return cmp!=0?cmp:b.optString("name").compareTo(a.optString("name"));
            });
            JSONArray out=new JSONArray();
            for(JSONObject row:rows) out.put(row);
            return out.toString();
        } catch(Exception e) { return "[]"; }
    }

    @JavascriptInterface public synchronized String write(String name,String data) {
        if(!valid(name) || data==null) return "!";
        byte[] bytes=data.getBytes(StandardCharsets.UTF_8);
        if(bytes.length>16*1024*1024) return "!";
        try {
            String dir=directory();
            String id=childId(resolver,tree,dir,name);
            Uri file;
            if(id==null) file=DocumentsContract.createDocument(resolver,doc(dir),"application/json",name);
            else file=doc(id);
            if(file==null) return "!";
            try(OutputStream out=resolver.openOutputStream(file,"wt")) {
                if(out==null) return "!";
                out.write(bytes);
            }
            prune(dir);
            return "ok";
        } catch(Exception e) { return "!"; }
    }

    @JavascriptInterface public synchronized String read(String name) {
        if(!valid(name)) return "!";
        try {
            String dir=directory();
            String id=childId(resolver,tree,dir,name);
            if(id==null) return "!";
            Uri file=doc(id);
            try(Cursor c=resolver.query(file,new String[]{Document.COLUMN_SIZE},null,null,null)) {
                if(c!=null && c.moveToFirst() && !c.isNull(0) && c.getLong(0)>32*1024*1024) return "!";
            }
            try(InputStream in=resolver.openInputStream(file)) {
                if(in==null) return "!";
                ByteArrayOutputStream out=new ByteArrayOutputStream();
                byte[] buf=new byte[65536]; int n;
                while((n=in.read(buf))>0) {
                    if(out.size()>32*1024*1024-n) return "!";
                    out.write(buf,0,n);
                }
                return out.toString(StandardCharsets.UTF_8.name());
            }
        } catch(Exception e) { return "!"; }
    }

    @JavascriptInterface public synchronized String remove(String name) {
        if(!valid(name)) return "!";
        try {
            String dir=directory();
            String id=childId(resolver,tree,dir,name);
            if(id==null) return "!";
            return DocumentsContract.deleteDocument(resolver,doc(id))?"ok":"!";
        } catch(Exception e) { return "!"; }
    }

    String access(String op,String name,String data) {
        if("list".equals(op)) return list();
        if("read".equals(op)) return read(name);
        if("write".equals(op)) return write(name,data);
        if("remove".equals(op)) return remove(name);
        return "!";
    }

    private void prune(String dir) {
        try {
            Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,dir);
            List<long[]> ages=new ArrayList<>();
            List<String> files=new ArrayList<>();
            List<String> names=new ArrayList<>();
            try(Cursor c=resolver.query(children,new String[]{Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_LAST_MODIFIED},null,null,null)) {
                if(c==null) return;
                while(c.moveToNext()) {
                    String name=c.getString(1);
                    if(!valid(name)) continue;
                    files.add(name);
                    ages.add(new long[]{c.isNull(2)?0:c.getLong(2)});
                    names.add(c.getString(0));
                }
            }
            int max=limit();
            if(names.size()<=max) return;
            Integer[] order=new Integer[names.size()];
            for(int i=0;i<order.length;i++) order[i]=i;
            Arrays.sort(order,(a,b)->{
                int cmp=Long.compare(ages.get(b)[0],ages.get(a)[0]);
                return cmp!=0?cmp:files.get(b).compareTo(files.get(a));
            });
            for(int i=max;i<order.length;i++) DocumentsContract.deleteDocument(resolver,doc(names.get(order[i])));
        } catch(Exception ignored) { }
    }
}
