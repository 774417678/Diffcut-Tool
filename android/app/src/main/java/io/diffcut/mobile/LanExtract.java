package io.diffcut.mobile;

import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;
import java.util.zip.*;
import android.system.*;

/** Only for a fresh directory created by the system document provider. */
final class LanExtract {
    interface Meter {void show(String text,int n,int total);}
    private static void require(boolean ok,String detail)throws IOException{if(!ok)throw new IOException(detail);}
    private static void check()throws InterruptedIOException{if(Thread.currentThread().isInterrupted())throw new InterruptedIOException("解压已取消");}
    private static void mkdir(File root,String path,Set<String> dirs)throws IOException{
        if(!dirs.add(path))return;
        File d=new File(root,path);
        require(d.mkdir()&&d.equals(d.getCanonicalFile()),"临时目录创建失败");
    }
    private static void copy(ZipFile z,ZipEntry e,File root,byte[] buf)throws Exception{
        File f=new File(root,e.getName());
        require(f.getParentFile().equals(f.getParentFile().getCanonicalFile()),"临时目录被重定向");
        CRC32 crc=new CRC32();long read=0;
        try(InputStream in=z.getInputStream(e)){
            FileDescriptor fd=Os.open(f.getPath(),OsConstants.O_WRONLY|OsConstants.O_CREAT|OsConstants.O_EXCL|OsConstants.O_NOFOLLOW|OsConstants.O_CLOEXEC,0600);
            try{
                for(int n;(n=in.read(buf))!=-1;){
                    check();read+=n;require(read<=e.getSize(),"条目越界");crc.update(buf,0,n);
                    for(int off=0;off<n;){int k=Os.write(fd,buf,off,n-off);require(k>0,"临时文件写入失败");off+=k;}
                }
            }finally{Os.close(fd);}
        }
        require(read==e.getSize()&&crc.getValue()==e.getCrc(),"解压校验失败");
    }
    static long unpack(ZipFile z,File root,String web,int workers,Meter meter)throws Exception{
        require(root.getName().matches("\\.dc-[a-f0-9-]{36}")&&root.equals(root.getCanonicalFile())&&root.isDirectory(),"临时目录无效");
        int count=z.size();require(count>0&&count<=100000,"文件数异常");
        List<ZipEntry> files=new ArrayList<>();Set<String> seen=new HashSet<>(),dirs=new HashSet<>(),names=new HashSet<>();long total=0;
        Enumeration<? extends ZipEntry> it=z.entries();
        while(it.hasMoreElements()){
            check();ZipEntry e=it.nextElement();String path=e.getName();if(e.isDirectory())path=path.substring(0,path.length()-1);
            String key=path.toLowerCase(Locale.ROOT);
            require(path.length()<4000&&seen.add(key)&&e.getMethod()==ZipEntry.STORED&&e.getSize()>=0&&e.getSize()==e.getCompressedSize()&&e.getSize()<=(32L<<30)-total,"回传条目无效");
            total+=e.getSize();String[] parts=path.split("/",-1);require(parts.length<=46,"目录层级过深");
            String parent="";
            for(int i=0;i<parts.length;i++){
                String p=parts[i];require(!p.isEmpty()&&!p.endsWith(".")&&!p.endsWith(" ")&&p.indexOf(':')<0&&p.indexOf('\\')<0&&p.indexOf(0)<0,"非法路径");
                if(i==parts.length-1&&!e.isDirectory())break;
                parent=parent.isEmpty()?p:parent+"/"+p;mkdir(root,parent,dirs);
            }
            if(e.isDirectory())require(e.getSize()==0&&e.getCrc()==0,"目录条目异常");else{files.add(e);names.add(key);}
        }
        require(names.contains(web+"index.html")&&names.contains(web+"data/system.json")&&(names.contains(web+"js/rpg_core.js")||names.contains(web+"js/rmmz_core.js")),"回传游戏不完整");
        files.sort((a,b)->Long.compare(b.getSize(),a.getSize()));
        int threads=Math.min(Math.min(12,workers),files.size());
        ExecutorService pool=Executors.newFixedThreadPool(threads);CompletionService<Void> done=new ExecutorCompletionService<>(pool);
        AtomicInteger next=new AtomicInteger();int[] completed={count-files.size()};
        try{
            for(int i=0;i<threads;i++)done.submit(()->{
                byte[] buf=new byte[256*1024];int ix;
                while((ix=next.getAndIncrement())<files.size()){
                    check();copy(z,files.get(ix),root,buf);
                    synchronized(completed){meter.show("解压 · 高速并行写入",++completed[0],count);}
                }return null;
            });
            for(int i=0;i<threads;i++)done.take().get();
        }catch(ExecutionException ex){Throwable cause=ex.getCause();if(cause instanceof Exception)throw (Exception)cause;throw ex;}
        finally{
            pool.shutdownNow();boolean interrupt=false;
            while(!pool.isTerminated())try{pool.awaitTermination(1,TimeUnit.SECONDS);}catch(InterruptedException e){interrupt=true;}
            if(interrupt)Thread.currentThread().interrupt();
        }
        check();require(completed[0]==count,"条目不全");return total;
    }
}
