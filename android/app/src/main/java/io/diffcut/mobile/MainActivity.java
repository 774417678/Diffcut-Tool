package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.database.Cursor;
import java.io.IOException;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.concurrent.*;
import org.json.JSONObject;

public final class MainActivity extends Activity {
    private static final int PURPLE=0xff704ab0, INK=0xff27203b, MUTED=0xff746d84;
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private SharedPreferences library;
    private LinearLayout body,topBar,detail;
    private ScrollView details;
    private String selected;
    private boolean compact;
    private final android.util.LruCache<String,Bitmap> icons=new android.util.LruCache<String,Bitmap>(6*1024*1024) {
        @Override protected int sizeOf(String k, Bitmap b) { return b.getByteCount(); }
    };
    private static final String AUTH="com.android.externalstorage.documents", ROOT="primary:DiffcutTool";
    private final Map<String,JSONObject> games=new LinkedHashMap<>();
    private SharedPreferences settings;
    private boolean busy,showLegacy,checkingUpdate;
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
        b.setBackground(pill(fill?PURPLE:0xfff1ebfb,16)); b.setGravity(Gravity.CENTER);
        b.setPadding(dp(compact?10:16),dp(9),dp(compact?10:16),dp(9)); b.setMinHeight(dp(48)); b.setFocusable(true); return b;
    }
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        library=getSharedPreferences("library",MODE_PRIVATE);
        settings=getSharedPreferences("workspace",MODE_PRIVATE);
        selected=settings.getString("selected",null);
        int bg=0xfff6f5fc;
        getWindow().setStatusBarColor(bg); getWindow().setNavigationBarColor(bg);
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        android.content.res.Configuration conf=getResources().getConfiguration();
        compact=conf.screenHeightDp<510 || conf.screenWidthDp<800;
        int inset=compact?14:32;
        LinearLayout page=column(); page.setBackgroundColor(bg);page.setPadding(dp(inset),0,dp(inset),0);
        topBar=new LinearLayout(this);topBar.setGravity(Gravity.CENTER_VERTICAL);page.addView(topBar,-1,dp(compact?60:92));
        LinearLayout panels=new LinearLayout(this);page.addView(panels,new LinearLayout.LayoutParams(-1,0,1));
        panels.setPadding(0,0,0,dp(compact?10:26));
        ScrollView list=new ScrollView(this); list.setBackground(pill(Color.WHITE,22));
        body=column();list.addView(body);body.setPadding(dp(12),dp(compact?10:20),dp(12),dp(14));
        panels.addView(list,new LinearLayout.LayoutParams(0,-1,compact?36:32));
        panels.addView(new Space(this),dp(compact?12:24),1);
        details=new ScrollView(this);details.setFillViewport(true);
        detail=column(); details.addView(detail); panels.addView(details,new LinearLayout.LayoutParams(0,-1,compact?64:68));
        setContentView(page);
        String uri=settings.getString("tree",null);
        if(uri!=null) scan(Uri.parse(uri),false); else drawLibrary();
    }
    private void spacer(LinearLayout parent) { parent.addView(new Space(this),new LinearLayout.LayoutParams(0,1,1)); }
    private void oneLine(TextView t) { t.setSingleLine(); t.setEllipsize(android.text.TextUtils.TruncateAt.END); }
    private boolean hasRoot() {
        // Directory visibility varies with scoped storage. The picker remains authoritative.
        return new java.io.File(android.os.Environment.getExternalStorageDirectory(),"DiffcutTool").isDirectory();
    }
    private void setup() {
        if(hasRoot()) {pick();return;}
        new AlertDialog.Builder(this).setTitle("初始化游戏库")
            .setMessage("创建位置：内部存储 / DiffcutTool / game\n\n系统已预填 DiffcutTool。请在内部存储根目录点「保存」，再点「使用此文件夹」授权。应用会创建 game。\n\n如果已有目录，请直接授权，不要重复创建。")
            .setPositiveButton("创建目录",(d,i)->createRoot()).setNeutralButton("已有目录",(d,i)->pick()).setNegativeButton("取消",null).show();
    }
    private void createRoot() {
        if(hasRoot()) {pick();return;}
        try {
            Intent request=new Intent(Intent.ACTION_CREATE_DOCUMENT).setType(Document.MIME_TYPE_DIR)
                .putExtra(Intent.EXTRA_TITLE,"DiffcutTool").putExtra(Intent.EXTRA_LOCAL_ONLY,true)
                .putExtra(DocumentsContract.EXTRA_INITIAL_URI,DocumentsContract.buildDocumentUri(AUTH,"primary:"));
            startActivityForResult(request,8);
        } catch(ActivityNotFoundException e) {createFallback();}
    }
    private void createFallback() {
        new AlertDialog.Builder(this).setTitle("未获得 DiffcutTool 目录")
            .setMessage("请在系统目录选择器中进入内部存储，选择 DiffcutTool。如果系统不支持预填创建，可在选择器内用「新建文件夹」创建它，再点「使用此文件夹」。不会使用或删除其他路径。")
            .setPositiveButton("选择目录",(d,i)->pick()).setNegativeButton("取消",null).show();
    }
    private void pick() {
        startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE)
            .putExtra(DocumentsContract.EXTRA_INITIAL_URI,DocumentsContract.buildDocumentUri(AUTH,ROOT))
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|
                      Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION),1);
    }
    private void drawLibrary() {
        body.removeAllViews(); topBar.removeAllViews(); detail.removeAllViews(); details.scrollTo(0,0);
        String saved=settings.getString("tree",null);
        ImageView logo=new ImageView(this);logo.setImageDrawable(getApplicationInfo().loadIcon(getPackageManager()));
        int side=dp(compact?34:44);topBar.addView(logo,side,side);topBar.addView(new Space(this),dp(12),1);
        LinearLayout branding=column();topBar.addView(branding,new LinearLayout.LayoutParams(0,-2,1));
        oneLine(text(branding,"Diffcut Tool",compact?18:24,INK,true));
        oneLine(text(branding,"ANDROID    /    "+installedVersion(),10,PURPLE,true));
        if(saved!=null) {
            TextView refresh=action(topBar,busy?"扫描中…":"重新扫描",false);
            refresh.setEnabled(!busy); refresh.setOnClickListener(v->scan(Uri.parse(saved),false));
            topBar.addView(new Space(this),dp(10),1);
        }
        action(topBar,"设置",false).setOnClickListener(v->showSettings());
        LinearLayout title=new LinearLayout(this); title.setGravity(Gravity.CENTER_VERTICAL); body.addView(title);
        title.setPadding(dp(8),0,dp(8),0);text(title,"游戏库",compact?17:21,INK,true);spacer(title);
        text(title,games.size()+" 款",13,MUTED,false);
        gap(body,compact?10:18);
        List<String> old=new ArrayList<>(library.getAll().keySet());old.removeAll(games.keySet());Collections.sort(old);
        if(!games.containsKey(selected) && !(showLegacy && selected!=null && old.contains(selected)))
            selected=games.isEmpty()?null:games.keySet().iterator().next();
        for(Map.Entry<String,JSONObject> game:games.entrySet()) item(game.getKey(),game.getValue(),false);
        if(games.isEmpty()) { text(body,busy?"正在读取目录…":"暂无游戏",14,MUTED,false).setPadding(dp(8),0,0,0); gap(body,12); }
        if(!old.isEmpty()) {
            gap(body,4);
            TextView toggle=text(body,(showLegacy?"▾  ":"▸  ")+"旧版快捷方式  ·  "+old.size(),13,MUTED,false);
            toggle.setPadding(dp(8),dp(14),0,dp(14));toggle.setMinHeight(dp(48));toggle.setFocusable(true);
            toggle.setOnClickListener(v->{showLegacy=!showLegacy;drawLibrary();});
            if(showLegacy) for(String id:old) try { item(id,new JSONObject(library.getString(id,"")),true); }
                catch(org.json.JSONException ignored) { }
        }
        if(detail.getChildCount()==0) {
            int pad=compact?16:32; detail.setPadding(dp(pad),dp(pad),dp(pad),dp(pad)); detail.setBackground(pill(Color.WHITE,22));
            text(detail,busy?"正在扫描…":"添加本地游戏",compact?20:26,INK,true); gap(detail,12);
            text(detail,"内部存储 / DiffcutTool / game",16,PURPLE,true);gap(detail,12);
            if(saved==null) {
                text(detail,"首次使用可直接创建目录。按系统提示确认保存并授权，应用将自动补齐 game 子目录。",15,MUTED,false);
                gap(detail,12);
                action(detail,hasRoot()?"授权已有 DiffcutTool":"创建并授权 DiffcutTool",true).setOnClickListener(v->setup());
                if(!hasRoot()) {gap(detail,8);action(detail,"已有目录，直接授权",false).setOnClickListener(v->pick());}
            } else text(detail,"将每款游戏放进 game 下的独立文件夹，无需区分引擎。复制后点「重新扫描」。",15,MUTED,false);
            gap(detail,14);text(detail,"支持 游戏名/index.html 或 游戏名/www/index.html",13,MUTED,false);
        }
        if(!status.isEmpty()&&!busy) {gap(detail,8); text(detail,status,14,0xff92441b,false);}
    }
    private void item(String id,JSONObject entry,boolean legacy) {
        boolean active=id.equals(selected);
        String folder=entry.optString("title"),name=entry.optString("display",folder);
        LinearLayout row=new LinearLayout(this);row.setGravity(Gravity.CENTER_VERTICAL);row.setFocusable(true);
        row.setPadding(dp(10),dp(12),dp(10),dp(12));row.setBackground(pill(active?0xffede7ff:Color.WHITE,15));body.addView(row,-1,-2);
        row.setOnClickListener(v->{selected=id;settings.edit().putString("selected",id).apply();drawLibrary();});
        int side=dp(compact?34:48); ImageView icon=new ImageView(this);Bitmap bmp=icons.get(id);
        if(bmp!=null)icon.setImageBitmap(bmp);else icon.setImageDrawable(getApplicationInfo().loadIcon(getPackageManager()));
        row.addView(icon,side,side);row.addView(new Space(this),dp(10),1);
        LinearLayout info=column();row.addView(info,new LinearLayout.LayoutParams(0,-2,1));
        oneLine(text(info,name,compact?14:16,active?PURPLE:INK,true));gap(info,3);
        oneLine(text(info,folder.equals(name)?entry.optString("engine"):folder,12,MUTED,false));gap(body,6);
        if(!active)return;
        String uri=entry.optString("tree");detail.setPadding(0,0,0,0);detail.setBackground(null);
        LinearLayout card=column();card.setBackground(pill(Color.WHITE,22));detail.addView(card,-1,-2);
        int height=Math.max(82,Math.min(320,Math.round(getResources().getConfiguration().screenHeightDp*(compact?.30f:.4f))));
        FrameLayout hero=new FrameLayout(this);hero.setBackground(pill(0xff57479a,22));hero.setClipToOutline(true);
        card.addView(hero,-1,dp(height));hero.addView(new LibrarySky(this),-1,-1);
        ImageView art=new ImageView(this);art.setImageDrawable(icon.getDrawable().getConstantState().newDrawable().mutate());
        int size=dp(Math.round(height*.67f));FrameLayout.LayoutParams lp=new FrameLayout.LayoutParams(size,size,Gravity.CENTER);lp.bottomMargin=dp(6);hero.addView(art,lp);
        int pad=compact?14:26;LinearLayout panel=column();panel.setPadding(dp(pad),dp(compact?12:22),dp(pad),dp(pad));card.addView(panel);
        text(panel,"RPG Maker "+entry.optString("engine")+(entry.optBoolean("delta")?"     /     Diffcut Delta":"")+(entry.optBoolean("translation")?"     /     外挂译表":""),compact?11:13,PURPLE,true);
        gap(panel,5);TextView main=text(panel,name,compact?21:29,INK,true);main.setMaxLines(2);main.setEllipsize(android.text.TextUtils.TruncateAt.END);
        gap(panel,5);TextView path=text(panel,(legacy?"旧版快捷方式  /  ":"DiffcutTool  /  game  /  ")+folder,compact?12:14,MUTED,false);oneLine(path);
        gap(panel,compact?12:24);LinearLayout buttons=new LinearLayout(this);panel.addView(buttons,-1,-2);
        TextView play=action(buttons,"▶   开始游戏",true);play.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1.5f));
        play.setOnClickListener(v->{
            if(!play.isEnabled()) return;
            play.setEnabled(false);
            play.postDelayed(()->play.setEnabled(true),1200);
            startActivity(new Intent(this,PlayerActivity.class).putExtra("id",id).putExtra("tree",uri));
        });
        buttons.addView(new Space(this),dp(10),1);
        TextView padButton=action(buttons,"虚拟按键",false);padButton.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));
        padButton.setOnClickListener(v->startActivity(new Intent(this,PadEditor.class).putExtra("id",id)));
        if(!legacy) {
            buttons.addView(new Space(this),dp(8),1);
            TextView cut=action(buttons,entry.optBoolean("processed")?"已裁剪":"本地裁剪",false);
            cut.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));
            cut.setOnClickListener(v->CutPlugin.open(this,folder,entry.optBoolean("processed")));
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
            BitmapFactory.Options opts=new BitmapFactory.Options();opts.inJustDecodeBounds=true;
            BitmapFactory.decodeByteArray(data,0,data.length,opts);
            if(opts.outWidth<=0 || opts.outHeight<=0 || Math.max(opts.outWidth,opts.outHeight)>4096)return;
            opts.inJustDecodeBounds=false;opts.inSampleSize=1;
            while(Math.max(opts.outWidth,opts.outHeight)/opts.inSampleSize>256)opts.inSampleSize*=2;
            Bitmap b=BitmapFactory.decodeByteArray(data,0,data.length,opts);if(b!=null)icons.put(id,b);
        } catch(Exception ignored) { }
    }
    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if(request==8) {
            if(result!=RESULT_OK)return;
            Uri created=data==null?null:data.getData();
            if(created!=null && AUTH.equals(created.getAuthority()) && DocumentsContract.isDocumentUri(this,created)
                && ROOT.equals(DocumentsContract.getDocumentId(created))) {
                // A create-document grant is for one document only. Ask for the specific tree, never the volume.
                pick();
            } else createFallback();
            return;
        }
        if(request==CutPlugin.SETTINGS) { CutPlugin.install(this,false);return; }
        if(request==CutPlugin.INSTALL) { CutPlugin.finished(this,result);return; }
        if(request==CutPlugin.REQUEST && result==RESULT_OK) {
            String saved=settings.getString("tree",null);
            if(saved!=null) scan(Uri.parse(saved),false);
            return;
        }
        if(request!=1 || result!=RESULT_OK || data==null || data.getData()==null) return;
        scan(data.getData(),true);
    }
    private void scan(Uri tree,boolean first) {
        if(busy) return;
        busy=true; status="正在扫描…"; drawLibrary();
        worker.execute(()->{
            Map<String,JSONObject> found=new LinkedHashMap<>();
            String message; boolean success=false;
            try {
                String base=DocumentsContract.getTreeDocumentId(tree);
                if(!AUTH.equals(tree.getAuthority()) || !(ROOT.equals(base) || (ROOT+"/game").equals(base)))
                    throw new IOException("请选择内部存储根目录的 DiffcutTool 或其 game 子目录。");
                ContentResolver cr=getContentResolver();
                String dir=ROOT+"/game";
                if(base.equals(ROOT) && !directories(tree,base).containsKey("game")) {
                    if(!first) throw new IOException("game 目录不存在，请点目录设置 → 重新授权，自动补齐目录。");
                    Uri created=DocumentsContract.createDocument(cr,DocumentsContract.buildDocumentUriUsingTree(tree,base),Document.MIME_TYPE_DIR,"game");
                    if(created==null || !dir.equals(DocumentsContract.getDocumentId(created))) throw new IOException("请手动创建 game 子目录。");
                }
                int ignored=0;
                for(Map.Entry<String,String> item:directories(tree,dir).entrySet()) {
                    if(item.getKey().startsWith(".")) continue;
                    String doc=item.getValue();
                    if(!doc.equals(dir+"/"+item.getKey())) continue;
                    Uri uri=DocumentsContract.buildDocumentUriUsingTree(tree,doc);
                    try {
                        GameTree game=new GameTree(this,uri);
                        // Stable across root/game grants, matching the old single-folder identity.
                        String identity=DocumentsContract.buildTreeDocumentUri(AUTH,doc).toString();
                        String id=UUID.nameUUIDFromBytes(identity.getBytes(java.nio.charset.StandardCharsets.UTF_8)).toString().replace("-","");
                        JSONObject entry=new JSONObject().put("tree",uri.toString()).put("title",game.title)
                            .put("engine",game.engine).put("delta",game.delta)
                            .put("processed",game.delta || game.exists("js/cgt-webp.json") || game.exists("js/cgt-audio.json") || game.shared());
                        metadata(game,id,entry); found.put(id,entry);
                    } catch(IOException bad) { ignored++; }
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
                success=true; message=ignored>0?"跳过 "+ignored+" 个未识别的文件夹。":"";
            } catch(Exception e) {
                message=e instanceof IOException && e.getMessage()!=null?e.getMessage():"无法读取游戏库，请重新授权 DiffcutTool。";
            }
            final String result=message; final boolean ok=success;
            runOnUiThread(()->{
                if(isDestroyed())return;
                if(ok){ games.clear(); games.putAll(found); }
                busy=false; status=result; drawLibrary();
                if(ok && !first && games.isEmpty()) Toast.makeText(this,"game 目录中未找到游戏",Toast.LENGTH_SHORT).show();
            });
        });
    }
    private Map<String,String> directories(Uri tree,String parent) throws IOException {
        Map<String,String> folders=new TreeMap<>();
        Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,parent);
        String[] cols={Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE};
        try(Cursor c=getContentResolver().query(children,cols,null,null,null)) {
            if(c==null) throw new IOException("无法读取目录，请重新授权。");
            while(c.moveToNext()) if(Document.MIME_TYPE_DIR.equals(c.getString(2))) folders.put(c.getString(1),c.getString(0));
        }
        return folders;
    }
    static final int DEFAULT_DELTA_WORKERS=6, MAX_DELTA_WORKERS=8;
    static int deltaWorkers(android.content.SharedPreferences prefs) {
        return Math.max(0,Math.min(MAX_DELTA_WORKERS,prefs.getInt("deltaWorkers",DEFAULT_DELTA_WORKERS)));
    }
    private void showSettings() {
        String[] modes=new String[MAX_DELTA_WORKERS+1];
        modes[0]="关闭并行（单线程）";
        for(int i=1;i<modes.length;i++) modes[i]=i+" 个 Worker"+(i==DEFAULT_DELTA_WORKERS?"（默认）":"");
        ScrollView scroll=new ScrollView(this);
        LinearLayout options=column(); options.setPadding(dp(22),dp(8),dp(22),dp(14)); scroll.addView(options);
        text(options,"性能",17,INK,true);
        text(options,"差分图重建 · Worker 数",14,INK,false);
        text(options,"内存溢出或闪退时，请降低 Worker 数量。",14,MUTED,false);
        Spinner workers=new Spinner(this);
        android.widget.ArrayAdapter<String> adapter=new android.widget.ArrayAdapter<>(this,android.R.layout.simple_spinner_item,modes);
        adapter.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        workers.setAdapter(adapter); workers.setSelection(deltaWorkers(settings)); options.addView(workers);
        CheckBox rgba=new CheckBox(this);
        rgba.setText("RGBA 直传（实验性，仅 MV 1.6）");
        rgba.setChecked(settings.getBoolean("deltaRgba",false)); options.addView(rgba);
        gap(options,12); text(options,"兼容性",17,INK,true);
        CheckBox large=new CheckBox(this); large.setText("大纹理兼容（MV / MZ）");
        large.setChecked(settings.getBoolean("largeTextures",true)); options.addView(large);
        text(options,"仅处理超过 GPU 纹理上限的图片，避免精灵变黑；必要时降低纹理清晰度，不改原图。",14,MUTED,false);
        gap(options,12); text(options,"游戏库与维护",17,INK,true);
        text(options,"内部存储 / DiffcutTool / game · 每款游戏一个文件夹",14,MUTED,false);
        AlertDialog dialog=new AlertDialog.Builder(this).setTitle("设置")
            .setView(scroll)
            .setPositiveButton("保存，下次启动生效",(d,i)->settings.edit().putInt("deltaWorkers",workers.getSelectedItemPosition()).putBoolean("deltaRgba",rgba.isChecked()).putBoolean("largeTextures",large.isChecked()).apply())
            .setNegativeButton("取消",null).create();
        action(options,"目录与存档授权",false).setOnClickListener(v->{
            dialog.dismiss();
            new AlertDialog.Builder(this).setTitle("游戏目录与存档").setMessage("存档优先使用游戏的 save 文件夹。已有电脑档不会被旧手机档覆盖。未授权写入时，请重新授权 DiffcutTool 或 game。")
                .setPositiveButton("重新授权",(d,i)->pick()).setNeutralButton("初始化目录",(d,i)->setup()).setNegativeButton("关闭",null).show();
        });
        action(options,"检查移动端更新",false).setOnClickListener(v->{dialog.dismiss();checkMobileUpdate();});
        action(options,"裁剪插件",false).setOnClickListener(v->{dialog.dismiss();CutPlugin.open(this,null,false);});
        dialog.show();
    }
    @Override protected void onDestroy() { worker.shutdownNow(); super.onDestroy(); }
}
