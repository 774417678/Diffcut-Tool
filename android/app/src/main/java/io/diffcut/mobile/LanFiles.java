package io.diffcut.mobile;

import android.os.Build;
import android.os.Environment;
import android.system.*;
import java.io.*;
import java.util.*;

/** Optional reads and exclusive staging writes only under the already selected primary-volume game.
 * No implicit permission changes. The service performs its SAF checks first. */
final class LanFiles {
    private final File root;
    private final Map<String,Long> sizes=new LinkedHashMap<>();
    private final List<String> dirs=new ArrayList<>();
    private final Set<String> seen=new HashSet<>();
    private long total;
    static boolean enabled(){
        return Build.VERSION.SDK_INT>=30 && Environment.isExternalStorageManager();
    }
    static LanFiles fromPrimary(String document)throws IOException{
        if(!document.startsWith("primary:"))throw new IOException("仅限主存储游戏库");
        String rel=document.substring(8);
        for(String part:rel.split("/",-1))valid(part);
        return new LanFiles(Environment.getExternalStorageDirectory(),rel);
    }
    LanFiles(File volume,String rel)throws IOException{
        File base=volume.getCanonicalFile();root=new File(base,rel);
        if(!root.getAbsolutePath().startsWith(base.getPath()+"/") || !root.equals(root.getCanonicalFile()) || !root.isDirectory())
            throw new IOException("无法直接读取所选目录");
    }
    File stageRoot(){return root;}
    static File child(File root,String path)throws IOException{
        File f=new File(root,path);
        if(!f.getAbsolutePath().startsWith(root.getAbsolutePath()+"/")||!f.equals(f.getCanonicalFile()))throw new IOException("临时路径异常");
        return f;
    }
    static OutputStream createNew(File root,String path)throws IOException{
        return java.nio.file.Files.newOutputStream(child(root,path).toPath(),java.nio.file.StandardOpenOption.CREATE_NEW,java.nio.file.StandardOpenOption.WRITE);
    }
    private static void valid(String part)throws IOException{
        if(part.isEmpty()||part.endsWith(".")||part.endsWith(" ")||part.indexOf(':')>=0||
            part.indexOf('\\')>=0||part.indexOf('/')>=0||part.indexOf('\0')>=0)throw new IOException("无效的游戏路径");
    }
    private void scan(File dir,String prefix,int depth)throws IOException{
        if(depth>44)throw new IOException("子目录过深");
        String[] names=dir.list();
        if(names==null)throw new IOException("不能读取子目录");
        for(String name:names){
            if(Thread.currentThread().isInterrupted())throw new InterruptedIOException();
            valid(name);String path=prefix+name;
            if(path.length()>=4000||seen.size()>=100000||!seen.add(path.toLowerCase(Locale.ROOT)))throw new IOException("文件名冲突或文件数超限");
            File child=new File(dir,name);
            StructStat st;
            try{st=Os.lstat(child.getPath());}catch(ErrnoException e){throw new IOException("无法读取文件信息",e);}
            if(OsConstants.S_ISDIR(st.st_mode)){
                dirs.add(path);scan(child,path+"/",depth+1);
            }else if(OsConstants.S_ISREG(st.st_mode) && st.st_size>=0 && st.st_size<=(32L<<30)-total){
                total+=st.st_size;sizes.put(path,st.st_size);
            }else throw new IOException("不支持链接、异常文件或超过 32 GiB 的游戏");
        }
    }
    private boolean engine(String p){
        return sizes.containsKey(p+"index.html")&&sizes.containsKey(p+"data/System.json")&&
            (sizes.containsKey(p+"js/rpg_core.js")||sizes.containsKey(p+"js/rmmz_core.js"));
    }
    String web;long bytes(){return total;}
    int files(){return sizes.size();}
    int directories(){return dirs.size();}
    LanStore plan()throws IOException{
        scan(root,"",0);
        if(engine(""))web="";else if(engine("www/"))web="www/";else throw new IOException("请使用 MV/MZ 原版");
        LanStore result=new LanStore(dirs,sizes,name->{
            File f=new File(root,name);
            if(!f.equals(f.getCanonicalFile()))throw new IOException("拒绝路径重定向");
            return new FileInputStream(f);
        });
        if(total<=0||result.length()>(32L<<30))throw new IOException("游戏为空或超过归档上限");
        return result;
    }
}
