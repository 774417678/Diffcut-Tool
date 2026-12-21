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
    private String id;
    private int keySize;
    private int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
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
                String host="g"+id+".diffcut.invalid";
                GameClient client=new GameClient(tree,host,getAssets());
                runOnUiThread(()->{ if(!isFinishing()&&!isDestroyed()) start(client,host); });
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
        web=new WebView(this); layout.addView(web,new FrameLayout.LayoutParams(-1,-1));
        web.setBackgroundColor(Color.BLACK);
        WebSettings s=web.getSettings();
        s.setAllowFileAccess(false); s.setAllowContentAccess(false); s.setBlockNetworkLoads(true);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW); s.setGeolocationEnabled(false);
        s.setJavaScriptEnabled(true); s.setDomStorageEnabled(true); s.setDatabaseEnabled(true);
        s.setCacheMode(WebSettings.LOAD_NO_CACHE); s.setMediaPlaybackRequiresUserGesture(false);
        s.setUseWideViewPort(true); s.setLoadWithOverviewMode(true);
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
        web.requestFocus(); web.loadUrl("https://"+host+"/index.html");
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
    @Override protected void onResume() { super.onResume(); if(web!=null) web.onResume(); }
    @Override protected void onDestroy() {
        if(web!=null) { layout.removeView(web); web.stopLoading(); web.destroy(); web=null; }
        super.onDestroy();
    }
}
