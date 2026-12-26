package io.diffcut.mobile;

import android.app.*;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.view.*;
import android.webkit.*;
import android.widget.*;
import android.content.Intent;

public final class PlayerActivity extends Activity {
    private FrameLayout layout;
    private WebView web;
    private GamePad pad;
    private ToolsPanel toolsPanel;
    private LinkedSaves saves;
    private boolean saveNotice;
    private String id;
    private int keySize;
    int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private void immersive() {
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY|View.SYSTEM_UI_FLAG_FULLSCREEN|
            View.SYSTEM_UI_FLAG_HIDE_NAVIGATION|View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION|View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
    }
    @Override public void onWindowFocusChanged(boolean focus) { super.onWindowFocusChanged(focus); if(focus) immersive(); else releaseKeys(); }
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state); immersive();
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        layout=new FrameLayout(this); layout.setBackgroundColor(Color.BLACK); layout.setMotionEventSplittingEnabled(true); setContentView(layout);
        ProgressBar p=new ProgressBar(this); layout.addView(p,new FrameLayout.LayoutParams(-2,-2,Gravity.CENTER));
        id=getIntent().getStringExtra("id");
        if(id==null || !id.matches("[0-9a-f]{32}")) { finish(); return; }
        new Thread(()->{
            try {
                GameTree tree=new GameTree(this,Uri.parse(getIntent().getStringExtra("tree")));
                tree.mountExe(getIntent().getStringExtra("exe"));
                String host="g"+id+".diffcut.invalid";
                LinkedSaves link=tree.linkedSaves(message->runOnUiThread(()->{
                    if(!isFinishing()&&!isDestroyed() && !saveNotice) {
                        saveNotice=true;
                        Toast.makeText(this,message,Toast.LENGTH_LONG).show();
                        layout.postDelayed(()->saveNotice=false,4500);
                    }
                }));
                android.content.SharedPreferences perf=getSharedPreferences("workspace",MODE_PRIVATE);
                int workers=MainActivity.deltaWorkers(perf);
                GameClient client=new GameClient(tree,host,getAssets(),link!=null,true,workers,perf.getBoolean("deltaRgba",false),perf.getBoolean("largeTextures",true));
                runOnUiThread(()->{ if(!isFinishing()&&!isDestroyed()) {
                    saves=link;
                    if(link!=null) start(client,host);
                    else new AlertDialog.Builder(this).setTitle("游戏目录尚未授权写入")
                        .setMessage("要将游戏存档同步到 save，请返回游戏库，在「设置 → 游戏库与维护 → 目录与存档授权」中重新授权游戏库目录。继续以旧模式启动时，本次存档仅保留在应用内。")
                        .setPositiveButton("返回游戏库",(d,i)->finish())
                        .setNegativeButton("用旧模式启动",(d,i)->start(client,host))
                        .setOnCancelListener(d->finish()).show();
                } });
            } catch(Exception e) {
                android.util.Log.e("Diffcut","Mount failed",e);
                runOnUiThread(()->{ if(!isFinishing()&&!isDestroyed()) {
                    Toast.makeText(this,"无法加载，请检查目录授权及差分索引："+e.getMessage(),Toast.LENGTH_LONG).show(); finish();
                }});
            }
        },"mount-game").start();
    }
    private void start(GameClient client,String host) {
        layout.removeAllViews();
        android.webkit.ServiceWorkerController.getInstance().getServiceWorkerWebSettings().setBlockNetworkLoads(true);
        web=new WebView(this); layout.addView(web,new FrameLayout.LayoutParams(-1,-1));
        web.setBackgroundColor(Color.BLACK);
        WebSettings s=web.getSettings();
        s.setAllowFileAccess(false); s.setAllowContentAccess(false); s.setBlockNetworkLoads(true);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW); s.setGeolocationEnabled(false);
        s.setJavaScriptEnabled(true); s.setDomStorageEnabled(true); s.setDatabaseEnabled(true);
        s.setCacheMode(WebSettings.LOAD_NO_CACHE); s.setMediaPlaybackRequiresUserGesture(false);
        s.setUseWideViewPort(true); s.setLoadWithOverviewMode(true);
        if(saves!=null) web.addJavascriptInterface(saves,"DiffcutSaveFiles");
        web.setWebViewClient(client);
        web.setWebChromeClient(new WebChromeClient(){
            @Override public boolean onConsoleMessage(ConsoleMessage msg){
                if(msg.messageLevel()==ConsoleMessage.MessageLevel.ERROR || msg.message().startsWith("Diffcut "))
                    android.util.Log.i("Diffcut",msg.sourceId()+":"+msg.lineNumber()+" "+msg.message().substring(0,Math.min(300,msg.message().length())));
                return true;
            }
        });
        keySize=Math.min(dp(68),Math.min(getResources().getDisplayMetrics().heightPixels,getResources().getDisplayMetrics().widthPixels)/5);
        FrameLayout layer=new FrameLayout(this);
        layout.addView(layer,new FrameLayout.LayoutParams(-1,-1));
        pad=new GamePad(layer,false,new GamePad.Listener(){
            public void key(int code,boolean down){dispatch(code,down);}
            public void edit(int index) { }
        });
        pad.show(PadConfig.load(this,id));
        TextView menu=button("☰",Gravity.TOP|Gravity.RIGHT,0,0);
        menu.setOnClickListener(v->options());
        TextView toolsButton=button("✎",Gravity.TOP|Gravity.RIGHT,1,0);
        toolsButton.setOnClickListener(v->{
            if(toolsPanel!=null) {
                toolsPanel.bringToFront();
                boolean show=toolsPanel.getVisibility()!=View.VISIBLE;
                toolsPanel.setVisibility(show?View.VISIBLE:View.GONE);
                if(show) toolsPanel.reloadMaps();
            }
        });
        toolsPanel=new ToolsPanel(this,web);
        FrameLayout.LayoutParams toolsParams=new FrameLayout.LayoutParams(dp(360),dp(420),Gravity.TOP|Gravity.LEFT);
        toolsParams.setMargins(dp(8),dp(92),0,0);
        layout.addView(toolsPanel,toolsParams);
        toolsPanel.setVisibility(View.GONE);
        web.requestFocus(); web.loadUrl("https://"+host+"/index.html");
        // Report only engine state, not game contents, account info or save data.
        for(int delay:new int[]{3000,12000,30000})web.postDelayed(()->{
            if(web==null || isFinishing() || isDestroyed())return;
            web.evaluateJavascript("(function(){try{var s=window.SceneManager&&SceneManager._scene;"+
                "var e=document.getElementById('errorPrinter');var b=window.AudioManager&&AudioManager._bgmBuffer;"+
                "return [(s&&s.constructor.name||'loading').slice(0,48),!!(e&&e.textContent.trim()),"+
                "window.Graphics&&Graphics.frameCount,b&&b.isReady(),b&&b.isPlaying()];}catch(_){return null;}})()",
                state->android.util.Log.i("Diffcut","Boot "+host+" "+state));
        },delay);
    }
    private void options() {
        new AlertDialog.Builder(this).setItems(new String[]{pad.visible?"隐藏虚拟按键":"显示虚拟按键","编辑按键 · 导入 / 导出","继续游戏","返回游戏库（请先在游戏中存档）"},(d,i)->{
            if(i==0) pad.toggle();
            else if(i==1) startActivityForResult(new Intent(this,PadEditor.class).putExtra("id",id),7);
            else if(i==3) finish();
        }).show();
    }
    private TextView button(String label,int gravity,int col,int row) {
        TextView t=new TextView(this); t.setText(label); t.setGravity(Gravity.CENTER); t.setTextSize(label.length()>2?13:19); t.setTextColor(Color.WHITE);
        GradientDrawable bg=new GradientDrawable(); bg.setCornerRadius(keySize/2f); bg.setColor(0x7d332551); bg.setStroke(dp(1),0x88ffffff); t.setBackground(bg);
        FrameLayout.LayoutParams lp=new FrameLayout.LayoutParams(keySize-dp(3),keySize-dp(3),gravity);
        int h=dp(14)+col*keySize, v=dp(12)+row*keySize;
        lp.setMargins(h,v,h,v); layout.addView(t,lp); return t;
    }
    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if(request==7 && result==RESULT_OK && pad!=null) {
            pad.visible=true;pad.show(PadConfig.load(this,id));
        }
    }
    private void dispatch(int code,boolean down) {
        if(web==null) return;
        String type=down?"keydown":"keyup";
        web.evaluateJavascript("(function(){var e=new KeyboardEvent('"+type+"',{bubbles:true,cancelable:true,keyCode:"+code+",which:"+code+"});document.dispatchEvent(e);})();",null);
    }
    private void releaseKeys() { if(pad!=null)pad.release(); }
    @Override public void onBackPressed() { if(web!=null) options(); else finish(); }
    @Override protected void onPause() { releaseKeys(); if(web!=null) web.onPause(); super.onPause(); }
    @Override protected void onResume() { super.onResume(); if(saves!=null) saves.refreshOnResume(); if(web!=null) web.onResume(); }
    @Override protected void onDestroy() {
        if(saves!=null) saves.close();
        if(web!=null) { if(saves!=null) web.removeJavascriptInterface("DiffcutSaveFiles"); layout.removeView(web); web.stopLoading(); web.destroy(); web=null; }
        super.onDestroy();
    }
}
