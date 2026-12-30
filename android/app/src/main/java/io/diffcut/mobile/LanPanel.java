package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.os.*;
import android.widget.*;
import android.view.*;
import java.util.*;
import org.json.*;
import java.util.concurrent.*;

final class LanPanel {
    private final Activity a;
    private final Runnable done;
    private final Handler ui=new Handler(Looper.getMainLooper());
    private final ExecutorService pool=Executors.newFixedThreadPool(2);
    private final Map<String,LanLink.PC> pcs=new LinkedHashMap<>();
    private final SharedPreferences prefs;
    private AlertDialog dialog;
    private LinearLayout list;
    private TextView status;
    private Button fast;
    private String tree,folder;
    private int generation;
    private boolean searching,pairing;
    private boolean watching,checkingInbox,asking;
    private long nextInbox;
    private final LanInbox inbox=new LanInbox();
    private String lastOffer="";
    private void checkInbox(){
        long now=SystemClock.elapsedRealtime();
        if(!watching||checkingInbox||asking||pairing||now<nextInbox||pool.isShutdown())return;
        nextInbox=now+3500;
        SharedPreferences workspace=a.getSharedPreferences("workspace",0);
        String target=workspace.getString("tree",null);if(target==null||target.isEmpty())return;
        checkingInbox=true;
        pool.execute(()->{
            Intent offer=inbox.poll(a,target);
            ui.post(()->{
                checkingInbox=false;
                if(offer==null||!watching||a.isFinishing()||a.isDestroyed()||!target.equals(workspace.getString("tree",null)))return;
                String id=offer.getStringExtra("offer"),pin=offer.getStringExtra("pin");
                if(!prefs.contains(pin)||id.equals(lastOffer))return;
                JSONArray rows=LanService.rows(a,"jobs");
                for(int i=0;i<rows.length();i++)if(id.equals(rows.optJSONObject(i).optString("offer")))return;
                asking=true;
                new AlertDialog.Builder(a).setTitle("接收电脑发来的游戏？")
                    .setMessage(prefs.getString("name:"+pin,"已绑定电脑")+"  ·  "+SizeFormat.bytes(Long.parseLong(offer.getStringExtra("bytes")))+"\n「"+offer.getStringExtra("folder")+"」\n\n校验通过后添加到当前游戏库，不覆盖同名游戏。")
                    .setCancelable(false).setNegativeButton("拒绝",(d,i)->{lastOffer=id;pool.execute(()->LanInbox.reply(a,offer,"DECLINE"));})
                    .setPositiveButton("接收并入库",(d,i)->{if(launch(offer))lastOffer=id;})
                    .setOnDismissListener(d->asking=false).show();
            });
        });
    }
    private final Runnable ticker=new Runnable(){
        public void run(){
            if(a.isDestroyed())return;
            checkInbox();
            if(LanService.takeResult(a))done.run();
            if(dialog!=null && dialog.isShowing()){
                status.setText(LanService.status(a));
                dialog.getButton(-3).setEnabled(LanService.busy());
            }
            if(watching)ui.postDelayed(this,1000);
        }
    };
    LanPanel(Activity a,Runnable done){this.a=a;this.done=done;prefs=LanLink.prefs(a);}
    void resume(){pause();watching=true;ui.post(ticker);updateMode();}
    private void updateMode(){
        if(fast!=null)fast.setText(LanFiles.enabled()?"高速读写已开 · 管理":"开启高速读写");
    }
    private void access(){
        new AlertDialog.Builder(a).setTitle("高速读写 · 可选")
            .setMessage("系统的“所有文件访问权限”覆盖整个共享存储。局域网裁剪只直接读取已选中的内部存储游戏目录，回传仅直接写入新建的临时副本，校验后再发布。不开启也可以使用普通模式。")
            .setNegativeButton("返回",null).setPositiveButton("前往系统设置",(d,i)->{
                try{a.startActivity(new Intent(android.provider.Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                    android.net.Uri.parse("package:"+a.getPackageName())));}
                catch(ActivityNotFoundException e){Toast.makeText(a,"此设备不支持该设置，请继续使用普通模式",Toast.LENGTH_LONG).show();}
            }).show();
    }
    private boolean launch(Intent job){
        if(Build.VERSION.SDK_INT>=33 && a.checkSelfPermission("android.permission.POST_NOTIFICATIONS")!=0)
            a.requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"},482);
        try{a.startForegroundService(job);return true;}catch(Exception e){Toast.makeText(a,"后台服务启动失败："+e.getMessage(),Toast.LENGTH_LONG).show();return false;}
    }
    private void queue(){
        LinearLayout body=new LinearLayout(a);body.setOrientation(LinearLayout.VERTICAL);
        ScrollView scroll=new ScrollView(a);scroll.addView(body);
        AlertDialog view=new AlertDialog.Builder(a).setTitle("任务队列 · 分阶段并行").setView(scroll).setPositiveButton("关闭",null).show();
        JSONArray jobs=LanService.rows(a,"jobs"),history=LanService.rows(a,"history");
        if(jobs.length()>0&&!LanService.busy()){
            Button resume=new Button(a);resume.setText("恢复队列（中断项从头开始）");body.addView(resume);
            resume.setOnClickListener(v->{view.dismiss();launch(new Intent(a,LanService.class));});
        }
        for(int i=0;i<jobs.length();i++){
            JSONObject row=jobs.optJSONObject(i);String id=row.optString("id");String detail=LanService.detail(id);boolean now=detail!=null;
            Button b=new Button(a);b.setAllCaps(false);body.addView(b);
            b.setText((i+1)+". "+row.optString("folder")+(row.optBoolean("bench")?" · 测速":"")+(now?" · "+detail+" · 取消此项":" · 等待中 · 移除"));
            b.setOnClickListener(v->{if(now){LanService.cancel(id);}else if(LanService.removeWaiting(a,id)&&row.has("offer"))pool.execute(()->LanInbox.reply(a,LanService.restore(a,row),"DECLINE"));view.dismiss();queue();});
        }
        TextView recent=new TextView(a);recent.setPadding(40,16,40,16);recent.setText(history.length()==0?"暂无历史记录":"最近完成和失败的任务");body.addView(recent);
        for(int i=history.length()-1;i>=0;i--){
            JSONObject row=history.optJSONObject(i);Button b=new Button(a);b.setAllCaps(false);boolean ok=row.optBoolean("ok");
            b.setText(row.optString("folder")+" · "+row.optString("result")+(ok?"":row.has("offer")?" · 请在电脑重新发送":" · 点击重新排队"));body.addView(b);
            if(!ok&&!row.has("offer"))b.setOnClickListener(v->{view.dismiss();launch(LanService.restore(a,row));});
        }
    }
    private void benchmark(){
        new AlertDialog.Builder(a).setTitle("本机 STORE 测速")
            .setMessage("完整打包「"+folder+"」，计入扫描、校验计算和落盘。需要约一份游戏大小的临时空间，完成后自动删除。不连接电脑，不发送文件。")
            .setNegativeButton("取消",null).setPositiveButton("开始测速",(d,i)->launch(new Intent(a,LanService.class)
                .setAction("benchmark").putExtra("tree",tree).putExtra("folder",folder))).show();
    }
    void pause(){watching=false;ui.removeCallbacks(ticker);}
    void close(){pause();generation++;pool.shutdownNow();}
    void show(String tree,String folder){
        this.tree=tree;this.folder=folder;
        LinearLayout box=new LinearLayout(a);box.setOrientation(LinearLayout.VERTICAL);
        status=new TextView(a);status.setPadding(40,12,40,12);box.addView(status);
        status.setText(LanService.status(a));
        Button queue=new Button(a);queue.setText("任务队列 · 移除等待项 / 重试失败项");queue.setOnClickListener(v->queue());box.addView(queue);
        list=new LinearLayout(a);list.setOrientation(LinearLayout.VERTICAL);
        ScrollView scroll=new ScrollView(a);scroll.addView(list);box.addView(scroll);
        dialog=new AlertDialog.Builder(a).setTitle(folder==null?"局域网裁剪":"发送到电脑 · "+folder)
            .setView(box).setNegativeButton("关闭",null).setPositiveButton("重新查找",null).setNeutralButton("取消当前",null).show();
        dialog.getButton(-1).setOnClickListener(v->scan());
        dialog.getButton(-3).setEnabled(LanService.busy());
        dialog.getButton(-3).setOnClickListener(v->LanService.cancel());
        dialog.setOnDismissListener(d->generation++);
        scan();
    }
    private void scan(){
        int id=++generation;pcs.clear();searching=true;render();
        pool.execute(()->{
            try{LanLink.find(pc->ui.post(()->{
                if(id==generation){LanLink.PC old=pcs.get(pc.pin);if(old==null)pcs.put(pc.pin,pc);else old.routes.add(pc.host);render();}
            }));}catch(Exception ignored){}
            ui.post(()->{if(id==generation){searching=false;render();}});
        });
    }
    private void label(String text){
        TextView t=new TextView(a);t.setText(text);t.setPadding(40,14,32,14);list.addView(t);
    }
    private void render(){
        if(a.isDestroyed())return;
        list.removeAllViews();
        if(folder!=null){
            LinearLayout options=new LinearLayout(a);
            if(Build.VERSION.SDK_INT>=30 && android.provider.DocumentsContract.getTreeDocumentId(android.net.Uri.parse(tree)).startsWith("primary:")){
                fast=new Button(a);updateMode();fast.setOnClickListener(v->access());
                options.addView(fast,new LinearLayout.LayoutParams(0,-2,1));
            }
            Button test=new Button(a);test.setText("本机打包测速");test.setOnClickListener(v->benchmark());
            options.addView(test,new LinearLayout.LayoutParams(0,-2,1));list.addView(options);
        }
        label(searching?"正在查找 USB 与局域网电脑…":pcs.isEmpty()?"未发现电脑。请打开 PC 端 DCTool，检查网络，或检查电脑端 CUT4 的 USB 连接。":"单线时请检查电脑端是否为 CUT4、USB 调试是否已连接。未绑定请先配对。");
        for(LanLink.PC pc:pcs.values()){
            boolean bound=prefs.contains(pc.pin);
            Button b=new Button(a);b.setAllCaps(false);
            b.setText(pc.name+"  ·  "+pc.info()+"  ·  "+pc.pin.substring(0,8)+"\n"+(bound?folder==null?"已绑定 · 管理":"已绑定 · 加入裁剪队列":"未绑定 · 请求绑定"));
            b.setOnClickListener(v->{if(!bound)pair(pc);else if(folder!=null)send(pc);else forget(pc.pin);});
            b.setOnLongClickListener(v->{if(bound)forget(pc.pin);return true;});
            list.addView(b);
        }
        for(String pin:prefs.getAll().keySet())if(pin.length()==64&&!pcs.containsKey(pin)){
            Button b=new Button(a);b.setAllCaps(false);
            b.setText(prefs.getString("name:"+pin,"电脑")+" · 离线 · 管理绑定");
            b.setOnClickListener(v->forget(pin));list.addView(b);
        }
    }
    private void forget(String pin){
        new AlertDialog.Builder(a).setTitle("移除此电脑的本地绑定？").setMessage("下次使用需重新确认。电脑端可在「局域网裁剪」中撤销授权。")
            .setPositiveButton("移除",(d,i)->{prefs.edit().remove(pin).remove("name:"+pin).apply();render();}).setNegativeButton("取消",null).show();
    }
    private void pair(LanLink.PC pc){
        if(pairing)return;pairing=true;
        AlertDialog wait=new AlertDialog.Builder(a).setTitle("等待 "+pc.name+" 确认")
            .setMessage("请在电脑端点击「允许绑定」。45 秒内未确认会自动取消。").setCancelable(false).show();
        pool.execute(()->{
            String error=null;
            try(LanLink link=new LanLink(pc.host,pc.pin)){link.pair(a,pc);}
            catch(Exception e){error="未绑定："+e.getMessage();}
            String message=error;
            ui.post(()->{
                pairing=false;inbox.changed();nextInbox=0;if(a.isDestroyed()||a.isFinishing())return;
                wait.dismiss();render();
                Toast.makeText(a,message==null?"绑定成功":message,Toast.LENGTH_LONG).show();
                if(message==null && folder!=null && dialog.isShowing())send(pc);
            });
        });
    }
    private void send(LanLink.PC pc){
        new AlertDialog.Builder(a).setTitle("发送到 "+pc.name+"？")
            .setMessage("可用线路自动聚合，单线时直接发送。将发送「"+folder+"」游戏目录（含目录内存档），完成后在原目录旁生成 -Delta-PC 副本，不覆盖原版。可切换到其他应用。")
            .setNegativeButton("取消",null).setPositiveButton("加入队列",(d,i)->{
                launch(new Intent(a,LanService.class).putExtra("tree",tree).putExtra("folder",folder).putExtra("host",pc.destinations()).putExtra("pin",pc.pin));
            }).show();
    }
}
