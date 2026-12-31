package io.diffcut.mobile;

import android.app.*;
import android.graphics.Color;

import android.net.Uri;
import android.os.Bundle;
import android.view.*;
import android.webkit.*;
import android.widget.*;
import android.content.SharedPreferences;
import android.content.Intent;

public final class PlayerActivity extends Activity {
    private FrameLayout layout;
    private WebView web;
    private EmbeddedEngine engine;
    private GameOrigin server;
    private RendererSettings renderer;
    private RenderPlan plan;
    private int attempt;
    private boolean resumed, dead, warned;
    private String startupIssue="";
    private final android.os.Handler monitor=new android.os.Handler(android.os.Looper.getMainLooper());
    private AlertDialog warning;
    private GameScript scripts;
    private boolean embedded;
    private GameTree mounted;
    private GameClient resources;
    private Dialog screening;
    private boolean resumeAfterPreview;
    private TextView fpsView;
    private boolean showFps;
    private final Runnable fpsTicker=new Runnable() {
        @Override public void run() {
            if(!showFps || scripts==null) return;
            scripts.evaluateJavascript("typeof window.DiffcutFps==='function'?window.DiffcutFps():-1",raw->{
                if(fpsView!=null && showFps) {
                    double value=-1;
                    try { value=Double.parseDouble(raw); } catch(Exception ignored) { }
                    fpsView.setText(value<0?"FPS --":String.format(java.util.Locale.ROOT,"%.1f FPS",value));
                }
                if(showFps && scripts!=null) monitor.postDelayed(fpsTicker,500);
            });
        }
    };

    private void resumeGameView() {
        if (resumeAfterPreview && screening == null && scripts != null && hasWindowFocus()) {
            resumeAfterPreview = false;
            setPlaying(true);
            scripts.evaluateJavascript("window.dispatchEvent(new Event('diffcut-preview-end'))",null);
        }
    }
    private GamePad pad;
    private ToolsPanel toolsPanel;
    private LinkedSaves saves;
    private boolean saveNotice;
    private String id;
    private AutoSaveStore autoSaves;
    private MenuHandle menu;
    private PanelDialog optionsDialog;
    void rememberClickToMove(GameScript source,boolean on) {
        if(scripts!=source || resources==null || isFinishing() || isDestroyed())return;
        resources.clickToMove=on;
        getSharedPreferences("game_input",MODE_PRIVATE).edit().putBoolean(id,on).apply();
    }
    boolean autoSaveEnabled() { return getSharedPreferences("game_input",MODE_PRIVATE).getBoolean("autosave."+id+".enabled",true); }
    int autoSaveMinutes() {
        int value=getSharedPreferences("game_input",MODE_PRIVATE).getInt("autosave."+id+".minutes",5);
        return Math.max(1,Math.min(1440,value));
    }
    int autoSaveLimit() {
        int value=getSharedPreferences("game_input",MODE_PRIVATE).getInt("autosave."+id+".limit",20);
        return Math.max(1,Math.min(200,value));
    }
    AutoSaveStore autoSaveStore() { return autoSaves; }
    void rememberAutoSave(boolean enabled,int minutes,int limit) {
        getSharedPreferences("game_input",MODE_PRIVATE).edit()
            .putBoolean("autosave."+id+".enabled",enabled)
            .putInt("autosave."+id+".minutes",Math.max(1,Math.min(1440,minutes)))
            .putInt("autosave."+id+".limit",Math.max(1,Math.min(200,limit))).apply();
    }
    int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private void immersive() {
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY|View.SYSTEM_UI_FLAG_FULLSCREEN|
            View.SYSTEM_UI_FLAG_HIDE_NAVIGATION|View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION|View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN|View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
    }
    @Override public void onWindowFocusChanged(boolean focus) { super.onWindowFocusChanged(focus); if(focus) { immersive(); resumeGameView(); } else releaseKeys(); }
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
                String keyProblem=tree.dcpKeyProblem();
                if(keyProblem!=null) {
                    runOnUiThread(()->{ if(!isFinishing()&&!isDestroyed()) {
                        new AlertDialog.Builder(this).setTitle("需要 DCP 解密密钥")
                            .setMessage("此游戏使用 DCP 加密资源，但游戏目录中缺少有效的 dcp-key.txt。\n\n请在桌面端运行解密工具生成密钥文件，并将 dcp-key.txt 放到游戏目录（与 game.dcp 同级）后重新启动游戏。\n\n"+keyProblem)
                            .setPositiveButton("知道了",(d,i)->finish())
                            .setOnCancelListener(d->finish()).show();
                    }});
                    return;
                }
                AutoSaveStore store=new AutoSaveStore(this,id,tree);
                String overlayNotice=tree.mountExe(getIntent().getStringExtra("exe"));
                LinkedSaves link=tree.linkedSaves(message->runOnUiThread(()->{
                    if(!isFinishing()&&!isDestroyed() && !saveNotice) {
                        saveNotice=true;
                        Toast.makeText(this,message,Toast.LENGTH_LONG).show();
                        layout.postDelayed(()->saveNotice=false,4500);
                    }
                }));
                runOnUiThread(()->{
                    if(isFinishing() || isDestroyed()) {
                        if(link!=null) link.close();
                        return;
                    }
                    mounted=tree;
                    saves=link;
                    autoSaves=store;
                    renderer=new RendererSettings(this,id,tree.engine);
                    plan=renderer.plan(link!=null);
                    if(overlayNotice==null) launchWithSaveCheck();
                    else new AlertDialog.Builder(this).setTitle("所选 EXE 未生效")
                        .setMessage(overlayNotice+" 可以不使用 EXE 覆盖，按自动模式启动。")
                        .setPositiveButton("按自动模式启动",(d,i)->launchWithSaveCheck())
                        .setNegativeButton("返回游戏库",(d,i)->finish())
                        .setOnCancelListener(d->finish()).show();
                });
            } catch(Exception e) {
                android.util.Log.e("Diffcut","Mount failed",e);
                runOnUiThread(()->{ if(!isFinishing()&&!isDestroyed()) {
                    Toast.makeText(this,"无法加载，请检查目录授权及差分索引："+e.getMessage(),Toast.LENGTH_LONG).show(); finish();
                }});
            }
        },"mount-game").start();
    }
    private void launchWithSaveCheck() {
        if(saves!=null) launch();
        else new AlertDialog.Builder(this).setTitle("游戏目录尚未授权写入")
            .setMessage("要将游戏存档同步到 save，请返回游戏库，在「设置 → 游戏库与维护 → 目录与存档授权」中重新授权游戏库目录。继续以旧模式启动时，本次存档仅保留在应用内。")
            .setPositiveButton("返回游戏库",(d,i)->finish())
            .setNegativeButton("用旧模式启动",(d,i)->launch())
            .setOnCancelListener(d->finish()).show();
    }

    private boolean current(int token) {
        return token==attempt && !isFinishing() && !isDestroyed();
    }

    private void launch() {
        int token=++attempt;
        startupIssue="";
        embedded=plan.current!=RenderPlan.Mode.WEBVIEW;
        boolean gecko=embedded, canvas=plan.current==RenderPlan.Mode.CANVAS;
        android.util.Log.i("Diffcut","Renderer "+mounted.engine+" "+plan.current+" attempt="+token);
        new Thread(()->{
            GameOrigin origin;
            try { origin=gecko?new GameOrigin(this,id,mounted):null; }
            catch(Exception e) {
                android.util.Log.e("Diffcut","Local origin unavailable",e);
                runOnUiThread(()->failure(token,false,"本地服务启动失败"));
                return;
            }
            try {
                String host=gecko?origin.host:"g"+id+".diffcut.invalid";
                android.content.SharedPreferences perf=getSharedPreferences("workspace",MODE_PRIVATE);
                GameClient client=new GameClient(mounted,host,getAssets(),saves!=null,true,MainActivity.deltaWorkers(perf),
                    perf.getBoolean("deltaRgba",true),perf.getBoolean("largeTextures",true),canvas);
                client.clickToMove=getSharedPreferences("game_input",MODE_PRIVATE).getBoolean(id,true);
                client.autoSaveEnabled=autoSaveEnabled();
                client.autoSaveMinutes=autoSaveMinutes();
                runOnUiThread(()->{
                    if(!current(token)) {
                        if(origin!=null) origin.close();
                        return;
                    }
                    server=origin;
                    try { start(client,host,token); }
                    catch(RuntimeException | LinkageError e) {
                        android.util.Log.e("Diffcut","Renderer initialization failed",e);
                        failure(token,false,"渲染组件初始化失败");
                    }
                });
            } catch(Exception e) {
                if(origin!=null) origin.close();
                android.util.Log.e("Diffcut","Resource mount failed",e);
                runOnUiThread(()->{
                    if(current(token)) {
                        Toast.makeText(this,"资源读取失败，请检查游戏目录和差分索引",Toast.LENGTH_LONG).show();
                        finish();
                    }
                });
            }
        },"prepare-renderer").start();
    }

    // Android can give the app just the area to one side of a camera cutout.
    // Mirror that inset on the renderer only. The pad keeps its original coordinates.
    private void mountGameView(View game){
        FrameLayout viewport=new FrameLayout(this);
        Runnable balance=()->{
            if(!viewport.isAttachedToWindow())return;
            int difference=0;
            if(!isInMultiWindowMode()){
                android.graphics.Point screen=new android.graphics.Point();
                getWindowManager().getDefaultDisplay().getRealSize(screen);
                int[] at=new int[2];viewport.getLocationOnScreen(at);
                difference=2*at[0]+viewport.getWidth()-screen.x;
                if(Math.abs(difference)>=viewport.getWidth()/4)difference=0;
            }
            int left=Math.max(0,-difference),right=Math.max(0,difference);
            if(viewport.getPaddingLeft()!=left || viewport.getPaddingRight()!=right)
                viewport.setPadding(left,0,right,0);
        };
        viewport.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->v.post(balance));
        viewport.addView(game,-1,-1);
        layout.addView(viewport,-1,-1);
    }

    private void start(GameClient client,String host,int token) {
        resources=client;
        layout.removeAllViews();
        if (embedded) {
            server.start(client,saves);
            scripts=server;
            engine=new EmbeddedEngine(this,server,()->layout.post(()->failure(token,false,"Gecko 内容进程已退出")));
            mountGameView(engine.view);
        } else {
            android.webkit.ServiceWorkerController.getInstance().getServiceWorkerWebSettings().setBlockNetworkLoads(true);
            web=new WebView(this); mountGameView(web);
            web.setBackgroundColor(Color.BLACK);
            web.setOverScrollMode(View.OVER_SCROLL_NEVER);
            web.setVerticalScrollBarEnabled(false);web.setHorizontalScrollBarEnabled(false);
            WebSettings s=web.getSettings();
            s.setAllowFileAccess(false); s.setAllowContentAccess(false); s.setBlockNetworkLoads(true);
            s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW); s.setGeolocationEnabled(false);
            s.setJavaScriptEnabled(true); s.setDomStorageEnabled(true); s.setDatabaseEnabled(true);
            s.setCacheMode(WebSettings.LOAD_NO_CACHE); s.setMediaPlaybackRequiresUserGesture(false);
            s.setUseWideViewPort(true); s.setLoadWithOverviewMode(true);
            if(saves!=null) web.addJavascriptInterface(saves,"DiffcutSaveFiles");
            if(autoSaves!=null) web.addJavascriptInterface(autoSaves,"DiffcutAutoSave");
            client.onRendererGone(()->{
                if(!current(token)) return;
                dead=true;
                scripts=null;
                if(web.getParent() instanceof ViewGroup)((ViewGroup)web.getParent()).removeView(web);
                web.destroy();
                web=null;
                layout.post(()->failure(token,false,"WebView 渲染进程已退出"));
            });
            web.setWebViewClient(client);
            web.setWebChromeClient(new WebChromeClient(){
                @Override public boolean onConsoleMessage(ConsoleMessage msg){
                    if(msg.messageLevel()==ConsoleMessage.MessageLevel.ERROR || msg.message().startsWith("Diffcut "))
                        android.util.Log.i("Diffcut",msg.sourceId()+":"+msg.lineNumber()+" "+msg.message().substring(0,Math.min(300,msg.message().length())));
                    return true;
                }
            });
            scripts=web::evaluateJavascript;
        }
        FrameLayout layer=new FrameLayout(this);
        layout.addView(layer,new FrameLayout.LayoutParams(-1,-1));
        pad=new GamePad(layer,false,new GamePad.Listener(){
            public void key(int code,boolean down){dispatch(code,down);}
            public void edit(int index) { }
        });
        pad.show(PadConfig.load(this,id));
        menu=new MenuHandle(this,layer,this::options);
        layout.addView(menu);
        showFps=getSharedPreferences("workspace",MODE_PRIVATE).getBoolean("showFps",false);
        fpsView=new TextView(this);
        fpsView.setText("FPS --"); fpsView.setTextSize(12); fpsView.setTextColor(Color.WHITE);
        fpsView.setTypeface(android.graphics.Typeface.DEFAULT_BOLD);
        fpsView.setPadding(dp(8),dp(4),dp(8),dp(4));
        fpsView.setBackground(PanelDialog.round(this,0x99000000,8));
        fpsView.setClickable(false); fpsView.setFocusable(false);
        fpsView.setVisibility(showFps?View.VISIBLE:View.GONE);
        FrameLayout.LayoutParams fpsParams=new FrameLayout.LayoutParams(-2,-2,Gravity.TOP|Gravity.LEFT);
        fpsParams.setMargins(dp(8),dp(8),0,0);
        layer.addView(fpsView,fpsParams);
        if(embedded) {
            engine.view.requestFocus();
            engine.load(server.entry());
        } else {
            web.requestFocus();
            web.loadUrl("https://"+host+"/index.html");
        }
        monitor.postDelayed(()->checkFrame(token),900);
        monitor.postDelayed(()->stalled(token),45000);
        if(showFps) monitor.post(fpsTicker);
    }

    private void checkFrame(int token) {
        if(!current(token) || scripts==null || plan.confirmed || dead) return;
        if(!resumed || screening!=null) {
            monitor.postDelayed(()->checkFrame(token),1000);
            return;
        }
        scripts.evaluateJavascript("typeof window.DiffcutRenderState==='function'?window.DiffcutRenderState():null",raw->{
            if(!current(token) || dead) return;
            if(resumed && screening==null && raw!=null) try {
                org.json.JSONArray state=new org.json.JSONArray(raw);
                String status=state.getString(0);
                boolean canvas=state.getBoolean(4);
                String issue=state.optString(6);
                if(!issue.isEmpty()) startupIssue=issue;
                if(plan.sample(state.getBoolean(5),"drawing".equals(status),state.getInt(2))) {
                    if(startupIssue.isEmpty()) {
                        android.util.Log.i("Diffcut","Renderer ready "+plan.current+" "+state);
                        renderer.remember(plan,canvas);
                    } else {
                        android.util.Log.w("Diffcut","Frames advanced with startup errors; mode not cached");
                        Toast.makeText(this,issueMessage(),Toast.LENGTH_LONG).show();
                    }
                    monitor.removeCallbacksAndMessages(null);
                    if(warning!=null) warning.dismiss();
                    return;
                }
                if("gpu".equals(status)) {
                    failure(token,!canvas,"图形上下文不可用");
                    return;
                }
                if("error".equals(status) && !warned) {
                    android.util.Log.w("Diffcut","Game startup error "+state);
                    warn(startupIssue.isEmpty()?"游戏启动已停止":issueMessage());
                }
            } catch(org.json.JSONException ignored) {}
            monitor.postDelayed(()->checkFrame(token),1000);
        });
    }

    private void stalled(int token) {
        if(!current(token) || dead || plan.confirmed || warned) return;
        if(!resumed || !hasWindowFocus()) {
            monitor.postDelayed(()->stalled(token),5000);
            return;
        }
        warn(startupIssue.isEmpty()?"尚未确认游戏画面，可能仍在加载":issueMessage());
    }

    private String issueMessage() {
        switch(startupIssue) {
            case "plugin": return "启动时有游戏插件报错";
            case "resource": return "启动时有游戏资源加载失败";
            default: return "启动时有游戏脚本报错";
        }
    }

    private void warn(String reason) {
        if(warned || isFinishing() || isDestroyed()) return;
        warned=true;
        warning=new AlertDialog.Builder(this).setTitle(RendererSettings.label(plan.current))
            .setMessage(reason).setPositiveButton("继续等待",null)
            .setNegativeButton("返回游戏库",(d,i)->finish())
            .setNeutralButton("渲染模式",(d,i)->renderer.choose(this)).show();
    }

    private void failure(int token,boolean gpu,String reason) {
        if(!current(token)) return;
        android.util.Log.w("Diffcut","Renderer failed "+plan.current+" "+reason);
        monitor.removeCallbacksAndMessages(null);
        if(warning!=null) warning.dismiss();
        if(!warned && plan.retry(gpu)) {
            Toast.makeText(this,reason+"，正在切换至"+RendererSettings.label(plan.current),Toast.LENGTH_SHORT).show();
            releaseRenderer();
            launch();
        } else if(gpu) {
            warned=false;
            warn(reason);
        } else {
            ++attempt;
            releaseRenderer();
            new AlertDialog.Builder(this).setTitle(reason).setMessage("可在游戏库中为该游戏选择其他渲染模式。")
                .setPositiveButton("返回游戏库",(d,i)->finish()).setOnCancelListener(d->finish()).show();
        }
    }

    private void options() {
        if(scripts==null || pad==null || optionsDialog!=null)return;
        releaseKeys();
        PanelDialog dialog=new PanelDialog(this,"继续游戏");
        optionsDialog=dialog;
        LinearLayout controls=dialog.page("游戏菜单");
        dialog.toggle(controls,"显示虚拟按键","拖动浮动菜单可调整位置",pad.visible,on->{
            if(pad!=null && pad.visible!=on){pad.toggle();menu.place();}
        });
        dialog.link(controls,"编辑按键","预设布局、导入与导出",()->{
            dialog.dismiss();startActivityForResult(new Intent(this,PadEditor.class).putExtra("id",id),7);
        });
        dialog.button(controls,"退出游戏","请先在游戏中存档",()->{dialog.dismiss();leaveGame();});
        if(toolsPanel==null)toolsPanel=new ToolsPanel(this,scripts);
        ToolsPanel tools=toolsPanel;
        dialog.addPage("修改工具",tools,tools::reloadMaps);
        LinearLayout render=dialog.page("渲染与视频");
        SharedPreferences prefs=getSharedPreferences("workspace",MODE_PRIVATE);
        dialog.toggle(render,"显示帧率","在画面左上角显示当前 FPS",prefs.getBoolean("showFps",false),this::setShowFps);
        dialog.link(render,"渲染模式","当前："+RendererSettings.label(plan.current)+"，更改后下次启动生效",()->renderer.choose(this));
        dialog.link(render,"渲染诊断","场景、画布与图形状态",this::diagnostics);
        dialog.link(render,"最近视频","原生播放器预览（实验）",()->{dialog.dismiss();chooseVideo();});
        dialog.setOnDismissListener(d->{
            if(tools.getParent() instanceof ViewGroup)((ViewGroup)tools.getParent()).removeView(tools);
            if(optionsDialog==dialog)optionsDialog=null;
        });
        dialog.show();
    }
    private void setShowFps(boolean on) {
        showFps=on;
        getSharedPreferences("workspace",MODE_PRIVATE).edit().putBoolean("showFps",on).apply();
        monitor.removeCallbacks(fpsTicker);
        if(fpsView!=null) {
            fpsView.setText("FPS --");
            fpsView.setVisibility(on?View.VISIBLE:View.GONE);
        }
        if(on && scripts!=null && fpsView!=null) monitor.post(fpsTicker);
    }
    private void leaveGame() {
        if(saves==null || scripts==null || !"MZ".equals(mounted.engine)) { finish(); return; }
        int token=attempt;
        AlertDialog wait=new AlertDialog.Builder(this).setMessage("正在确认存档状态…")
            .setNegativeButton("继续游戏",null).create();
        wait.show();
        checkSaved(token,wait);
    }
    private void checkSaved(int token,AlertDialog wait) {
        if(!wait.isShowing() || !current(token) || scripts==null)return;
        scripts.evaluateJavascript("typeof window.DiffcutSaveState==='function'?window.DiffcutSaveState():0",raw->{
            if(!wait.isShowing() || !current(token))return;
            if("1".equals(raw)) {
                wait.setMessage("正在写入存档，完成后返回游戏库…");
                wait.getWindow().getDecorView().postDelayed(()->checkSaved(token,wait),150);
            } else if("0".equals(raw)) {
                wait.dismiss();finish();
            } else {
                wait.dismiss();
                new AlertDialog.Builder(this).setMessage("-1".equals(raw)?"最近一次存档失败，离开可能丢失进度。":"未能确认存档状态，离开可能丢失进度。")
                    .setPositiveButton("仍然离开",(d,i)->finish()).setNegativeButton("继续游戏",null).show();
            }
        });
    }
    private void diagnostics() {
        if(scripts==null)return;
        int token=attempt;
        AlertDialog dialog=new AlertDialog.Builder(this).setTitle("渲染诊断 · "+RendererSettings.label(plan.current))
            .setMessage("正在读取当前画面…").setPositiveButton("关闭",null)
            .setNeutralButton("渲染模式",(d,i)->renderer.choose(this)).show();
        Runnable timeout=()->{
            if(current(token) && dialog.isShowing())dialog.setMessage("引擎暂未响应。若一直黑屏，请尝试其他渲染模式。切换后需重新启动游戏。");
        };
        dialog.setOnDismissListener(d->monitor.removeCallbacks(timeout));
        monitor.postDelayed(timeout,4000);
        scripts.evaluateJavascript("typeof window.DiffcutRenderInfo==='function'?window.DiffcutRenderInfo():null",raw->{
            monitor.removeCallbacks(timeout);
            if(!current(token) || !dialog.isShowing())return;
            try {
                org.json.JSONObject o=new org.json.JSONObject(raw==null?"null":raw);
                String state=o.optString("state"),issue=o.optString("issue");
                String status="drawing".equals(state)?"已进入场景":"recovering".equals(state)?"等待 GPU 恢复":
                    "gpu".equals(state)?"图形上下文异常":"error".equals(state)?"引擎已停止":"加载中";
                int direct=o.optInt("direct",-1),max=o.optInt("max");
                String detail=mounted.engine+" "+o.optString("engine")+"  ·  PIXI "+o.optString("pixi")+"  ·  "+o.optString("backend")
                    +"\n"+status+"  ·  "+o.optString("scene")+"  ·  第 "+o.optLong("frame")+" 帧"
                    +"\n画布 "+o.optInt("width")+" × "+o.optInt("height")+(max>0?"  ·  纹理上限 "+max:"")
                    +"\n页面偏移："+o.optInt("scrollX")+" / "+o.optInt("scrollY")
                    +"\nGPU 上下文丢失 / 恢复："+o.optInt("losses")+" / "+o.optInt("restores")
                    +"\nRGBA 直传："+(direct<0?"未启用或不适用":direct+" 张  ·  回退 "+o.optInt("fallback")+" 张");
                org.json.JSONObject video=o.optJSONObject("video");
                if(video!=null)detail+="\n视频纹理："+video.optString("rate")+" 次/秒  ·  平均 "+video.optString("cost")+" ms  ·  最长间隔 "+video.optInt("gap")+" ms";
                if(!issue.isEmpty())detail+="\n启动异常："+("plugin".equals(issue)?"插件":"resource".equals(issue)?"资源":"脚本");
                dialog.setMessage(detail);
            } catch(org.json.JSONException ignored) { dialog.setMessage("当前页面尚未提供 MV / MZ 渲染状态。"); }
        });
    }
    private void chooseVideo() {
        String[] paths=resources.recentVideos();
        if(paths.length==0) {
            Toast.makeText(this,"本次游戏尚未请求视频",Toast.LENGTH_SHORT).show();
            return;
        }
        new AlertDialog.Builder(this).setTitle("独立预览 · 循环播放")
            .setItems(paths,(dialog,index)->{
                try { preview(mounted.videoUri(paths[index])); }
                catch(java.io.IOException e) { Toast.makeText(this,"视频已不可用",Toast.LENGTH_SHORT).show(); }
            }).show();
    }

    private void preview(Uri uri) {
        Dialog dialog=new Dialog(this,android.R.style.Theme_Black_NoTitleBar_Fullscreen);
        VideoView video=new VideoView(this);
        FrameLayout frame=new FrameLayout(this);
        frame.addView(video,new FrameLayout.LayoutParams(-1,-1,Gravity.CENTER));
        dialog.setContentView(frame);
        dialog.setOnDismissListener(d->{
            video.stopPlayback();
            screening=null;
            resumeGameView();
            immersive();
        });
        video.setOnPreparedListener(player->{
            player.setLooping(true);
            video.start();
        });
        video.setOnErrorListener((player,what,extra)->{
            Toast.makeText(this,"原生解码失败 "+what+"/"+extra,Toast.LENGTH_SHORT).show();
            dialog.dismiss();
            return true;
        });
        resumeAfterPreview=true;
        scripts.evaluateJavascript("window.dispatchEvent(new Event('diffcut-preview-start'))",null);
        screening=dialog;
        setPlaying(false);
        dialog.show();
        video.setMediaController(new MediaController(this));
        video.setVideoURI(uri);
    }

    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if(request==7 && result==RESULT_OK && pad!=null) {
            pad.visible=true;pad.show(PadConfig.load(this,id));menu.place();
        }
    }
    private void dispatch(int code,boolean down) {
        if(scripts==null) return;
        String type=down?"keydown":"keyup";
        scripts.evaluateJavascript("(function(){var e=new KeyboardEvent('"+type+"',{bubbles:true,cancelable:true,keyCode:"+code+",which:"+code+"});document.dispatchEvent(e);})();",null);
    }
    private void releaseKeys() { if(pad!=null)pad.release(); }
    @Override public void onBackPressed() { if(scripts!=null) options(); else finish(); }
    private void setPlaying(boolean active) {
        if(engine!=null) engine.active(active);
        else if(web!=null) { if(active) web.onResume(); else web.onPause(); }
    }
    @Override protected void onPause() { monitor.removeCallbacks(fpsTicker); resumed=false; if(screening!=null) screening.dismiss(); releaseKeys(); if(scripts!=null) setPlaying(false); super.onPause(); }
    @Override protected void onResume() { super.onResume(); resumed=true; if(saves!=null) saves.refreshOnResume(); if(scripts!=null) setPlaying(true); if(showFps && scripts!=null) monitor.post(fpsTicker); }
    private void releaseRenderer() {
        if(optionsDialog!=null){optionsDialog.dismiss();optionsDialog=null;}
        menu=null;
        monitor.removeCallbacks(fpsTicker);
        fpsView=null;
        releaseKeys();
        scripts=null;
        pad=null;
        toolsPanel=null;
        if(engine!=null) { engine.close(); engine=null; }
        if(server!=null) { server.close(); server=null; }
        if(web!=null) {
            if(saves!=null) web.removeJavascriptInterface("DiffcutSaveFiles");
            if(web.getParent() instanceof ViewGroup)((ViewGroup)web.getParent()).removeView(web);
            web.stopLoading();
            web.destroy();
            web=null;
        }
        layout.removeAllViews();
        dead=false;
        warned=false;
    }
    @Override protected void onDestroy() {
        ++attempt;
        monitor.removeCallbacksAndMessages(null);
        if(warning!=null) warning.dismiss();
        releaseRenderer();
        if(saves!=null) saves.close();
        super.onDestroy();
    }
}
