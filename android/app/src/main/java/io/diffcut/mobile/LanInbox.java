package io.diffcut.mobile;

import android.content.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.*;

/** Only paired, certificate-pinned computers are polled; the user grants each import. */
final class LanInbox {
    interface Progress { void show(long n,long total); }
    private final Map<String,LanLink.PC> known=new LinkedHashMap<>();
    private volatile long refresh;
    void changed(){refresh=0;}
    Intent poll(Context a,String tree) {
        SharedPreferences prefs=LanLink.prefs(a);
        if(prefs.getAll().isEmpty())return null;
        long now=android.os.SystemClock.elapsedRealtime();
        if(now>=refresh){
            known.clear();refresh=now+20000;
            try{LanLink.find(pc->{if(prefs.contains(pc.pin))known.putIfAbsent(pc.pin,pc);});}catch(Exception ignored){}
        }
        for(LanLink.PC pc:known.values()){
            String token=prefs.getString(pc.pin,null);if(token==null)continue;
            try(LanLink c=new LanLink(pc.host,pc.pin)){
                c.inboxTimeout();c.send("INBOX "+token);String row=c.line();
                if(row.equals("EMPTY"))continue;
                String[] f=row.split(" ",4);
                if(f.length!=4||!f[0].equals("OFFER")||!f[1].matches("[0-9a-f]{32}"))continue;
                long bytes=Long.parseLong(f[2]);if(bytes<22||bytes>LanLink.MAX)continue;
                String name=new String(Base64.getDecoder().decode(f[3]),StandardCharsets.UTF_8);
                if(name.trim().isEmpty()||name.startsWith(".")||name.endsWith(".")||name.endsWith(" ")||name.matches("(?s).*[\\p{C}/\\\\:].*")||name.getBytes(StandardCharsets.UTF_8).length>240)continue;
                return new Intent(a,LanService.class).putExtra("tree",tree).putExtra("host",pc.host).putExtra("pin",pc.pin)
                    .putExtra("offer",f[1]).putExtra("bytes",f[2]).putExtra("folder",name);
            }catch(Exception ignored){}
        }
        return null;
    }
    static void reply(Context a,Intent job,String command){
        String pin=job.getStringExtra("pin"),token=LanLink.prefs(a).getString(pin,null);if(token==null)return;
        for(int i=0;i<2;i++)try(LanLink c=new LanLink(job.getStringExtra("host"),pin)){
            c.inboxTimeout();c.send(command+" "+token+" "+job.getStringExtra("offer"));if(c.line().equals("OK"))return;
        }catch(Exception ignored){}
    }
    static void download(LanLink c,String token,String id,long size,File zip,Progress progress)throws Exception{
        if(!id.matches("[0-9a-f]{32}")||size<22||size>LanLink.MAX)throw new IOException("收件信息无效");
        c.send("FETCH "+token+" "+id);String response;
        do{response=c.line();}while(response.equals("WAIT"));
        if(!response.equals("GAME "+size))throw new IOException("游戏包已变更，请在电脑重新发送");
        MessageDigest digest=MessageDigest.getInstance("SHA-256");byte[] buf=new byte[256<<10];
        try(FileOutputStream out=new FileOutputStream(zip)){
            for(long n=0;n<size;){
                if(Thread.currentThread().isInterrupted())throw new InterruptedIOException();
                int count=c.input.read(buf,0,(int)Math.min(size-n,buf.length));if(count<0)throw new EOFException("电脑中断发送");
                out.write(buf,0,count);digest.update(buf,0,count);n+=count;progress.show(n,size);
            }
            out.getFD().sync();
        }
        if(!c.line().equals(LanLink.hex(digest.digest())))throw new IOException("游戏包校验失败");
        c.send("VERIFIED");if(!c.line().equals("OK"))throw new IOException("电脑未确认传输");
    }
}
