package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import java.io.InterruptedIOException;
import java.util.UUID;

/** One started foreground job in :cut. The library binds only to observe and cancel it. */
public final class CutService extends Service {
    static final int MSG_QUERY=2, MSG_CANCEL=3, MSG_CLEAR=4, MSG_STATE=6;
    static final String K_TREE="tree", K_DIR="dir", K_SOURCE="source", K_STRENGTH="strength",
        K_WEBP="webp", K_THREADS="threads", K_ALTERNATE="alternate", K_REPLY="reply",
        K_ACTION="action", K_MESSAGE="message", K_OK="ok", K_STARTED="started",
        K_STATE="state", K_CANCELLING="cancelling", K_STAGE="stage";
    static final String STATE_IDLE="idle", STATE_RUNNING="running", STATE_DONE="done";
    private static final String CHANNEL="local_crop";
    private static final int NOTIFICATION=4926;

    // All controller state lives on the service main thread; only the crop and cleanup run off-thread.
    private final Handler main=new Handler(Looper.getMainLooper());
    private final Messenger messenger=new Messenger(new Handler(Looper.getMainLooper(),this::handle));
    private Messenger reply;
    private SharedPreferences journal;
    private Bundle spec;
    private boolean recovering,cancelling,success,destroyed;
    private String state=STATE_IDLE, action="", message="";
    private int n,total,startId;
    private long started;
    private Thread worker;

    @Override public void onCreate() {
        super.onCreate();
        journal=getSharedPreferences("cut_job",MODE_PRIVATE);
        if(!journal.contains(K_TREE)) return;
        spec=new Bundle();
        for(String key:new String[]{K_TREE,K_DIR,K_SOURCE,K_STAGE}) spec.putString(key,journal.getString(key,""));
        spec.putInt(K_STRENGTH,journal.getInt(K_STRENGTH,9));
        spec.putInt(K_THREADS,journal.getInt(K_THREADS,CutPool.DEFAULT));
        spec.putBoolean(K_WEBP,journal.getBoolean(K_WEBP,true));
        spec.putBoolean(K_ALTERNATE,journal.getBoolean(K_ALTERNATE,false));
        if(journal.getBoolean(K_STATE,false)) {
            state=STATE_RUNNING; recovering=true; action="正在检查上次中断的裁剪…";
            Bundle abandoned=spec;
            worker=new Thread(()->{
                String text="裁剪进程已中断，任务未完成。可以重试。";
                try {
                    CutJob.cleanAbandoned(getContentResolver(),Uri.parse(abandoned.getString(K_TREE)),
                        abandoned.getString(K_DIR),abandoned.getString(K_STAGE));
                } catch(Exception e) {
                    android.util.Log.w("DiffcutCut","无法清理中断的临时副本",e);
                    text="裁剪进程已中断，可能留有临时副本。可以重试。";
                }
                final String result=text;
                main.post(()->finish(false,result));
            },"crop-recovery");
            worker.start();
        } else {
            state=STATE_DONE; success=journal.getBoolean(K_OK,false);
            message=journal.getString(K_MESSAGE,"");
        }
    }

    private boolean handle(Message msg) {
        if(msg.replyTo!=null) reply=msg.replyTo;
        switch(msg.what) {
            case MSG_QUERY: snapshot(); break;
            case MSG_CANCEL:
                if(STATE_RUNNING.equals(state) && !recovering && !cancelling && worker!=null) {
                    cancelling=true; action="正在取消并清理临时副本…";
                    worker.interrupt(); snapshot();
                }
                break;
            case MSG_CLEAR:
                if(!STATE_RUNNING.equals(state)) {
                    journal.edit().clear().commit(); spec=null; state=STATE_IDLE;
                }
                break;
            default: break;
        }
        return true;
    }

    @Override public IBinder onBind(Intent intent) { return messenger.getBinder(); }

    @Override public int onStartCommand(Intent intent,int flags,int id) {
        startId=id;
        Bundle data=intent==null?null:intent.getExtras();
        if(data!=null) {
            Messenger client=data.getParcelable(K_REPLY);
            if(client!=null) reply=client;
        }
        String source=STATE_RUNNING.equals(state) && spec!=null?spec.getString(K_SOURCE):
            data==null?null:data.getString(K_SOURCE);
        startForeground(NOTIFICATION,notification(source));
        if(STATE_RUNNING.equals(state)) { snapshot(); return START_NOT_STICKY; }
        if(data==null || data.getString(K_TREE)==null || data.getString(K_DIR)==null || source==null) {
            finish(false,"裁剪参数不完整"); return START_NOT_STICKY;
        }
        spec=new Bundle(data); spec.remove(K_REPLY);
        spec.putString(K_STAGE,".dc-"+UUID.randomUUID());
        state=STATE_RUNNING; cancelling=false; success=false;
        action="准备"; message=""; n=total=0; started=SystemClock.uptimeMillis();
        if(!save(true)) {
            finish(false,"无法保存裁剪状态，未开始裁剪。"); return START_NOT_STICKY;
        }
        snapshot();
        final Bundle job=spec;
        worker=new Thread(()->{
            long[] last={0};
            try {
                String result=new CutJob(getContentResolver(),Uri.parse(job.getString(K_TREE)),job.getString(K_DIR),
                    job.getString(K_SOURCE),job.getInt(K_STRENGTH,9),job.getBoolean(K_WEBP,true),
                    job.getInt(K_THREADS,CutPool.DEFAULT),job.getBoolean(K_ALTERNATE,false),job.getString(K_STAGE),
                    (stage,done,steps)->{
                        long now=SystemClock.uptimeMillis();
                        if(now-last[0]<160 && done!=steps) return;
                        last[0]=now;
                        main.post(()->{
                            if(destroyed || spec!=job || !STATE_RUNNING.equals(state) || cancelling) return;
                            action=stage; n=done; total=steps; snapshot();
                        });
                    }).run();
                main.post(()->finish(true,result));
            } catch(Exception | OutOfMemoryError | LinkageError e) {
                android.util.Log.w("DiffcutCut","任务停止",e);
                main.post(()->{
                    String reason=cancelling || e instanceof InterruptedIOException?"裁剪已取消，未发布副本。":
                        e.getMessage()==null?"裁剪失败："+e.getClass().getSimpleName():e.getMessage();
                    finish(false,reason);
                });
            }
        },"crop-worker");
        worker.start();
        return START_NOT_STICKY;
    }

    private Notification notification(String source) {
        NotificationManager manager=getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(CHANNEL,"本地裁剪",NotificationManager.IMPORTANCE_LOW));
        Intent open=new Intent(this,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent pending=PendingIntent.getActivity(this,0,open,PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this,CHANNEL).setSmallIcon(android.R.drawable.stat_notify_sync)
            .setContentTitle("Diffcut Tool 正在裁剪").setContentText(source==null?"本地裁剪":source)
            .setContentIntent(pending).setOngoing(true).setOnlyAlertOnce(true).build();
    }

    private boolean save(boolean running) {
        if(spec==null) return false;
        SharedPreferences.Editor out=journal.edit();
        for(String key:new String[]{K_TREE,K_DIR,K_SOURCE,K_STAGE}) out.putString(key,spec.getString(key));
        return out.putInt(K_STRENGTH,spec.getInt(K_STRENGTH,9)).putInt(K_THREADS,spec.getInt(K_THREADS,CutPool.DEFAULT))
            .putBoolean(K_WEBP,spec.getBoolean(K_WEBP,true)).putBoolean(K_ALTERNATE,spec.getBoolean(K_ALTERNATE,false))
            .putBoolean(K_STATE,running).putBoolean(K_OK,success).putString(K_MESSAGE,message).commit();
    }

    private void finish(boolean ok,String text) {
        if(destroyed) return;
        success=ok; message=text; state=STATE_DONE;
        cancelling=recovering=false; worker=null;
        if(!save(false)) android.util.Log.w("DiffcutCut","未保存裁剪结果");
        snapshot();
        if(startId!=0) {
            stopForeground(STOP_FOREGROUND_REMOVE); stopSelf(startId); startId=0;
        }
    }

    private void snapshot() {
        if(reply==null) return;
        Message msg=Message.obtain(null,MSG_STATE,n,total);
        Bundle data=spec==null?new Bundle():new Bundle(spec);
        data.remove(K_STAGE);
        data.putString(K_STATE,state); data.putString(K_ACTION,action); data.putString(K_MESSAGE,message);
        data.putLong(K_STARTED,started); data.putBoolean(K_OK,success); data.putBoolean(K_CANCELLING,cancelling||recovering);
        msg.setData(data);
        try { reply.send(msg); }
        catch(RemoteException | RuntimeException e) { reply=null; }
    }

    @Override public void onDestroy() {
        destroyed=true;
        if(worker!=null && !recovering) worker.interrupt();
        super.onDestroy();
    }
}
