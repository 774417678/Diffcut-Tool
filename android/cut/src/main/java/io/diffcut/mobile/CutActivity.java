package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.net.Uri;
import android.os.*;
import android.provider.DocumentsContract;
import android.view.*;
import android.widget.*;
import java.io.*;

/** Invoked explicitly for result by the same-signer player. No launcher, network or all-files permission. */
public final class CutActivity extends Activity {
    private String source;
    private Uri tree;
    private Button start,back;
    private TextView status;
    private CheckBox webp,alternate;
    private Spinner level,threads;
    private ProgressBar bar;
    private Thread worker;
    private long last,started;
    private boolean cancelling;
    private boolean success;
    private int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private TextView label(LinearLayout box,String text,int size,int color) {
        TextView v=new TextView(this);v.setText(text);v.setTextSize(size);v.setTextColor(color);
        v.setPadding(0,dp(4),0,dp(6));box.addView(v);return v;
    }
    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        source=getIntent().getStringExtra("source");
        if(!"io.diffcut.mobile".equals(getCallingPackage()) || source==null ||
           getPackageManager().checkSignatures(getPackageName(),getCallingPackage())!=PackageManager.SIGNATURE_MATCH) {finish();return;}
        for(UriPermission grant:getContentResolver().getPersistedUriPermissions()) {
            if(grant.isWritePermission() && grant.isReadPermission())tree=grant.getUri();
        }
        ScrollView scroll=new ScrollView(this);scroll.setFillViewport(true);scroll.setBackgroundColor(0xfff6f5fc);
        LinearLayout box=new LinearLayout(this);box.setOrientation(LinearLayout.VERTICAL);box.setGravity(Gravity.CENTER_VERTICAL);
        box.setPadding(dp(28),dp(14),dp(28),dp(14));scroll.addView(box);setContentView(scroll);
        label(box,"DIFFCUT     /     RPG CUT   1.1.1",12,0xff704ab0);
        label(box,"本地裁剪   ·   "+source,22,0xff27203b).setTypeface(Typeface.DEFAULT_BOLD);
        TextView destination=label(box,"新副本：game / "+source+"-Delta\n原版不变，存档与按键按目录隔离。请预留一份副本的空间，完成前保持此页面打开。",15,0xff645878);
        HorizontalScrollView optionScroll=new HorizontalScrollView(this);box.addView(optionScroll);
        LinearLayout options=new LinearLayout(this);optionScroll.addView(options);options.setGravity(Gravity.CENTER_VERTICAL);
        label(options,"工作线程",15,0xff27203b);threads=new Spinner(this);
        String[] counts=new String[CutPool.MAX];
        for(int i=0;i<counts.length;i++)counts[i]=(i+1)+(i+1==CutPool.DEFAULT?" · 默认":"");
        threads.setAdapter(new ArrayAdapter<>(this,android.R.layout.simple_spinner_dropdown_item,counts));
        SharedPreferences prefs=getSharedPreferences("cut",MODE_PRIVATE);
        threads.setSelection(Math.max(0,Math.min(counts.length-1,prefs.getInt("threads",CutPool.DEFAULT)-1)));
        options.addView(threads);
        label(options,"差分强度",15,0xff27203b);level=new Spinner(this);
        level.setAdapter(new ArrayAdapter<String>(this,android.R.layout.simple_spinner_dropdown_item,new String[]{"9 · 最小优先","6 · 均衡","3 · 较快","1 · 快速"}));
        level.setSelection(Math.max(0,Math.min(3,prefs.getInt("level",0))));options.addView(level);webp=new CheckBox(this);webp.setText("无损 WebP");webp.setChecked(prefs.getBoolean("webp",true));options.addView(webp);
        alternate=new CheckBox(this);alternate.setText("另存为 -Delta-Android（保留已有副本）");box.addView(alternate);
        String initial=destination.getText().toString();
        alternate.setOnCheckedChangeListener((v,on)->destination.setText(on?initial.replace("-Delta\n","-Delta-Android\n"):initial));
        label(box,"跳过已识别的 Windows 运行组件；图片逐像素校验，可能移除图片文字注释。音频和数据库不变。强制读取 PNG 的插件可能不兼容。",13,0xff746d84);
        bar=new ProgressBar(this,null,android.R.attr.progressBarStyleHorizontal);box.addView(bar,-1,dp(14));
        status=label(box,tree==null?"首次使用请授权内部存储的 DiffcutTool/game。":"已授权 · 全程离线处理",15,0xff704ab0);
        LinearLayout actions=new LinearLayout(this);box.addView(actions);
        back=new Button(this);back.setText("返回游戏库");back.setOnClickListener(v->onBackPressed());actions.addView(back);
        start=new Button(this);start.setText(tree==null?"授权并裁剪":"创建副本");start.setTextColor(Color.WHITE);start.setBackgroundTintList(android.content.res.ColorStateList.valueOf(0xff704ab0));
        start.setOnClickListener(v->confirm());actions.addView(start,new LinearLayout.LayoutParams(0,-2,1));
    }
    private void confirm() {
        new AlertDialog.Builder(this).setTitle("创建独立副本？").setMessage("严禁直接分发裁剪后的 RPG Maker 游戏。此副本仅供 Diffcut Tool 安卓端本机运行，不是 Windows 独立导出。\n\n不会替换原版或覆盖同名目录。")
            .setNegativeButton("取消",null).setPositiveButton("确认裁剪",(d,i)->{
                if(tree==null)startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE)
                    .putExtra(DocumentsContract.EXTRA_INITIAL_URI,DocumentsContract.buildDocumentUri(CutJob.AUTH,CutJob.GAME))
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION),7);
                else begin();
            }).show();
    }
    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if(request!=7||result!=RESULT_OK||data==null||data.getData()==null)return;
        Uri chosen=data.getData();
        try {
            new CutJob(getContentResolver(),chosen,source,9,false,CutPool.DEFAULT,false,this::progress);
            getContentResolver().takePersistableUriPermission(chosen,Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            tree=chosen;begin();
        } catch(Exception e) {status.setText("授权失败，请选内部存储的 DiffcutTool/game 并允许写入。");}
    }
    private void progress(String text,int n,int total) {
        long now=SystemClock.uptimeMillis();if(n!=total && n>1 && now-last<150)return;last=now;
        long seconds=(now-started)/1000;
        String detail=total==0?"…":String.format(java.util.Locale.ROOT,"   %.1f%%   ·   %d / %d 步   ·   已用 %d:%02d",Math.min(n==total?100:99.9,n*100.0/total),n,total,seconds/60,seconds%60);
        runOnUiThread(()->{
            if(isDestroyed()||cancelling||worker==null)return;
            bar.setIndeterminate(total==0);bar.setMax(Math.max(1,total));bar.setProgress(n);
            status.setText(text+detail);
        });
    }
    private void begin() {
        if(worker!=null)return;
        int strength=new int[]{9,6,3,1}[level.getSelectedItemPosition()];boolean convert=webp.isChecked();
        int parallel=threads.getSelectedItemPosition()+1;boolean other=alternate.isChecked();alternate.setEnabled(false);
        getSharedPreferences("cut",MODE_PRIVATE).edit().putInt("threads",parallel).putInt("level",level.getSelectedItemPosition()).putBoolean("webp",convert).apply();
        started=SystemClock.uptimeMillis();last=0;cancelling=false;
        threads.setEnabled(false);start.setText("正在裁剪 · "+parallel+" 线程上限");
        start.setEnabled(false);back.setText("取消裁剪");webp.setEnabled(false);level.setEnabled(false);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        worker=new Thread(()->{
            try {
                String result=new CutJob(getContentResolver(),tree,source,strength,convert,parallel,other,this::progress).run();
                runOnUiThread(()->done(result,true));
            } catch(Exception | OutOfMemoryError | LinkageError e) {
                android.util.Log.w("DiffcutCut","任务停止",e);
                String message=e instanceof InterruptedIOException?"已取消":e instanceof OutOfMemoryError?"设备内存不足":e.getMessage();
                runOnUiThread(()->done(message==null?"读取或写入失败，请核对目录权限和剩余空间。":message,false));
            }
        },"RPG-Cut");worker.start();
    }
    private void done(String message,boolean ok) {
        worker=null;if(isDestroyed())return;
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        threads.setEnabled(!ok);
        long seconds=(SystemClock.uptimeMillis()-started)/1000;
        if(ok)message+=String.format(java.util.Locale.ROOT,"   ·   耗时 %d:%02d",seconds/60,seconds%60);
        success=ok;status.setText(message);bar.setIndeterminate(false);bar.setProgress(ok?bar.getMax():0);
        back.setEnabled(true);back.setText("返回游戏库");start.setEnabled(!ok);start.setText(ok?"已完成":"重试");
        alternate.setEnabled(!ok);webp.setEnabled(!ok);level.setEnabled(!ok);
        if(ok)setResult(RESULT_OK);
    }
    @Override public void onBackPressed() {
        if(worker==null) { if(success)setResult(RESULT_OK);finish();return; }
        cancelling=true;worker.interrupt();back.setEnabled(false);status.setText("正在取消并清理临时副本…");
    }
    @Override protected void onDestroy() {if(worker!=null)worker.interrupt();super.onDestroy();}
}
