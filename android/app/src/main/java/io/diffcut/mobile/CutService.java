package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import java.io.*;
import java.util.*;

/** Runs one crop at a time in :cut so the library/player process stays responsive.
 *  The UI binds while it needs progress; the service keeps the job state for rebinds. */
public final class CutService extends Service {
    static final int MSG_START=1, MSG_QUERY=2, MSG_CANCEL=3, MSG_CLEAR=4;
    static final int MSG_PROGRESS=5, MSG_STATE=6, MSG_DONE=7;
    static final String
        K_TREE="tree", K_DIR="dir", K_SOURCE="source", K_STRENGTH="strength",
        K_WEBP="webp", K_THREADS="threads", K_ALTERNATE="alternate",
        K_ACTION="action", K_MESSAGE="message", K_OK="ok", K_STARTED="started",
        K_STATE="state", K_N="n", K_TOTAL="total";
    static final String STATE_IDLE="idle", STATE_RUNNING="running", STATE_DONE="done";

    private final Object lock=new Object();
    private final Messenger messenger=new Messenger(new Handler(Looper.getMainLooper(),this::handle));
    private Messenger reply;
    private boolean running,cancelling,hasResult,success;
    private String source,action="",message="";
    private int n,total;
    private long started,lastSent;
    private Thread worker;

    private boolean handle(Message msg) {
        if(msg.replyTo!=null) synchronized(lock){reply=msg.replyTo;}
        switch(msg.what) {
            case MSG_START: start(msg.getData()); break;
            case MSG_QUERY: snapshot(); break;
            case MSG_CANCEL: cancel(); break;
            case MSG_CLEAR: clear(); break;
            default: break;
        }
        return true;
    }

    @Override public IBinder onBind(Intent intent) { return messenger.getBinder(); }

    private void start(Bundle data) {
        String tree=data.getString(K_TREE),dir=data.getString(K_DIR),source=data.getString(K_SOURCE);
        if(tree==null || dir==null || source==null) { finish(false,"裁剪参数不完整"); return; }
        final Uri uri=Uri.parse(tree);
        final int strength=data.getInt(K_STRENGTH,9),threads=data.getInt(K_THREADS,CutPool.DEFAULT);
        final boolean webp=data.getBoolean(K_WEBP,true),alternate=data.getBoolean(K_ALTERNATE,false);
        long startAt;
        synchronized(lock) {
            if(running) { snapshot(); return; }
            running=true; cancelling=false; hasResult=false; success=false;
            message=""; this.source=source; action="准备"; n=0; total=0;
            started=SystemClock.uptimeMillis(); lastSent=0; startAt=started;
        }
        progress("准备",0,0,startAt,true);
        worker=new Thread(()->{
            try {
                String result=new CutJob(getContentResolver(),uri,dir,source,strength,webp,threads,alternate,
                    (stage,done,steps)->progress(stage,done,steps,0,false)).run();
                finish(true,result);
            } catch(Exception | OutOfMemoryError | LinkageError e) {
                android.util.Log.w("DiffcutCut","任务停止",e);
                String text=e instanceof InterruptedIOException?"已取消"
                    :e instanceof OutOfMemoryError?"设备内存不足":e.getMessage();
                finish(false,text==null?"读取或写入失败，请核对目录权限和剩余空间。":text);
            }
        },"RPG-Cut");
        worker.start();
    }

    private void progress(String stage,int done,int steps,long fixedStart,boolean force) {
        long start;
        synchronized(lock) {
            if(steps>0) {total=steps;}
            n=done; action=stage;
            start=fixedStart>0?fixedStart:started;
        }
        sendProgress(stage,done,total,start,force);
    }

    private void sendProgress(String stage,int done,int steps,long startAt,boolean force) {
        long now=SystemClock.uptimeMillis();
        synchronized(lock) {
            if(!force && done<steps && done>1 && now-lastSent<150) return;
            lastSent=now;
        }
        Message msg=Message.obtain(null,MSG_PROGRESS);
        msg.arg1=done; msg.arg2=steps;
        Bundle data=new Bundle();
        data.putString(K_ACTION,stage); data.putString(K_SOURCE,source); data.putLong(K_STARTED,startAt);
        msg.setData(data);
        send(msg);
    }

    private void finish(boolean ok,String text) {
        boolean notify;
        long start; int done,steps;
        synchronized(lock) {
            notify=running||!hasResult;
            running=false; cancelling=false; hasResult=true; success=ok;
            message=text==null?"":text;
            action=ok?"已完成":"已停止";
            if(ok && total>0) n=total;
            worker=null; start=started; done=n; steps=total;
        }
        if(!notify) return;
        Message msg=Message.obtain(null,MSG_DONE);
        msg.arg1=done; msg.arg2=steps;
        Bundle data=new Bundle();
        data.putBoolean(K_OK,ok); data.putString(K_MESSAGE,message); data.putString(K_SOURCE,source);
        data.putString(K_ACTION,action); data.putLong(K_STARTED,start);
        msg.setData(data);
        send(msg);
    }

    private void snapshot() {
        String state,src,act,text;
        int done,steps; long start; boolean ok;
        synchronized(lock) {
            state=running?STATE_RUNNING:hasResult?STATE_DONE:STATE_IDLE;
            src=source; act=action; text=message; done=n; steps=total; start=started; ok=success;
        }
        Message msg=Message.obtain(null,MSG_STATE);
        msg.arg1=done; msg.arg2=steps;
        Bundle data=new Bundle();
        data.putString(K_STATE,state); data.putString(K_SOURCE,src==null?"":src);
        data.putString(K_ACTION,act==null?"":act); data.putString(K_MESSAGE,text==null?"":text);
        data.putLong(K_STARTED,start); data.putBoolean(K_OK,ok);
        msg.setData(data);
        send(msg);
    }

    private void cancel() {
        Thread target; String stage; int done,steps; long start;
        synchronized(lock) {
            if(!running || cancelling) return;
            cancelling=true; stage="正在取消并清理临时副本…";
            target=worker; done=n; steps=total; start=started;
        }
        if(target!=null) target.interrupt();
        sendProgress(stage,done,steps,start,true);
    }

    private void clear() {
        synchronized(lock) {
            if(running) return;
            hasResult=false; message=""; source=null; action=""; n=total=0; started=0;
        }
    }

    private void send(Message msg) {
        Messenger target;
        synchronized(lock){target=reply;}
        if(target==null) return;
        try { target.send(msg); }
        catch(RemoteException | RuntimeException ignored) { }
    }

    @Override public void onDestroy() {
        Thread target;
        synchronized(lock){target=worker; running=false; cancelling=true; worker=null;}
        if(target!=null) target.interrupt();
        super.onDestroy();
    }
}
