package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import android.provider.DocumentsContract;
import java.io.*;
import java.security.MessageDigest;
import java.util.*;
import org.json.*;
import android.widget.Toast;

public final class LanService extends Service {
    private static final int ID=48427;
    private static final String CHANNEL="lan-cut";
    private static final java.util.concurrent.CopyOnWriteArrayList<Job> active=new java.util.concurrent.CopyOnWriteArrayList<>();
    private final LanStages stages=new LanStages();
    private int latest;
    private final Handler ui=new Handler(Looper.getMainLooper());
    private static Job find(String id){for(Job j:active)if(j.id.equals(id))return j;return null;}
    static String activeId(){for(Job j:active)return j.id;return "";}
    static String detail(String id){Job j=find(id);return j==null?null:j.live;}
    // Queue and history mutations are serialized on the service/UI main looper.
    static JSONArray rows(Context a,String key){
        try{return new JSONArray(store(a).getString(key,"[]"));}
        catch(JSONException e){throw new IllegalStateException("队列记录损坏",e);}
    }
    static boolean removeWaiting(Context a,String id){
        JSONArray jobs=rows(a,"jobs");
        for(int i=0;i<jobs.length();i++)if(find(id)==null&&id.equals(jobs.optJSONObject(i).optString("id"))){
            jobs.remove(i);return store(a).edit().putString("jobs",jobs.toString()).commit();
        }return false;
    }
    static Intent restore(Context a,JSONObject item){
        Intent j=new Intent(a,LanService.class);
        for(String k:new String[]{"tree","folder","host","pin","offer","bytes","id"})if(item.has(k))j.putExtra(k,item.optString(k));
        if(item.optBoolean("bench"))j.setAction("benchmark");return j;
    }
    private void enqueue(Intent j)throws JSONException{
        JSONArray jobs=rows(this,"jobs");
        for(int i=0;i<jobs.length();i++){
            JSONObject old=jobs.getJSONObject(i);
            if(old.optString("offer").equals(j.getStringExtra("offer")==null?"":j.getStringExtra("offer"))&&old.getString("tree").equals(j.getStringExtra("tree"))&&old.getString("folder").equalsIgnoreCase(j.getStringExtra("folder"))&&old.optBoolean("bench")=="benchmark".equals(j.getAction())){
                Toast.makeText(this,"该任务已在队列中",Toast.LENGTH_SHORT).show();return;
            }
        }
        JSONObject row=new JSONObject().put("id",UUID.randomUUID().toString()).put("bench","benchmark".equals(j.getAction()));
        for(String k:new String[]{"tree","folder","host","pin","offer","bytes"})row.put(k,j.getStringExtra(k));
        jobs.put(row);
        if(!store(this).edit().putString("jobs",jobs.toString()).commit())throw new JSONException("无法保存队列");
        Toast.makeText(this,jobs.length()==1?"任务已开始":"已加入队列 · 第 "+jobs.length()+" 项",Toast.LENGTH_SHORT).show();
    }
    static boolean busy(){return !active.isEmpty();}
    static void cancel(){cancel(activeId());}
    static void cancel(String id){Job j=find(id);if(j!=null)j.stop();}
    private static SharedPreferences store(Context a){return a.getSharedPreferences("lan-task",0);}
    static boolean takeResult(Context a){
        if(!store(a).getBoolean("rescan",false))return false;
        store(a).edit().remove("rescan").apply();return true;
    }
    static String status(Context a){
        int n=rows(a,"jobs").length();StringBuilder text=new StringBuilder();int count=0;
        for(Job j:active){if(count++>0)text.append("\n");text.append(j.name).append(" · ").append(j.live);}
        if(count>0)return text+(n>count?"\n等待 "+(n-count)+" 项":"");
        return n>0?"有 "+n+" 项待恢复，点击任务队列继续。":store(a).getString("last","任务可在后台运行，原游戏保持不变。");
    }
    @Override public IBinder onBind(Intent intent){return null;}
    @Override public void onCreate(){
        super.onCreate();
        getSystemService(NotificationManager.class).createNotificationChannel(new NotificationChannel(CHANNEL,"局域网裁剪",NotificationManager.IMPORTANCE_LOW));
    }
    private Notification note(String text,boolean ongoing){
        PendingIntent open=PendingIntent.getActivity(this,ID,new Intent(this,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP|Intent.FLAG_ACTIVITY_CLEAR_TOP),PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b=new Notification.Builder(this,CHANNEL).setContentTitle("DCTool · 游戏传输与裁剪").setContentText(text)
            .setSmallIcon(android.R.drawable.stat_sys_upload).setOngoing(ongoing).setOnlyAlertOnce(true).setContentIntent(open).setAutoCancel(!ongoing);
        b.setStyle(new Notification.BigTextStyle().bigText(text));
        if(ongoing)b.addAction(new Notification.Action.Builder(null,"取消当前",PendingIntent.getService(this,ID,
            new Intent(this,LanService.class).setAction("cancel").setData(Uri.parse("diffcut:job/"+activeId())),PendingIntent.FLAG_IMMUTABLE)).build());
        return b.build();
    }
    @Override public int onStartCommand(Intent job,int flags,int startId){
        latest=startId;
        if(job!=null&&"cancel".equals(job.getAction())){
            if(busy()&&("diffcut:job/"+activeId()).equals(job.getDataString()))cancel();
            if(!busy())stopSelf(startId);return busy()?START_STICKY:START_NOT_STICKY;
        }
        if(!busy())startForeground(ID,note("正在读取任务队列",true));
        if(job!=null&&job.hasExtra("folder"))try{enqueue(job);}catch(JSONException e){Toast.makeText(this,e.getMessage(),Toast.LENGTH_LONG).show();}
        next();return busy()?START_STICKY:START_NOT_STICKY;
    }
    private void next(){
        JSONArray jobs=rows(this,"jobs");
        if(jobs.length()==0&&!busy()){stopForeground(STOP_FOREGROUND_REMOVE);stopSelfResult(latest);return;}
        for(int i=0;i<jobs.length();i++){
            JSONObject item=jobs.optJSONObject(i);String id=item.optString("id");if(find(id)!=null)continue;
            if(!(item.has("offer")?stages.addDownload(id):stages.add(id)))continue;
            Job j=new Job(restore(this,item));active.add(j);j.worker.start();
        }
        if(busy())startForeground(ID,note(status(this),true));
    }
    private void finishJob(Job job,String message,boolean ok){
        String id=job.id;if(!active.remove(job))return;stages.finish(id);
        JSONArray jobs=rows(this,"jobs"),history=rows(this,"history");
        for(int i=0;i<jobs.length();i++)if(id.equals(jobs.optJSONObject(i).optString("id"))){
            JSONObject item=jobs.optJSONObject(i);jobs.remove(i);
            try{item.put("result",message).put("ok",ok).put("time",System.currentTimeMillis());}catch(JSONException impossible){throw new AssertionError(impossible);}
            history.put(item);while(history.length()>40)history.remove(0);break;
        }
        store(this).edit().putString("jobs",jobs.toString()).putString("history",history.toString()).putString("last",message).commit();
        getSystemService(NotificationManager.class).notify(ID+1,note(job.name+" · "+message,false));
        android.util.Log.i("DCToolLan",id+" "+(ok?"completed":"stopped"));next();
    }
    private final class Job {
        final String id,name;final Thread worker;
        volatile boolean cancelling;volatile LanPipe link;volatile LanLink incoming;volatile String live="准备中";
        String phase="";long last,stamp,position;
        Job(Intent intent){id=intent.getStringExtra("id");name=intent.getStringExtra("folder");worker=new Thread(()->run(intent),"lan-"+id);}
        void stop(){cancelling=true;worker.interrupt();LanLink l=incoming;if(l!=null)new Thread(()->{try{l.close();}catch(IOException ignored){}}).start();LanPipe c=link;if(c!=null)new Thread(c::close).start();}
        void advance(int step,LanPipe c)throws Exception{
            check();while(!stages.enter(id,step,5000)){check();if(step==LanStages.DOWNLOAD && c!=null && c.pipelined)c.control("HOLD");}
            check();ui.post(LanService.this::next);
        }
    private void progress(String name,long n,long total){
        long now=SystemClock.elapsedRealtime();
        if(name.equals(phase) && now-last<600)return;
        boolean bytes=name.startsWith("打包上传")||name.startsWith("回传")||name.startsWith("接收游戏");
        String speed=bytes && phase.equals(name) && now>stamp?String.format(Locale.ROOT," · %.1f MB/s (%.0f Mbps)",(n-position)/1000.0/(now-stamp),(n-position)*.008/(now-stamp)):"";
        stamp=now;position=n;last=now;phase=name;live=name+(total>0?" · "+(n*100/total)+"%":"")+speed;
        ui.post(()->{if(find(id)==this)getSystemService(NotificationManager.class).notify(ID,note(status(LanService.this),true));});
    }
    private LanPipe connect(String host,String pin,String token,long bytes)throws Exception{
        for(int attempt=0;;attempt++){
            check();LanPipe pipe=new LanPipe(host,pin);link=pipe;
            try{check();pipe.connect(token,bytes,true);return pipe;}
            catch(Exception e){pipe.close();link=null;if(!(e instanceof LanLink.Busy)||attempt>=15)throw e;
                progress("电脑忙，等待重试 "+(attempt+1)+"/15",0,0);Thread.sleep(2000);}
        }
    }
    private void run(Intent job){
        PowerManager.WakeLock lock=getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK,"Diffcut:LanCut");
        String id=job.getStringExtra("id");File zip=new File(getCacheDir(),"lan-"+id+".zip");
        String result="未完成";boolean success=false;
        SharedPreferences prefs=store(LanService.this);
        try{
            lock.acquire(6*3600*1000L);
            boolean bench="benchmark".equals(job.getAction());
            String pin=job.getStringExtra("pin"),host=job.getStringExtra("host"),token=bench?null:LanLink.prefs(LanService.this).getString(pin,null);
            if(!bench && token==null)throw new IOException("请先绑定电脑");
            Uri tree=Uri.parse(job.getStringExtra("tree"));
            String dir=DocumentsContract.getTreeDocumentId(tree),stage=".dc-"+UUID.randomUUID();
            CutJob task=new CutJob(getContentResolver(),tree,dir,job.getStringExtra("folder"),3,true,1,false,stage,this::progress);

            if(zip.exists()&&!zip.delete())throw new IOException("旧缓存占用中");
            long start=SystemClock.elapsedRealtime();
            if(job.hasExtra("offer")){
                long size=Long.parseLong(job.getStringExtra("bytes"));
                task.prepareIncoming(size);progress("等待接收游戏",0,0);advance(LanStages.DOWNLOAD,null);
                if(size<22||size>LanLink.MAX||getCacheDir().getUsableSpace()<size+(64L<<20))throw new IOException("接收空间不足或文件过大");
                try(LanLink c=new LanLink(host,pin)){
                    incoming=c;check();LanInbox.download(c,token,job.getStringExtra("offer"),size,zip,(n,t)->progress("接收游戏",n,t));
                }finally{incoming=null;}
            }else{
            LanStore upload=task.planLan(bench);check();
            String mode=task.fastRead?"高速":"普通";
            if(bench){
                if(getCacheDir().getUsableSpace()<upload.length()+(64L<<20))throw new IOException("本机测速临时空间不足");
                MessageDigest hash=MessageDigest.getInstance("SHA-256");
                long scanned=SystemClock.elapsedRealtime();
                try(FileOutputStream file=new FileOutputStream(zip)){
                    upload.write(new java.security.DigestOutputStream(file,hash),(n,t)->progress(mode+" · STORE 测速",n,t));
                    file.getFD().sync();
                }
                hash.digest();
                long elapsed=SystemClock.elapsedRealtime()-start;
                if(zip.length()!=upload.length())throw new IOException("测速包长度异常");
                result=String.format(Locale.ROOT,"%s读取 · %.2f 秒（扫描 %.2f 秒） · %.1f MB/s · %s",mode,elapsed/1000.,(scanned-start)/1000.,upload.length()/1000./Math.max(1,elapsed),elapsed<=8000?"达到 8 秒目标":"超过 8 秒");
                success=true;
            }else{
            progress("检测 USB 和局域网",0,0);host=LanLink.resolve(pin,host);check();
            progress("连接电脑",0,0);
            try(LanPipe c=connect(host,pin,token,upload.length())){
                String up="打包上传 · "+mode+"读取 · ";
                progress(up+c.mode(),0,upload.length());
                c.upload(upload,(n,total)->progress(up+c.mode(),n,total));
                String s=c.line();
                if(c.pipelined && s.equals("WORK"))advance(LanStages.WORK,c);
                while(s.equals("WORK")){check();progress((c.pipelined?"电脑裁剪队列 · ":"旧版电脑 · 等待裁剪 · ")+c.mode(),0,0);s=c.line();}
                if(!s.startsWith("RESULT "))throw new IOException("回传响应错误");
                progress("等待回传",0,0);advance(LanStages.DOWNLOAD,c);
                long size=Long.parseLong(s.substring(7));
                if(size<22||size>LanLink.MAX||getCacheDir().getUsableSpace()<size+(32L<<20))throw new IOException("回传文件过大或空间不足");
                if(c.pipelined)c.control("PULL");
                try(OutputStream out=new FileOutputStream(zip)){
                    progress("回传 · "+c.mode(),0,size);c.download(out,size,(n,total)->progress("回传 · "+c.mode(),n,total));
                }
            }finally{link=null;}
            }}
            if(!bench){
            check();
            progress("等待解压",0,0);advance(LanStages.EXTRACT,null);
            if(prefs.contains("stage")){
                Uri old=Uri.parse(prefs.getString("tree",""));
                CutJob.cleanAbandoned(getContentResolver(),old,DocumentsContract.getTreeDocumentId(old),prefs.getString("stage",""));
                prefs.edit().remove("stage").remove("tree").commit();
            }
            if(!prefs.edit().putString("stage",stage).putString("tree",tree.toString()).commit())throw new IOException("保存临时记录失败");
            long unpackStart=SystemClock.elapsedRealtime();
            result=task.unpackLan(zip)+String.format(Locale.ROOT," · 解压 %.2f 秒",(SystemClock.elapsedRealtime()-unpackStart)/1000.0);success=true;
            prefs.edit().remove("stage").remove("tree").putBoolean("rescan",true).commit();
            }
        }catch(Exception e){
            result=cancelling||e instanceof InterruptedException||Thread.currentThread().isInterrupted()?"已取消":"未完成 · "+phase+"："+(e instanceof java.net.SocketException?"线路中断（"+e.getMessage()+"）":e.getMessage()==null?e.getClass().getSimpleName():e.getMessage());
            android.util.Log.w("DCToolLan",result,e);
        }finally{zip.delete();if(lock.isHeld())lock.release();}
        if(job.hasExtra("offer")){
            final boolean imported=success;
            new Thread(()->LanInbox.reply(LanService.this,job,imported?"IMPORTED":cancelling?"DECLINE":"FAILED"),"lan-receipt").start();
        }
        final String message=result;final boolean ok=success;
        new Handler(getMainLooper()).post(()->finishJob(this,message,ok));
    }
    private void check()throws InterruptedIOException{if(cancelling||Thread.currentThread().isInterrupted())throw new InterruptedIOException();}
}
}
