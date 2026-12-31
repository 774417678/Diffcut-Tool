package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.IBinder;
import android.os.Handler;
import android.os.Looper;
import android.os.Messenger;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.database.Cursor;
import java.io.IOException;
import android.view.*;
import android.widget.*;
import java.io.File;
import java.io.FileOutputStream;
import java.util.*;
import java.util.concurrent.*;
import org.json.JSONException;
import org.json.JSONObject;

public final class MainActivity extends Activity {
    private static final int PURPLE=0xff6445ad, INK=0xff27203b, MUTED=0xff746d84;
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private SharedPreferences library;
    private LinearLayout body,topBar,detail;
    private ScrollView list,details;
    private LinearLayout panels;
    private TextView notice;
    private boolean single,showDetail,readOnly,scanFailed;
    private String selected;
    private boolean compact;
    private SharedPreferences manifestPrefs;
    private final Map<String,JSONObject> manifest=new LinkedHashMap<>();
    private boolean dirtyOrder;
    private final android.util.LruCache<String,Bitmap> icons=new android.util.LruCache<String,Bitmap>(6*1024*1024) {
        @Override protected int sizeOf(String k, Bitmap b) { return b.getByteCount(); }
    };
    private static final String AUTH="com.android.externalstorage.documents", START="primary:";
    private final Map<String,JSONObject> games=new LinkedHashMap<>();
    private final Set<String> measuring=new HashSet<>();
    private SharedPreferences settings;
    private boolean busy,showLegacy,checkingUpdate,resumed,pendingCutRescan;
    private FrameLayout root;
    private CutWindow cutWindow;
    private Messenger cutService;
    private ServiceConnection cutConnection;
    private boolean cutBound,restoreCut,restoreCutCollapsed;
    private CutSpec pendingCut;
    private final Handler cutHandler=new Handler(Looper.getMainLooper());
    private final Runnable rebindCut=this::ensureCutBound;

    private static final class CutSpec {
        final String tree,dir,source;
        CutSpec(String tree,String dir,String source) { this.tree=tree; this.dir=dir; this.source=source; }
    }
    private String installedVersion() {
        try {return getPackageManager().getPackageInfo(getPackageName(),0).versionName;}
        catch(android.content.pm.PackageManager.NameNotFoundException e) {return "未知";}
    }
    private void checkMobileUpdate() {
        if(checkingUpdate) return;
        checkingUpdate=true;
        AlertDialog progress=new AlertDialog.Builder(this).setTitle("检查移动端更新")
            .setMessage("正在查询 GitHub 的 Android 发布…").setNegativeButton("关闭",null).show();
        new Thread(()->{
            String message;
            String current=installedVersion();
            try {
                MobileUpdate.Result result=MobileUpdate.check();
                String route=result.mirror?"\n查询来源：备用镜像（可能有缓存）。":"";
                if(result.latest==null) message="当前版本："+current+"\n未找到带播放器 APK 的 Android 发布。"+route;
                else {
                    String latest=result.latest.version;
                    int cmp=MobileUpdate.compare(latest,current);
                    message="当前版本："+current+"\nGitHub 最新移动端："+latest+"\n\n"+
                        (cmp>0?"发现新版本。本次检查不会自动下载或安装。":cmp==0?"没有更新，当前已是发布版最新版本。":"没有更新，当前版本比 GitHub 已发布的移动端更新。")+route;
                }
            } catch(Exception e) {
                message="无法完成更新检查。GitHub 和备用镜像未能返回可用结果，请检查网络后重试。";
                android.util.Log.w("Diffcut","Mobile release check failed",e);
            }
            String resultText=message;
            runOnUiThread(()->{
                checkingUpdate=false;
                if(isFinishing() || isDestroyed() || !progress.isShowing()) return;
                progress.dismiss();
                new AlertDialog.Builder(this).setTitle("移动端更新").setMessage(resultText).setPositiveButton("确定",null).show();
            });
        },"mobile-update-check").start();
    }
    private String status="";
    private Bulletin news;
    private LanPanel lan;
    private int dp(int n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private GradientDrawable pill(int color,int radius) {
        GradientDrawable d=new GradientDrawable(); d.setCornerRadius(dp(radius)); d.setColor(color); return d;
    }
    private TextView text(LinearLayout p,String s,int size,int color,boolean bold) {
        TextView v=new TextView(this); v.setText(s); v.setTextSize(size); v.setTextColor(color);
        if(bold) v.setTypeface(Typeface.DEFAULT_BOLD);
        p.addView(v); return v;
    }
    private void gap(LinearLayout p,int n) { p.addView(new Space(this),1,dp(n)); }
    private LinearLayout column() { LinearLayout box=new LinearLayout(this); box.setOrientation(LinearLayout.VERTICAL); return box; }
    private TextView action(LinearLayout parent,String s,boolean fill) {
        TextView b=text(parent,s,15,fill?Color.WHITE:PURPLE,true);
        b.setBackground(PanelDialog.feedback(this,fill?PURPLE:0xfff1ebfb)); b.setGravity(Gravity.CENTER);
        b.setPadding(dp(compact?8:16),dp(6),dp(compact?8:16),dp(6)); b.setMinHeight(dp(48)); b.setFocusable(true); return b;
    }
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        library=getSharedPreferences("library",MODE_PRIVATE);
        settings=getSharedPreferences("workspace",MODE_PRIVATE);
        manifestPrefs=getSharedPreferences("manifest",MODE_PRIVATE);
        news=new Bulletin(this);
        lan=new LanPanel(this,()->{pendingCutRescan=true;maybeRescanAfterCut();});
        loadManifest();
        selected=settings.getString("selected",null);
        int bg=0xfff6f5fc;
        getWindow().setStatusBarColor(bg); getWindow().setNavigationBarColor(bg);
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        android.content.res.Configuration conf=getResources().getConfiguration();
        compact=conf.screenHeightDp<510 || conf.screenWidthDp<800;
        single=conf.screenWidthDp<560 || conf.screenWidthDp/conf.fontScale<485;
        int inset=compact?14:32;
        LinearLayout page=column();page.setBackgroundColor(bg);page.setPadding(dp(inset),0,dp(inset),0);
        topBar=new LinearLayout(this);topBar.setGravity(Gravity.CENTER_VERTICAL);page.addView(topBar,-1,-2);
        topBar.setMinimumHeight(dp(compact?58:80));
        notice=text(page,"",14,0xff8c4312,true);notice.setBackground(pill(0xffffecd4,12));
        notice.setPadding(dp(14),dp(8),dp(14),dp(8));notice.setMinHeight(dp(44));notice.setGravity(Gravity.CENTER_VERTICAL);
        notice.setOnClickListener(v->pick());
        panels=new LinearLayout(this);page.addView(panels,new LinearLayout.LayoutParams(-1,0,1));
        panels.setPadding(0,0,0,dp(compact?10:26));
        list=new ScrollView(this);list.setBackground(pill(Color.WHITE,18));list.setOverScrollMode(View.OVER_SCROLL_NEVER);
        body=column();list.addView(body);body.setPadding(dp(9),dp(compact?4:14),dp(9),dp(10));
        panels.addView(list,new LinearLayout.LayoutParams(0,-1,compact?39:34));
        panels.addView(new Space(this),dp(compact?12:24),1);
        details=new ScrollView(this);details.setFillViewport(true);details.setOverScrollMode(View.OVER_SCROLL_NEVER);
        details.setBackground(pill(Color.WHITE,18));detail=column();detail.setGravity(Gravity.CENTER_VERTICAL);
        details.addView(detail);panels.addView(details,new LinearLayout.LayoutParams(0,-1,compact?61:66));
        root=new FrameLayout(this);
        root.addView(page,new FrameLayout.LayoutParams(-1,-1));
        setContentView(root);
        news.start();
        if(state!=null) {
            restoreCut=state.getBoolean("cutVisible",false);
            restoreCutCollapsed=state.getBoolean("cutCollapsed",false);
        }
        String uri=settings.getString("tree",null);
        if(uri!=null) scan(Uri.parse(uri),false); else drawLibrary();
        ensureCutBound();
    }
    private void spacer(LinearLayout parent) { parent.addView(new Space(this),new LinearLayout.LayoutParams(0,1,1)); }
    private void oneLine(TextView t) { t.setSingleLine(); t.setEllipsize(android.text.TextUtils.TruncateAt.END); }
    private static String pathLabel(String id) {
        int colon=id.indexOf(':');
        String volume=colon<0?"":id.substring(0,colon), path=colon<0?id:id.substring(colon+1);
        String name=volume.equals("primary")?"内部存储":volume;
        if(path.isEmpty())return name;
        return (name.isEmpty()?"":name+" / ")+path.replace("/"," / ");
    }
    private String libraryLabel() {
        String saved=settings.getString("tree",null);
        return saved==null?"游戏库":pathLabel(DocumentsContract.getTreeDocumentId(Uri.parse(saved)));
    }
    private void loadManifest() {
        manifest.clear();
        try {
            JSONObject root=new JSONObject(manifestPrefs.getString("games","{}"));
            for(Iterator<String> keys=root.keys(); keys.hasNext();) {
                String id=keys.next();
                manifest.put(id,root.getJSONObject(id));
            }
        } catch(JSONException ignored) { }
    }
    private void saveManifest() {
        JSONObject root=new JSONObject();
        for(Map.Entry<String,JSONObject> game:manifest.entrySet()) try {
            root.put(game.getKey(),game.getValue());
        } catch(JSONException ignored) { }
        manifestPrefs.edit().putString("games",root.toString()).apply();
    }
    private void sortGames() {
        List<Map.Entry<String,JSONObject>> list=new ArrayList<>(games.entrySet());
        list.sort((a,b)->{
            long x=a.getValue().optLong("lastPlayed",0), y=b.getValue().optLong("lastPlayed",0);
            if(x!=y) return Long.compare(y,x);
            String p=a.getValue().optString("display",a.getValue().optString("title",""));
            String q=b.getValue().optString("display",b.getValue().optString("title",""));
            int cmp=p.compareToIgnoreCase(q);
            return cmp!=0?cmp:a.getKey().compareTo(b.getKey());
        });
        games.clear();
        for(Map.Entry<String,JSONObject> game:list) games.put(game.getKey(),game.getValue());
    }
    private File iconFile(String id) { return new File(new File(getFilesDir(),"icons"),id+".png"); }
    private Bitmap decodeIcon(byte[] data) {
        BitmapFactory.Options opts=new BitmapFactory.Options();opts.inJustDecodeBounds=true;
        BitmapFactory.decodeByteArray(data,0,data.length,opts);
        if(opts.outWidth<=0 || opts.outHeight<=0 || Math.max(opts.outWidth,opts.outHeight)>4096)return null;
        opts.inJustDecodeBounds=false;opts.inSampleSize=1;
        while(Math.max(opts.outWidth,opts.outHeight)/opts.inSampleSize>256)opts.inSampleSize*=2;
        return BitmapFactory.decodeByteArray(data,0,data.length,opts);
    }
    private Bitmap iconFor(String id) {
        Bitmap cached=icons.get(id);
        if(cached!=null) return cached;
        try {
            Bitmap bmp=decodeIcon(java.nio.file.Files.readAllBytes(iconFile(id).toPath()));
            if(bmp!=null) icons.put(id,bmp);
            return bmp;
        } catch(IOException|RuntimeException ignored) { return null; }
    }
    private void pick() {
        String saved=settings.getString("tree",null);
        Uri initial=saved==null?DocumentsContract.buildDocumentUri(AUTH,START)
            :DocumentsContract.buildDocumentUri(Uri.parse(saved).getAuthority(),DocumentsContract.getTreeDocumentId(Uri.parse(saved)));
        startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE)
            .putExtra(DocumentsContract.EXTRA_INITIAL_URI,initial)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|
                      Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION),1);
    }
    private TextView nav(String title,Runnable click){
        TextView button=action(topBar,title,false);button.setBackground(PanelDialog.feedback(this,Color.TRANSPARENT));button.setTextSize(single?13:15);
        if(!single)button.setPadding(dp(14),0,dp(14),0);
        button.setOnClickListener(v->click.run());return button;
    }
    private void guide(String saved){
        boolean missing=saved==null || scanFailed;
        LinearLayout box=column();box.setGravity(Gravity.CENTER_HORIZONTAL);
        box.setPadding(dp(12),dp(10),dp(12),dp(10));detail.addView(box,-1,-2);
        if(busy){box.addView(new ProgressBar(this));gap(box,10);text(box,"正在读取游戏目录…",16,INK,true);return;}
        String heading=scanFailed?"无法访问游戏目录":missing?"先授权游戏文件夹":"没有找到游戏";
        text(box,heading,compact?22:28,INK,true).setGravity(Gravity.CENTER);gap(box,10);
        String hint=scanFailed?status:missing?"请选择包含各款游戏的父文件夹，无需授权整个存储空间。":libraryLabel();
        text(box,hint,15,MUTED,false).setGravity(Gravity.CENTER);
        gap(box,6);
        text(box,missing?"在系统窗口点「使用此文件夹」，再点「允许」。":"每款游戏单独放一个子文件夹，例如：游戏名 / www / index.html。",14,MUTED,false).setGravity(Gravity.CENTER);
        gap(box,compact?16:26);
        TextView go=action(box,missing?(scanFailed?"重新选择并授权":"选择游戏文件夹并授权"):"重新扫描",true);
        go.setLayoutParams(new LinearLayout.LayoutParams(-2,-2));go.setMinWidth(dp(224));go.setOnClickListener(v->{if(missing)pick();else scan(Uri.parse(saved),false,true);});
        if(!missing){
            TextView change=action(box,"更换文件夹",false);change.setBackground(null);change.setOnClickListener(v->pick());
        }
    }
    @Override public void onBackPressed(){
        if(cutWindow!=null) {
            if(!cutWindow.isCollapsed()) {cutWindow.setCollapsed(true);return;}
            if(cutWindow.isBusy()) {
                new AlertDialog.Builder(this).setTitle("取消裁剪？")
                    .setMessage("正在裁剪并清理临时副本，取消后留在当前页面。")
                    .setNegativeButton("继续裁剪",null)
                    .setPositiveButton("取消裁剪",(d,i)->cutWindow.cancel()).show();
                return;
            }
            closeCutWindow(true);
            return;
        }
        if(single && showDetail){showDetail=false;drawLibrary();}else super.onBackPressed();
    }
    void newsChanged(){ if(!isDestroyed() && !isFinishing() && !single) {
        for(int i=0;i<topBar.getChildCount();i++){
            View v=topBar.getChildAt(i);
            if(v instanceof TextView && "news".equals(v.getTag())) ((TextView)v).setText(news.label());
        }
    }}
    private void drawLibrary() {
        body.removeAllViews();topBar.removeAllViews();detail.removeAllViews();details.scrollTo(0,0);
        String saved=settings.getString("tree",null);
        if(!single){
            ImageView logo=new ImageView(this);logo.setImageDrawable(getApplicationInfo().loadIcon(getPackageManager()));
            int side=dp(compact?30:38);topBar.addView(logo,side,side);topBar.addView(new Space(this),dp(10),1);
        }
        if(single && showDetail)nav("‹ 游戏库",()->{showDetail=false;drawLibrary();});
        else oneLine(text(topBar,saved==null?"Diffcut Tool":"游戏库",compact?19:24,INK,true));
        if(!single && !games.isEmpty())text(topBar,"    "+games.size()+" 款",13,MUTED,false);
        spacer(topBar);
        if(saved!=null && !games.isEmpty() && !single)nav(busy?"扫描中…":"重新扫描",()->scan(Uri.parse(saved),false,true)).setEnabled(!busy);
        if(!single || getResources().getConfiguration().screenWidthDp/getResources().getConfiguration().fontScale>=320)nav("全局按键",this::globalPad);
        if(!single)nav(news.label(),news::show).setTag("news");
        nav("设置",this::showSettings);
        notice.setVisibility(!busy && (readOnly || scanFailed && !games.isEmpty())?View.VISIBLE:View.GONE);
        notice.setText(scanFailed?status+"  ·  重新授权  ›":"目录仅可读取，无法同步游戏存档。点此重新授权  ›");
        List<String> old=new ArrayList<>(library.getAll().keySet());old.removeAll(games.keySet());Collections.sort(old);
        if(!games.containsKey(selected) && !(showLegacy && selected!=null && old.contains(selected)))
            selected=games.isEmpty()?null:games.keySet().iterator().next();
        if(selected==null && showLegacy && !old.isEmpty())selected=old.get(0);
        boolean empty=games.isEmpty() && old.isEmpty();
        if(empty)showDetail=false;
        list.setVisibility(empty || single && showDetail?View.GONE:View.VISIBLE);
        details.setVisibility(single && !empty && !showDetail?View.GONE:View.VISIBLE);
        panels.getChildAt(1).setVisibility(empty || single?View.GONE:View.VISIBLE);
        Map<String,List<Map.Entry<String,JSONObject>>> groups=new LinkedHashMap<>();
        for(Map.Entry<String,JSONObject> game:games.entrySet())
            groups.computeIfAbsent(sectionKey(game.getValue().optLong("lastPlayed",0)),k->new ArrayList<>()).add(game);
        Set<String> folded=collapsedSections();
        for(Map.Entry<String,List<Map.Entry<String,JSONObject>>> group:groups.entrySet()) {
            boolean isFolded=folded.contains(group.getKey());
            section(group.getKey(),group.getValue().size(),isFolded);
            if(!isFolded) for(Map.Entry<String,JSONObject> game:group.getValue()) item(game.getKey(),game.getValue(),false);
        }
        if(single && games.isEmpty() && !empty)action(body,"授权游戏文件夹",true).setOnClickListener(v->pick());
        if(!old.isEmpty()) {
            gap(body,4);
            TextView toggle=text(body,(showLegacy?"▾  ":"▸  ")+"旧版快捷方式  ·  "+old.size(),13,MUTED,false);
            toggle.setPadding(dp(8),dp(14),0,dp(14));toggle.setMinHeight(dp(48));toggle.setFocusable(true);
            toggle.setOnClickListener(v->{showLegacy=!showLegacy;drawLibrary();});
            if(showLegacy) for(String id:old) try { item(id,new JSONObject(library.getString(id,"")),true); }
                catch(org.json.JSONException ignored) { }
        }
        if(detail.getChildCount()==0){
            if(selected!=null && games.containsKey(selected))showGame(selected,games.get(selected),false);
            else guide(saved);
        }
    }
    private void item(String id,JSONObject entry,boolean legacy) {
        boolean active=id.equals(selected);
        String folder=entry.optString("title"),name=entry.optString("display",folder);
        LinearLayout row=new LinearLayout(this);row.setGravity(Gravity.CENTER_VERTICAL);row.setFocusable(true);
        int y=dp(compact?6:12);row.setPadding(dp(10),y,dp(10),y);row.setMinimumHeight(dp(48));
        row.setBackground(PanelDialog.feedback(this,active?0xffede7ff:Color.WHITE));body.addView(row,-1,-2);
        row.setOnClickListener(v->{selected=id;showDetail=single;settings.edit().putString("selected",id).apply();drawLibrary();});
        int side=dp(compact?30:44);ImageView icon=gameIcon(id);
        row.addView(icon,side,side);row.addView(new Space(this),dp(10),1);
        LinearLayout info=column();row.addView(info,new LinearLayout.LayoutParams(0,-2,1));
        oneLine(text(info,name,compact?14:16,active?PURPLE:INK,true));
        if(!folder.equals(name))oneLine(text(info,folder,12,MUTED,false));
        if(active)showGame(id,entry,legacy);
    }
    private ImageView gameIcon(String id){
        ImageView icon=new ImageView(this);Bitmap bmp=iconFor(id);
        if(bmp!=null)icon.setImageBitmap(bmp);else icon.setImageDrawable(getApplicationInfo().loadIcon(getPackageManager()));
        return icon;
    }
    private void showGame(String id,JSONObject entry,boolean legacy){
        String uri=entry.optString("tree"),folder=entry.optString("title"),name=entry.optString("display",folder);
        LinearLayout panel=column();detail.addView(panel,-1,-2);
        int pad=dp(compact?18:32);panel.setPadding(pad,dp(compact?12:24),pad,dp(compact?10:24));
        if(!compact && getResources().getConfiguration().screenHeightDp>=600){
            FrameLayout hero=new FrameLayout(this);hero.setBackground(pill(0xff57479a,16));hero.setClipToOutline(true);
            panel.addView(hero,-1,dp(158));hero.addView(new LibrarySky(this),-1,-1);
            hero.addView(gameIcon(id),new FrameLayout.LayoutParams(dp(96),dp(96),Gravity.CENTER));gap(panel,20);
        }
        text(panel,"RPG Maker "+entry.optString("engine")+(entry.optBoolean("dcp")?"   ·   DCP 加密":"")+(entry.optBoolean("delta")?"   ·   Delta":"")+(entry.optBoolean("translation")?"   ·   外挂译表":""),13,PURPLE,true);
        gap(panel,5);TextView main=text(panel,name,compact?21:28,INK,true);main.setMaxLines(2);main.setEllipsize(android.text.TextUtils.TruncateAt.END);
        gap(panel,4);TextView path=text(panel,(legacy?"旧版快捷方式  /  ":libraryLabel()+"  /  ")+folder,13,MUTED,false);
        oneLine(path);path.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        if(!legacy) {
            String label=entry.optBoolean("measured",false)
                ?SizeFormat.bytes(entry.optLong("bytes",0))+"  ·  "+SizeFormat.files(entry.optLong("files",0))
                :entry.optBoolean("measureFailed",false)?"无法统计大小":"正在统计大小…";
            text(panel,"大小   "+label,13,MUTED,false);
            if(!entry.optBoolean("measured",false) && !entry.optBoolean("measureFailed",false)) measure(id,entry);
        }
        gap(panel,compact?16:26);
        TextView play=action(panel,"▶   开始游戏",true);play.setTextSize(17);play.setMinHeight(dp(compact?48:56));
        play.setOnClickListener(v->{
            if(!play.isEnabled()) return;
            play.setEnabled(false);
            play.postDelayed(()->play.setEnabled(true),1200);
            JSONObject record=games.containsKey(id)?games.get(id):manifest.get(id);
            if(record!=null) try {
                record.put("lastPlayed",System.currentTimeMillis());
                saveManifest(); dirtyOrder=true;
            } catch(JSONException ignored) { }
            startActivity(new Intent(this,PlayerActivity.class).putExtra("id",id).putExtra("tree",uri)
                .putExtra("exe",entry.optString("exe","")));
        });
        gap(panel,compact?6:12);
        LinearLayout buttons=new LinearLayout(this);panel.addView(buttons,-1,-2);
        secondary(buttons,"虚拟按键",()->startActivity(new Intent(this,PadEditor.class).putExtra("id",id)));
        secondary(buttons,"渲染模式",()->new RendererSettings(this,id,entry.optString("engine")).choose(this));
        if(!legacy)secondary(buttons,entry.optBoolean("processed")?"已裁剪":"本地裁剪",()->openCut(folder,entry.optBoolean("processed")));
        if(!legacy) {
            gap(panel,8);
            if(!entry.optBoolean("processed")){
                TextView send=action(panel,"局域网裁剪   ·   发送到电脑",false);
                send.setOnClickListener(v->{
                    String saved=settings.getString("tree",null);
                    if(saved==null || readOnly){pick();return;}
                    lan.show(saved,folder);
                });
                gap(panel,8);
            }
            String exe=entry.optString("exe","");
            TextView exeButton=action(panel,"EXE 资源覆盖   "+(exe.isEmpty()?"自动":exe),false);
            exeButton.setGravity(Gravity.CENTER_VERTICAL|Gravity.LEFT);
            exeButton.setOnClickListener(v->chooseExe(id,entry));
        }
        if(legacy) {
            gap(panel,10);action(panel,"移除快捷方式",false).setOnClickListener(v->new AlertDialog.Builder(this).setTitle("移除「"+folder+"」？")
                .setMessage("仅移除旧快捷方式，不删除游戏。移动到新目录时，旧存档不会自动跟随。")
                .setNegativeButton("取消",null).setPositiveButton("移除",(d,i)->{
                    library.edit().remove(id).apply();
                    try {getContentResolver().releasePersistableUriPermission(Uri.parse(uri),Intent.FLAG_GRANT_READ_URI_PERMISSION);}
                    catch(SecurityException ignored) { }
                    drawLibrary();
                }).show());
        }
    }
    private void secondary(LinearLayout row,String title,Runnable click){
        TextView t=action(row,title,false);t.setBackground(PanelDialog.feedback(this,Color.TRANSPARENT));t.setTextSize(14);t.setPadding(0,0,0,0);
        t.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));t.setOnClickListener(v->click.run());
    }
    private static String sectionKey(long lastPlayed) {
        if(lastPlayed<=0) return "never";
        if(System.currentTimeMillis()-lastPlayed<7L*24*60*60*1000) return "recent";
        Calendar c=Calendar.getInstance();c.setTimeInMillis(lastPlayed);
        return String.format(Locale.ROOT,"%04d-%02d",c.get(Calendar.YEAR),c.get(Calendar.MONTH)+1);
    }
    private static String sectionLabel(String key) {
        if("recent".equals(key)) return "最近";
        if("never".equals(key)) return "从未游玩";
        int dash=key.indexOf('-');
        int year=Integer.parseInt(key.substring(0,dash)),month=Integer.parseInt(key.substring(dash+1));
        return year==Calendar.getInstance().get(Calendar.YEAR)?month+"月":year+"年"+month+"月";
    }
    private Set<String> collapsedSections() {
        return new HashSet<>(settings.getStringSet("collapsed",Collections.emptySet()));
    }
    private void toggleSection(String key) {
        Set<String> folded=collapsedSections();
        if(!folded.remove(key)) folded.add(key);
        settings.edit().putStringSet("collapsed",folded).apply();
        drawLibrary();
    }
    private void section(String key,int count,boolean folded) {
        LinearLayout head=new LinearLayout(this);head.setGravity(Gravity.CENTER_VERTICAL);
        head.setFocusable(true);head.setPadding(dp(8),0,dp(8),0);head.setMinimumHeight(dp(compact?36:46));
        body.addView(head,-1,-2);
        text(head,(folded?"▸  ":"▾  ")+sectionLabel(key),13,INK,true);spacer(head);
        text(head,String.valueOf(count),12,MUTED,false);
        head.setOnClickListener(v->toggleSection(key));
    }
    private void openCut(String folder,boolean processed) {
        if(processed) {
            new AlertDialog.Builder(this).setTitle("RPG 本地裁剪")
                .setMessage("当前游戏已有裁剪或共享标记，请选择未裁剪原版。")
                .setNegativeButton("关闭",null).show();
            return;
        }
        String saved=settings.getString("tree",null);
        if(saved==null || readOnly) {pick();return;}
        if(cutWindow!=null) {
            if(cutWindow.isChecking()) {
                pendingCut=new CutSpec(saved,DocumentsContract.getTreeDocumentId(Uri.parse(saved)),folder);
                ensureCutBound();
                return;
            }
            if(cutWindow.isBusy()) {
                cutWindow.bringToFront();
                cutWindow.expand();
                Toast.makeText(this,"已有裁剪任务正在进行",Toast.LENGTH_SHORT).show();
                return;
            }
            closeCutWindow(true);
        }
        pendingCut=new CutSpec(saved,DocumentsContract.getTreeDocumentId(Uri.parse(saved)),folder);
        if(cutService!=null) startPendingCut(); else ensureCutBound();
    }
    private final CutWindow.Listener cutListener=new CutWindow.Listener() {
        @Override public void onCutFinished(boolean success) {
            pendingCut=null;
            if(!success) return;
            pendingCutRescan=true;
            maybeRescanAfterCut();
        }
        @Override public void onCutClosed(CutWindow window) {
            window.release();
            if(window.getParent() instanceof ViewGroup) ((ViewGroup)window.getParent()).removeView(window);
            if(cutWindow==window) cutWindow=null;
            restoreCut=false;
            startPendingCut();
        }
    };
    private void startPendingCut() {
        if(pendingCut==null || cutService==null) return;
        CutSpec spec=pendingCut;pendingCut=null;
        if(cutWindow!=null) closeCutWindow(true);
        CutWindow window=new CutWindow(this,cutService,cutListener);
        cutWindow=window;
        window.attach(root);
        window.prepare(spec.tree,spec.dir,spec.source);
    }
    private void closeCutWindow(boolean clearService) {
        if(cutWindow==null) return;
        CutWindow window=cutWindow;
        cutWindow=null;
        window.close(clearService);
    }
    private void ensureCutBound() {
        if(cutBound || isFinishing() || isDestroyed()) return;
        cutHandler.removeCallbacks(rebindCut);
        cutConnection=new ServiceConnection() {
            @Override public void onServiceConnected(ComponentName name,IBinder binder) {
                if(cutConnection!=this) return;
                cutService=new Messenger(binder);
                if(cutWindow==null) {
                    cutWindow=new CutWindow(MainActivity.this,cutService,cutListener);
                    cutWindow.setVisibility(View.INVISIBLE);
                    cutWindow.attach(root);
                    if(restoreCut && restoreCutCollapsed) cutWindow.setCollapsed(true);
                }
                restoreCut=false;
                cutWindow.reconnect(cutService);
            }
            @Override public void onServiceDisconnected(ComponentName name) { lost(); }
            @Override public void onBindingDied(ComponentName name) { lost(); }
            @Override public void onNullBinding(ComponentName name) { lost(); }
            private void lost() {
                if(cutConnection!=this) return;
                unbindCut();
                if(cutWindow!=null) cutWindow.serviceDisconnected();
                cutHandler.postDelayed(rebindCut,350);
            }
        };
        cutBound=bindService(new Intent(this,CutService.class),cutConnection,BIND_AUTO_CREATE);
        if(!cutBound) {
            unbindCut(); pendingCut=null; restoreCut=false;
            if(cutWindow!=null) cutWindow.serviceDisconnected();
            Toast.makeText(this,"无法启动本地裁剪服务",Toast.LENGTH_LONG).show();
        }
    }
    private void unbindCut() {
        ServiceConnection connection=cutConnection;
        cutBound=false; cutConnection=null; cutService=null;
        if(connection!=null) try {unbindService(connection);} catch(IllegalArgumentException ignored) { }
    }
    private void maybeRescanAfterCut() {
        if(!pendingCutRescan || !resumed || busy || isFinishing() || isDestroyed()) return;
        String saved=settings.getString("tree",null);
        pendingCutRescan=false;
        if(saved!=null) scan(Uri.parse(saved),false);
    }
    private void measure(String id,JSONObject entry) {
        if(measuring.contains(id)) return;
        String uri=entry.optString("tree");
        if(uri.isEmpty()) return;
        measuring.add(id);JSONObject target=entry;
        worker.execute(()->{
            GameTree.SizeStats measured=null;
            try { measured=new GameTree(MainActivity.this,Uri.parse(uri)).sizeStats(); }
            catch(Exception ignored) { }
            final GameTree.SizeStats stats=measured;
            runOnUiThread(()->{
                measuring.remove(id);
                if(isDestroyed()) return;
                try {
                    if(stats!=null) {
                        target.put("bytes",stats.bytes);target.put("files",stats.files);target.put("measured",true);
                        saveManifest();
                    } else target.put("measureFailed",true);
                } catch(JSONException ignored) { }
                if(id.equals(selected)) drawLibrary();
            });
        });
    }
    private void chooseExe(String id,JSONObject entry) {
        if(busy) return;
        String uri=entry.optString("tree");
        if(uri.isEmpty()) return;
        worker.execute(()->{
            List<String> exes; String error=null;
            try { exes=GameTree.findExeFiles(MainActivity.this,Uri.parse(uri)); }
            catch(Exception e) {
                exes=null;
                error=e.getMessage()==null?"无法读取游戏目录":e.getMessage();
            }
            final List<String> found=exes; final String message=error;
            runOnUiThread(()->{
                if(isFinishing() || isDestroyed()) return;
                if(found==null) {
                    Toast.makeText(this,message,Toast.LENGTH_LONG).show();
                    return;
                }
                if(found.isEmpty()) {
                    Toast.makeText(this,"游戏目录内未找到 EXE 文件",Toast.LENGTH_LONG).show();
                    return;
                }
                List<String> choices=new ArrayList<>();
                choices.add("自动（默认）");
                choices.addAll(found);
                String current=entry.optString("exe","");
                int checked=0;
                for(int i=0;i<found.size();i++)
                    if(found.get(i).equalsIgnoreCase(current)) {checked=i+1;break;}
                new AlertDialog.Builder(this).setTitle("选择 EnigmaVB 资源覆盖")
                    .setSingleChoiceItems(choices.toArray(new String[0]),checked,(dialog,which)->{
                        try {
                            String selected=which==0?"":choices.get(which);
                            if(selected.isEmpty()) entry.remove("exe"); else entry.put("exe",selected);
                            manifest.put(id,entry);
                            saveManifest();
                        } catch(JSONException ignored) { }
                        dialog.dismiss();
                        drawLibrary();
                        Toast.makeText(this,"已保存选择，启动时将检查 EXE 资源",Toast.LENGTH_SHORT).show();
                    })
                    .setNegativeButton("取消",null).show();
            });
        });
    }
    private void metadata(GameTree game,String id,JSONObject out) {
        try {
            byte[] data=DeltaImages.read(game,"data/System.json",1024*1024);
            String title=new JSONObject(new String(data,java.nio.charset.StandardCharsets.UTF_8)).optString("gameTitle","").trim();
            if(!title.isEmpty() && title.length()<=160)out.put("display",title);
        } catch(Exception ignored) { }
        try {
            if(game.exists("js/cgt-mtool.js") && game.size("__diffcut/translation.json")>0)out.put("translation",true);
        } catch(Exception ignored) { }
        try {
            byte[] data=DeltaImages.read(game,"icon/icon.png",2*1024*1024);
            Bitmap b=decodeIcon(data);
            if(b==null)return;
            icons.put(id,b);
            File file=iconFile(id),dir=file.getParentFile();
            if(!dir.isDirectory() && !dir.mkdirs())return;
            try(FileOutputStream stream=new FileOutputStream(file)) { stream.write(data); }
        } catch(Exception ignored) { }
    }
    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if(request!=1 || result!=RESULT_OK || data==null || data.getData()==null) return;
        scan(data.getData(),true);
    }
    @Override protected void onResume() {
        super.onResume();
        resumed=true;
        lan.resume();
        if(!busy && !games.isEmpty()){
            String saved=settings.getString("tree",null);
            boolean read=false,write=false;
            for(UriPermission grant:getContentResolver().getPersistedUriPermissions()){
                if(grant.getUri().toString().equals(saved)){
                    read=grant.isReadPermission();write=grant.isWritePermission();break;
                }
            }
            if(!read){
                games.clear();scanFailed=true;showDetail=false;status="游戏目录权限已失效，请重新授权。";
            }
            boolean nowReadOnly=read && !write;
            if(!read || readOnly!=nowReadOnly){readOnly=nowReadOnly;drawLibrary();}
        }
        if(dirtyOrder) { dirtyOrder=false; sortGames(); drawLibrary(); }
        maybeRescanAfterCut();
    }
    @Override protected void onPause() {
        resumed=false;
        lan.pause();
        super.onPause();
    }
    @Override protected void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putBoolean("cutVisible",cutWindow!=null);
        state.putBoolean("cutCollapsed",cutWindow!=null && cutWindow.isCollapsed());
    }
    private void scan(Uri tree,boolean first) { scan(tree,first,false); }
    private void scan(Uri tree,boolean first,boolean force) {
        if(busy) return;
        busy=true; status="正在扫描…"; drawLibrary();
        Map<String,JSONObject> cache=new HashMap<>();
        for(Map.Entry<String,JSONObject> game:manifest.entrySet()) try {
            cache.put(game.getKey(),new JSONObject(game.getValue().toString()));
        } catch(JSONException ignored) { }
        worker.execute(()->{
            Map<String,JSONObject> found=new LinkedHashMap<>();
            String message; boolean success=false,writable=false;
            try {
                String base=DocumentsContract.getTreeDocumentId(tree);
                if(!AUTH.equals(tree.getAuthority()) || base==null || base.isEmpty())
                    throw new IOException("请选择内部存储或存储卡中的可写目录。");
                ContentResolver cr=getContentResolver();
                String dir=base;
                int ignored=0,dcp=0;
                for(Map.Entry<String,Folder> item:directories(tree,dir).entrySet()) {
                    if(item.getKey().startsWith(".")) continue;
                    Folder folder=item.getValue();
                    if(!folder.doc.equals(dir+"/"+item.getKey())) continue;
                    // Stable across root/game grants, matching the old single-folder identity.
                    String identity=DocumentsContract.buildTreeDocumentUri(tree.getAuthority(),folder.doc).toString();
                    String id=UUID.nameUUIDFromBytes(identity.getBytes(java.nio.charset.StandardCharsets.UTF_8)).toString().replace("-","");
                    Uri uri=DocumentsContract.buildDocumentUriUsingTree(tree,folder.doc);
                    JSONObject prev=cache.get(id);
                    if(!force && prev!=null && folder.mtime>0 && prev.optInt("v",0)==1 && prev.optLong("mtime",-1)==folder.mtime) {
                        // Reuse the manifest entry, but always point it at the currently authorized tree.
                        prev.put("tree",uri.toString()); found.put(id,prev); continue;
                    }
                    try {
                        GameTree game=new GameTree(this,uri);
                        JSONObject entry=new JSONObject().put("v",1).put("tree",uri.toString()).put("title",game.title)
                            .put("engine",game.engine).put("delta",game.delta).put("mtime",folder.mtime)
                            .put("dcp",game.dcp).put("dcpKey",game.dcpKeyProblem()==null)
                            .put("processed",!game.dcp && (game.delta || game.exists("js/cgt-webp.json") || game.exists("js/cgt-audio.json") || game.shared()));
                        if(prev!=null) entry.put("lastPlayed",prev.optLong("lastPlayed",0));
                        if(prev!=null && prev.has("exe")) entry.put("exe",prev.optString("exe",""));
                        if(!game.dcp) metadata(game,id,entry);
                        found.put(id,entry);
                    } catch(IOException bad) {
                        ignored++;
                        if(bad.getMessage()!=null && bad.getMessage().contains("DCP")) dcp++;
                    }
                }
                if(first) {
                    cr.takePersistableUriPermission(tree,Intent.FLAG_GRANT_READ_URI_PERMISSION);
                    try {cr.takePersistableUriPermission(tree,Intent.FLAG_GRANT_WRITE_URI_PERMISSION);}
                    catch(SecurityException readOnly) { }
                    String previous=settings.getString("tree",null);
                    settings.edit().putString("tree",tree.toString()).apply();
                    if(previous!=null && !previous.equals(tree.toString())) {
                        try { cr.releasePersistableUriPermission(Uri.parse(previous),Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION); }
                        catch(SecurityException ignoredGrant) { }
                    }
                }
                for(UriPermission grant:cr.getPersistedUriPermissions())
                    if(tree.equals(grant.getUri()) && grant.isWritePermission())writable=true;
                success=true;
                message=dcp>0?"跳过 "+ignored+" 个未识别的文件夹（含 "+dcp+" 个读取失败的 DCP 加密包）。"
                    :ignored>0?"跳过 "+ignored+" 个未识别的文件夹。":"";
            } catch(Exception e) {
                message=e instanceof IOException && e.getMessage()!=null?e.getMessage():"无法读取游戏库，请重新授权目录。";
            }
            final String result=message; final boolean ok=success,write=writable;
            runOnUiThread(()->{
                if(isDestroyed())return;
                if(ok){
                    for(Map.Entry<String,JSONObject> game:found.entrySet()) {
                        JSONObject old=manifest.get(game.getKey());
                        if(old!=null) try {
                            if(old.optLong("lastPlayed",0)>game.getValue().optLong("lastPlayed",0))
                                game.getValue().put("lastPlayed",old.optLong("lastPlayed",0));
                            if(old.has("exe")) game.getValue().put("exe",old.optString("exe"));
                            else game.getValue().remove("exe");
                        } catch(JSONException badEntry) { }
                        manifest.put(game.getKey(),game.getValue());
                    }
                    saveManifest();
                    games.clear(); games.putAll(found); sortGames();
                    readOnly=!write; if(first)showDetail=false;
                }else if(!first){games.clear();readOnly=false;showDetail=false;}
                scanFailed=!ok;busy=false;status=result;drawLibrary();
                if(ok && force && !result.isEmpty())Toast.makeText(this,result,Toast.LENGTH_SHORT).show();
                if(pendingCutRescan) maybeRescanAfterCut();
            });
        });
    }
    private static final class Folder {
        final String doc; final long mtime;
        Folder(String doc,long mtime) { this.doc=doc; this.mtime=mtime; }
    }
    private Map<String,Folder> directories(Uri tree,String parent) throws IOException {
        Map<String,Folder> folders=new TreeMap<>();
        Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
        String[] cols={Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE,Document.COLUMN_LAST_MODIFIED};
        try(Cursor c=getContentResolver().query(children,cols,null,null,null)) {
            if(c==null) throw new IOException("无法读取目录，请重新授权。");
            int mtime=c.getColumnIndex(Document.COLUMN_LAST_MODIFIED);
            while(c.moveToNext()) if(Document.MIME_TYPE_DIR.equals(c.getString(2)))
                folders.put(c.getString(1),new Folder(c.getString(0),mtime<0||c.isNull(mtime)?0:c.getLong(mtime)));
        }
        return folders;
    }
    static final int DEFAULT_DELTA_WORKERS=6, MAX_DELTA_WORKERS=8;
    static int deltaWorkers(android.content.SharedPreferences prefs) {
        return Math.max(0,Math.min(MAX_DELTA_WORKERS,prefs.getInt("deltaWorkers",DEFAULT_DELTA_WORKERS)));
    }
    private void globalPad(){startActivity(new Intent(this,PadEditor.class).putExtra("id",PadConfig.GLOBAL));}
    private void showSettings() {
        PanelDialog dialog=new PanelDialog(this,"完成");
        String saved=settings.getString("tree",null);
        LinearLayout files=dialog.page("目录与存档");
        dialog.link(files,saved==null?"选择游戏文件夹并授权":"更换目录或重新授权",saved==null?"选择包含各游戏文件夹的父目录":libraryLabel(),()->{dialog.dismiss();pick();});
        if(saved!=null)dialog.link(files,"重新扫描","重新读取游戏信息和图标",()->{dialog.dismiss();scan(Uri.parse(saved),false,true);});
        dialog.link(files,"存档位置",saved==null || scanFailed?"请授权可读写的游戏目录":readOnly?"仅可读取，请重新授权":"游戏目录下的 save 文件夹",()->
            new AlertDialog.Builder(this).setTitle("存档与授权").setMessage("授权后优先读写各游戏的 save 文件夹。已有电脑档不会被旧手机档覆盖。请先退出游戏，再从电脑替换存档。")
                .setPositiveButton("知道了",null).show());
        LinearLayout render=dialog.page("渲染设置");
        dialog.toggle(render,"自动选择渲染模式","优先内置 Gecko，关闭则用系统 WebView。单款游戏的选择优先。",settings.getBoolean("gecko",true),on->settings.edit().putBoolean("gecko",on).apply());
        dialog.toggle(render,"大纹理兼容","缩小超出 GPU 上限的图片，避免黑块。",settings.getBoolean("largeTextures",true),on->settings.edit().putBoolean("largeTextures",on).apply());
        text(render,"更改自动保存，下次启动游戏生效。",13,MUTED,false);
        LinearLayout perf=dialog.page("差分性能");
        String[] modes=new String[MAX_DELTA_WORKERS+1];modes[0]="单线程";
        for(int i=1;i<modes.length;i++)modes[i]=i+" 个 Worker"+(i==DEFAULT_DELTA_WORKERS?"（默认）":"");
        Spinner workers=new Spinner(dialog.getContext());
        ArrayAdapter<String> adapter=new ArrayAdapter<>(dialog.getContext(),android.R.layout.simple_spinner_item,modes);
        adapter.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);workers.setAdapter(adapter);
        workers.setSelection(deltaWorkers(settings));workers.setMinimumHeight(dp(48));
        workers.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener(){
            public void onNothingSelected(AdapterView<?> parent){}
            public void onItemSelected(AdapterView<?> parent,View v,int pos,long row){
                if(deltaWorkers(settings)!=pos)settings.edit().putInt("deltaWorkers",pos).apply();
            }
        });
        gap(perf,10);text(perf,"差分图重建并行数",16,INK,true);perf.addView(workers,-1,-2);
        dialog.toggle(perf,"RGBA 直传","适用于 MV 1.6 / MZ 1.7–1.9，插件显示异常时关闭。",settings.getBoolean("deltaRgba",true),on->settings.edit().putBoolean("deltaRgba",on).apply());
        text(perf,"更改自动保存，下次启动游戏生效。",13,MUTED,false);
        LinearLayout more=dialog.page("通用");
        dialog.link(more,"全局按键","未设置独立布局的游戏共用此配置",()->{dialog.dismiss();globalPad();});
        dialog.link(more,"局域网收发与裁剪","绑定电脑后，停留在游戏库即可接收游戏",()->lan.show(null,null));
        dialog.link(more,news.label(),"启动时自动检查新版和公告",news::show);
        dialog.link(more,"检查移动端更新","Diffcut Tool   /   "+installedVersion(),this::checkMobileUpdate);
        dialog.show();
    }
    @Override protected void onDestroy() {
        if(cutWindow!=null) {cutWindow.release();cutWindow=null;}
        lan.close();
        cutHandler.removeCallbacks(rebindCut);
        unbindCut();
        worker.shutdownNow();
        super.onDestroy();
    }
}
