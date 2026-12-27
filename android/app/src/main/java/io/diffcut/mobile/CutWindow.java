package io.diffcut.mobile;

import android.app.AlertDialog;
import android.content.*;
import android.content.res.ColorStateList;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.os.*;
import android.util.DisplayMetrics;
import android.view.*;
import android.widget.*;
import java.util.Locale;

/** Draggable, collapsible crop card embedded in the library page. It is non-modal:
 *  the library behind it stays interactive and the crop itself runs in CutService. */
final class CutWindow extends LinearLayout {
    interface Listener {
        void onCutFinished(boolean ok);
        void onCutClosed(CutWindow window);
    }
    private static final int PURPLE=0xff704ab0, INK=0xff27203b, MUTED=0xff746d84;
    private static final int MODE_IDLE=0, MODE_RUNNING=1, MODE_DONE_OK=2, MODE_DONE_ERR=3;

    private final MainActivity host;
    private Messenger service;
    private final Listener listener;
    private final Handler handler;
    private final Messenger reply;
    private final SharedPreferences prefs;

    private final LinearLayout titleBox;
    private final TextView title,summary,destination,status,detail,warning;
    private final ScrollView bodyScroll;
    private final LinearLayout body;
    private final TextView toggle;
    private final Spinner threads,level;
    private final CheckBox webp,alternate;
    private final ProgressBar bar;
    private final Button back,start;

    private String tree,dir,source;
    private String action="",message="";
    private long started;
    private int n,total;
    private int mode=MODE_IDLE;
    private boolean collapsed,cancelRequested,released,checking,launchPending;

    private final Runnable ticker=new Runnable() {
        @Override public void run() {
            if(released || mode!=MODE_RUNNING) return;
            updateDetail();
            handler.postDelayed(this,1000);
        }
    };

    CutWindow(MainActivity host,Messenger service,Listener listener) {
        super(host);
        this.host=host; this.service=service; this.listener=listener;
        this.handler=new Handler(Looper.getMainLooper(),this::handleMessage);
        this.reply=new Messenger(handler);
        this.prefs=host.getSharedPreferences("cut",Context.MODE_PRIVATE);
        setOrientation(VERTICAL); setClickable(true); setElevation(dp(12));
        setPadding(dp(16),dp(12),dp(16),dp(12));
        GradientDrawable bg=new GradientDrawable();
        bg.setColor(Color.WHITE); bg.setCornerRadius(dp(20)); bg.setStroke(dp(1),0xffe3d9f7);
        setBackground(bg);

        LinearLayout header=new LinearLayout(host);
        header.setOrientation(HORIZONTAL); header.setGravity(Gravity.CENTER_VERTICAL);
        titleBox=new LinearLayout(host); titleBox.setOrientation(VERTICAL);
        titleBox.setClickable(true); titleBox.setPadding(0,dp(2),0,dp(2));
        header.addView(titleBox,new LinearLayout.LayoutParams(0,-2,1));
        title=new TextView(host); title.setText("本地裁剪"); title.setTextSize(15); title.setTextColor(INK);
        title.setTypeface(Typeface.DEFAULT_BOLD); title.setSingleLine(); title.setEllipsize(android.text.TextUtils.TruncateAt.END);
        titleBox.addView(title);
        summary=new TextView(host); summary.setTextSize(11); summary.setTextColor(MUTED);
        summary.setSingleLine(); summary.setEllipsize(android.text.TextUtils.TruncateAt.END);
        summary.setVisibility(GONE); titleBox.addView(summary);
        toggle=new TextView(host); toggle.setText("收起"); toggle.setTextColor(PURPLE); toggle.setTextSize(12);
        toggle.setBackground(pill(0xfff1ebfb,14)); toggle.setPadding(dp(10),dp(5),dp(10),dp(5));
        toggle.setOnClickListener(v->setCollapsed(!collapsed));
        header.addView(toggle,new LinearLayout.LayoutParams(-2,-2));
        addView(header,-1,-2);
        drag(titleBox);

        bodyScroll=new ScrollView(host); bodyScroll.setFillViewport(false);
        body=new LinearLayout(host); body.setOrientation(VERTICAL);
        bodyScroll.addView(body); addView(bodyScroll,-1,-2);

        destination=new TextView(host); destination.setTextSize(12); destination.setTextColor(MUTED);
        destination.setPadding(0,dp(8),0,dp(6)); body.addView(destination);

        HorizontalScrollView optionScroll=new HorizontalScrollView(host);
        optionScroll.setHorizontalScrollBarEnabled(false); body.addView(optionScroll,-1,-2);
        LinearLayout options=new LinearLayout(host); options.setOrientation(HORIZONTAL);
        options.setGravity(Gravity.CENTER_VERTICAL); optionScroll.addView(options);
        label(options,"线程",12);
        threads=new Spinner(host);
        String[] counts=new String[CutPool.MAX];
        for(int i=0;i<counts.length;i++)counts[i]=(i+1)+(i+1==CutPool.DEFAULT?" · 默认":"");
        threads.setAdapter(new ArrayAdapter<>(host,android.R.layout.simple_spinner_dropdown_item,counts));
        threads.setSelection(Math.max(0,Math.min(counts.length-1,prefs.getInt("threads",CutPool.DEFAULT)-1)));
        options.addView(threads,new LinearLayout.LayoutParams(-2,-2));
        label(options,"强度",12);
        level=new Spinner(host);
        level.setAdapter(new ArrayAdapter<>(host,android.R.layout.simple_spinner_dropdown_item,
            new String[]{"9 · 最小优先","6 · 均衡","3 · 较快","1 · 快速"}));
        level.setSelection(Math.max(0,Math.min(3,prefs.getInt("level",0))));
        options.addView(level,new LinearLayout.LayoutParams(-2,-2));
        webp=new CheckBox(host); webp.setText("无损 WebP"); webp.setTextSize(12); webp.setTextColor(INK);
        webp.setChecked(prefs.getBoolean("webp",true)); options.addView(webp);
        alternate=new CheckBox(host); alternate.setText("另存为 -Delta-Android（保留已有副本）");
        alternate.setTextSize(12); alternate.setTextColor(INK);
        alternate.setOnCheckedChangeListener((v,on)->updateDestination());
        body.addView(alternate);

        warning=new TextView(host);
        warning.setText("跳过已识别的 Windows 运行组件；图片逐像素校验，可能移除图片文字注释。音频和数据库不变。强制读取 PNG 的插件可能不兼容。");
        warning.setTextSize(11); warning.setTextColor(MUTED); warning.setPadding(0,dp(4),0,dp(4));
        body.addView(warning);

        bar=new ProgressBar(host,null,android.R.attr.progressBarStyleHorizontal);
        body.addView(bar,-1,dp(10));
        status=new TextView(host); status.setText("已授权 · 全程离线处理"); status.setTextSize(12); status.setTextColor(PURPLE);
        status.setPadding(0,dp(5),0,dp(1)); body.addView(status);
        detail=new TextView(host); detail.setTextSize(11); detail.setTextColor(MUTED);
        detail.setPadding(0,0,0,dp(3)); body.addView(detail);

        LinearLayout actions=new LinearLayout(host); body.addView(actions,-1,-2);
        back=new Button(host); back.setText("关闭"); back.setTextSize(12); back.setTextColor(PURPLE);
        back.setBackgroundTintList(ColorStateList.valueOf(0xfff1ebfb)); back.setMinHeight(dp(40));
        back.setOnClickListener(v->onBack());
        actions.addView(back,new LinearLayout.LayoutParams(0,-2,1));
        actions.addView(new Space(host),dp(8),1);
        start=new Button(host); start.setText("创建副本"); start.setTextSize(12); start.setTextColor(Color.WHITE);
        start.setBackgroundTintList(ColorStateList.valueOf(PURPLE)); start.setMinHeight(dp(40));
        start.setOnClickListener(v->confirm());
        actions.addView(start,new LinearLayout.LayoutParams(0,-2,1));
        renderControls();
        updateDetail();
    }

    private int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private GradientDrawable pill(int color,int radius) {
        GradientDrawable d=new GradientDrawable(); d.setCornerRadius(dp(radius)); d.setColor(color); return d;
    }
    private void label(LinearLayout parent,String text,int size) {
        TextView v=new TextView(host); v.setText(text); v.setTextSize(size); v.setTextColor(INK);
        v.setPadding(dp(6),0,dp(4),0); parent.addView(v);
    }
    private void drag(View handle) {
        final float[] down=new float[4];
        handle.setOnTouchListener((v,event)->{
            switch(event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    down[0]=event.getRawX(); down[1]=event.getRawY();
                    down[2]=getTranslationX(); down[3]=getTranslationY();
                    return true;
                case MotionEvent.ACTION_MOVE:
                    moveBy(down[2]+event.getRawX()-down[0],down[3]+event.getRawY()-down[1]);
                    return true;
                default: return false;
            }
        });
    }
    private void moveBy(float x,float y) {
        ViewParent parent=getParent();
        if(!(parent instanceof View)) return;
        int pw=((View)parent).getWidth(), ph=((View)parent).getHeight();
        int left=getLeft(), top=getTop(), width=getWidth(), height=getHeight();
        float minX=-left, maxX=Math.max(minX,pw-left-width);
        float minY=-top, maxY=Math.max(minY,ph-top-height);
        setTranslationX(Math.max(minX,Math.min(maxX,x)));
        setTranslationY(Math.max(minY,Math.min(maxY,y)));
    }
    private void clampTranslation() { moveBy(getTranslationX(),getTranslationY()); }
    void attach(FrameLayout parent) {
        parent.addView(this,windowLayoutParams());
        applyHeight();
    }
    FrameLayout.LayoutParams windowLayoutParams() {
        DisplayMetrics m=getResources().getDisplayMetrics();
        int width=Math.min(dp(380),Math.round(m.widthPixels*.48f));
        int height=Math.min(dp(430),Math.max(dp(220),m.heightPixels-dp(24)));
        FrameLayout.LayoutParams lp=new FrameLayout.LayoutParams(Math.max(dp(240),width),height,
            Gravity.BOTTOM|Gravity.END);
        lp.setMargins(dp(8),dp(8),dp(8),dp(8));
        return lp;
    }
    private void applyHeight() {
        ViewGroup.LayoutParams lp=getLayoutParams();
        if(lp==null) return;
        if(collapsed) lp.height=ViewGroup.LayoutParams.WRAP_CONTENT;
        else {
            DisplayMetrics m=getResources().getDisplayMetrics();
            lp.height=Math.min(dp(430),Math.max(dp(220),m.heightPixels-dp(24)));
        }
        setLayoutParams(lp);
        post(this::clampTranslation);
    }
    void prepare(String tree,String dir,String source) {
        this.tree=tree; this.dir=dir; this.source=source;
        mode=MODE_IDLE; cancelRequested=checking=launchPending=false; started=0; n=total=0; action=""; message="";
        alternate.setChecked(false);
        title.setText("本地裁剪 · "+source);
        updateDestination();
        status.setText("已授权 · 全程离线处理"); detail.setText("");
        bar.setIndeterminate(false); bar.setProgress(0);
        setVisibility(VISIBLE);
        renderControls(); updateDetail();
    }
    void reconnect(Messenger service) {
        this.service=service; checking=true; renderControls();
        Message msg=Message.obtain(null,CutService.MSG_QUERY);
        msg.replyTo=reply; send(msg);
    }
    void clearService() {
        Message msg=Message.obtain(null,CutService.MSG_CLEAR);
        msg.replyTo=reply; send(msg);
    }
    void release() {
        released=true;
        handler.removeCallbacks(ticker);
        handler.removeCallbacksAndMessages(null);
    }
    boolean isRunning() { return mode==MODE_RUNNING; }
    boolean isBusy() { return mode==MODE_RUNNING; }
    boolean isChecking() { return checking; }
    boolean isCollapsed() { return collapsed; }
    void expand() { if(collapsed) setCollapsed(false); }
    @Override public void bringToFront() { super.bringToFront(); }
    void cancel() {
        if(mode!=MODE_RUNNING || cancelRequested || checking || launchPending || service==null) return;
        cancelRequested=true;
        status.setText("正在取消并清理临时副本…");
        renderControls(); updateDetail();
        Message msg=Message.obtain(null,CutService.MSG_CANCEL);
        msg.replyTo=reply; send(msg);
    }
    void close(boolean clearService) {
        if(clearService) clearService();
        release();
        listener.onCutClosed(this);
    }
    void serviceDisconnected() {
        handler.removeCallbacksAndMessages(null);
        service=null; checking=true; launchPending=false;
        if(getVisibility()==VISIBLE) status.setText("正在重新连接裁剪进程…");
        renderControls();
    }
    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        released=false;
        if(mode==MODE_RUNNING) { handler.removeCallbacks(ticker); handler.postDelayed(ticker,1000); }
    }
    @Override protected void onDetachedFromWindow() {
        handler.removeCallbacks(ticker);
        super.onDetachedFromWindow();
    }
    void setCollapsed(boolean value) {
        if(collapsed==value) return;
        collapsed=value;
        bodyScroll.setVisibility(collapsed?GONE:VISIBLE);
        summary.setVisibility(collapsed?VISIBLE:GONE);
        toggle.setText(collapsed?"展开":"收起");
        applyHeight();
        updateDetail();
    }
    private void updateDestination() {
        if(source==null) {destination.setText(""); return;}
        destination.setText("新副本：游戏库 / "+source+(alternate.isChecked()?"-Delta-Android":"-Delta")
            +"\n原版不变，存档与按键按目录隔离。请预留一份副本的空间；可收起小窗继续使用游戏库。");
    }
    private void startTicker() {
        handler.removeCallbacks(ticker);
        handler.postDelayed(ticker,1000);
    }
    private void send(Message msg) {
        if(service==null) return;
        try {service.send(msg);}
        catch(RemoteException | RuntimeException e) { serviceDisconnected(); }
    }
    private void onBack() {
        if(mode==MODE_RUNNING) {cancel();return;}
        close(true);
    }
    private void confirm() {
        if(checking || service==null || tree==null || (mode!=MODE_IDLE && mode!=MODE_DONE_ERR)) return;
        new AlertDialog.Builder(host).setTitle("创建独立副本？")
            .setMessage("严禁直接分发裁剪后的 RPG Maker 游戏。此副本仅供 Diffcut Tool 安卓端本机运行，不是 Windows 独立导出。\n\n不会替换原版或覆盖同名目录。")
            .setNegativeButton("取消",null).setPositiveButton("确认裁剪",(d,i)->begin()).show();
    }
    private void begin() {
        if(checking || service==null || tree==null || (mode!=MODE_IDLE && mode!=MODE_DONE_ERR)) return;
        int strength=new int[]{9,6,3,1}[level.getSelectedItemPosition()];
        boolean convert=webp.isChecked();
        int parallel=threads.getSelectedItemPosition()+1;
        boolean other=alternate.isChecked();
        prefs.edit().putInt("threads",parallel).putInt("level",level.getSelectedItemPosition())
            .putBoolean("webp",convert).apply();
        mode=MODE_RUNNING; cancelRequested=false; launchPending=true; started=SystemClock.uptimeMillis();
        n=0; total=0; action="准备"; message="";
        status.setText("准备"); bar.setIndeterminate(false); bar.setProgress(0);
        renderControls(); updateDetail(); startTicker();
        Bundle data=new Bundle();
        data.putString(CutService.K_TREE,tree); data.putString(CutService.K_DIR,dir);
        data.putString(CutService.K_SOURCE,source); data.putInt(CutService.K_STRENGTH,strength);
        data.putBoolean(CutService.K_WEBP,convert); data.putInt(CutService.K_THREADS,parallel);
        data.putBoolean(CutService.K_ALTERNATE,other);
        data.putParcelable(CutService.K_REPLY,reply);
        try { host.startForegroundService(new Intent(host,CutService.class).putExtras(data)); }
        catch(RuntimeException e) {
            launchPending=false;
            applyDone(false,"无法启动裁剪，请返回游戏库后重试。",source,started,0,0);
        }
    }
    private boolean handleMessage(Message msg) {
        if(released || service==null || msg.what!=CutService.MSG_STATE) return true;
        checking=false; launchPending=false;
        Bundle data=msg.getData();
        String state=data.getString(CutService.K_STATE,CutService.STATE_IDLE);
        if(CutService.STATE_IDLE.equals(state)) {
            if(tree==null) listener.onCutClosed(this);
            else if(mode==MODE_RUNNING) applyDone(false,"裁剪进程已重启，任务未完成。可以重试。",source,started,0,0);
            else { status.setText("已连接裁剪进程"); renderControls(); }
            return true;
        }
        boolean newSpec=started!=data.getLong(CutService.K_STARTED,0) || tree==null;
        tree=data.getString(CutService.K_TREE,tree); dir=data.getString(CutService.K_DIR,dir);
        if(newSpec) {
            threads.setSelection(Math.max(0,Math.min(CutPool.MAX-1,data.getInt(CutService.K_THREADS,CutPool.DEFAULT)-1)));
            int strength=data.getInt(CutService.K_STRENGTH,9);
            level.setSelection(strength==1?3:strength==3?2:strength==6?1:0);
            webp.setChecked(data.getBoolean(CutService.K_WEBP,true));
            alternate.setChecked(data.getBoolean(CutService.K_ALTERNATE,false));
        }
        String src=data.getString(CutService.K_SOURCE,source);
        long start=data.getLong(CutService.K_STARTED,0);
        if(CutService.STATE_RUNNING.equals(state)) {
            cancelRequested=data.getBoolean(CutService.K_CANCELLING,false);
            applyRunning(data.getString(CutService.K_ACTION,""),src,start,msg.arg1,msg.arg2);
        } else {
            applyDone(data.getBoolean(CutService.K_OK,false),data.getString(CutService.K_MESSAGE,""),src,start,msg.arg1,msg.arg2);
        }
        return true;
    }
    private void applyRunning(String action,String source,long started,int n,int total) {
        if(source!=null && !source.isEmpty() && !source.equals(this.source)) {
            this.source=source; title.setText("本地裁剪 · "+source); updateDestination();
        }
        if(mode!=MODE_RUNNING) mode=MODE_RUNNING;
        startTicker();
        this.action=action==null?"":action; this.started=started>0?started:SystemClock.uptimeMillis();
        this.n=n; this.total=total;
        if(getVisibility()!=VISIBLE) setVisibility(VISIBLE);
        status.setText(this.action);
        if(total==0) bar.setIndeterminate(true); else {bar.setIndeterminate(false);bar.setMax(Math.max(1,total));bar.setProgress(Math.min(n,total));}
        renderControls(); updateDetail();
    }
    private void applyDone(boolean ok,String message,String source,long started,int n,int total) {
        if(source!=null && !source.isEmpty() && !source.equals(this.source)) {
            this.source=source; title.setText("本地裁剪 · "+source); updateDestination();
        }
        handler.removeCallbacks(ticker);
        if(started>0) this.started=started;
        if(total>0) {this.n=Math.max(this.n,n); this.total=total;}
        boolean newlyDone=mode!=(ok?MODE_DONE_OK:MODE_DONE_ERR);
        mode=ok?MODE_DONE_OK:MODE_DONE_ERR;
        cancelRequested=false;
        this.message=message==null?"":message;
        action=ok?"已完成":"已停止";
        if(getVisibility()!=VISIBLE) setVisibility(VISIBLE);
        status.setText(this.message.isEmpty()?action:this.message);
        bar.setIndeterminate(false); bar.setProgress(ok?bar.getMax():0);
        renderControls(); updateDetail();
        if(newlyDone) listener.onCutFinished(ok);
    }
    private void renderControls() {
        boolean editable=!checking && service!=null && (mode==MODE_IDLE || mode==MODE_DONE_ERR);
        threads.setEnabled(editable); level.setEnabled(editable); webp.setEnabled(editable); alternate.setEnabled(editable);
        start.setEnabled(editable);
        if(mode==MODE_IDLE) start.setText("创建副本");
        else if(mode==MODE_RUNNING) start.setText(cancelRequested?"正在取消…":"正在裁剪 · "+(threads.getSelectedItemPosition()+1)+" 线程上限");
        else if(mode==MODE_DONE_OK) start.setText("已完成");
        else start.setText("重试");
        if(mode==MODE_RUNNING) {
            back.setText(cancelRequested?"正在取消…":"取消裁剪"); back.setEnabled(!cancelRequested && !checking && !launchPending && service!=null);
        } else {
            back.setText("关闭"); back.setEnabled(true);
        }
    }
    private void updateDetail() {
        long now=SystemClock.uptimeMillis();
        long elapsed=started>0?Math.max(0,now-started):0;
        String compact,text;
        if(mode==MODE_RUNNING) {
            long eta=total>0?CutEta.remainingMillis(n,total,elapsed):-1;
            if(total>0) {
                double pct=Math.min(n==total?100:99.9,n*100.0/total);
                String e=CutEta.clock(elapsed),r=eta<0?"--:--":CutEta.clock(eta);
                compact=String.format(Locale.ROOT,"%.1f%% · 已用 %s · 预计剩余 %s",pct,e,r);
                text=String.format(Locale.ROOT,"   %.1f%%   ·   %d / %d 步   ·   已用 %s   ·   预计剩余 %s",pct,n,total,e,r);
            } else {
                compact="已用 "+CutEta.clock(elapsed)+" · 预计剩余 --:--";
                text="   正在统计   ·   已用 "+CutEta.clock(elapsed)+"   ·   预计剩余 --:--";
            }
        } else if(mode==MODE_DONE_OK) {
            compact="已完成 · 已用 "+CutEta.clock(elapsed);
            text="   100.0%   ·   已用 "+CutEta.clock(elapsed)+"   ·   已完成";
        } else if(mode==MODE_DONE_ERR) {
            compact="已停止 · 已用 "+CutEta.clock(elapsed);
            text="   已用 "+CutEta.clock(elapsed)+"   ·   已停止";
        } else {
            compact=""; text="";
        }
        if(!collapsed && mode==MODE_RUNNING && total==0) bar.setIndeterminate(true);
        summary.setText(compact);
        detail.setText(text);
    }
}
