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
import java.io.File;
import java.io.FileOutputStream;
import java.util.*;
import java.util.concurrent.*;
import org.json.JSONException;
import org.json.JSONObject;

public final class MainActivity extends Activity {
    private static final int PURPLE=0xff704ab0, INK=0xff27203b, MUTED=0xff746d84;
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private SharedPreferences library;
    private LinearLayout body,topBar,detail;
    private ScrollView details;
    private String selected;
    private boolean compact;
    private SharedPreferences manifestPrefs;
    private final Map<String,JSONObject> manifest=new LinkedHashMap<>();
    private boolean dirtyOrder;
    private final android.util.LruCache<String,Bitmap> icons=new android.util.LruCache<String,Bitmap>(6*1024*1024) {
        @Override protected int sizeOf(String k, Bitmap b) { return b.getByteCount(); }
    };
    private static final String AUTH="com.android.externalstorage.documents", START="primary:";
    private static final int CUT=42;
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
        manifestPrefs=getSharedPreferences("manifest",MODE_PRIVATE);
        loadManifest();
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
    private void setup() {
        new AlertDialog.Builder(this).setTitle("授权游戏库目录")
            .setMessage("选择一个可写目录作为游戏库，游戏文件夹直接放在其中。\n\n已有游戏目录时请直接授权，不要重复选择。")
            .setPositiveButton("选择目录",(d,i)->pick()).setNegativeButton("取消",null).show();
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
            refresh.setEnabled(!busy); refresh.setOnClickListener(v->scan(Uri.parse(saved),false,true));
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
        Map<String,List<Map.Entry<String,JSONObject>>> groups=new LinkedHashMap<>();
        for(Map.Entry<String,JSONObject> game:games.entrySet())
            groups.computeIfAbsent(sectionKey(game.getValue().optLong("lastPlayed",0)),k->new ArrayList<>()).add(game);
        Set<String> folded=collapsedSections();
        for(Map.Entry<String,List<Map.Entry<String,JSONObject>>> group:groups.entrySet()) {
            boolean isFolded=folded.contains(group.getKey());
            section(group.getKey(),group.getValue().size(),isFolded);
            if(!isFolded) for(Map.Entry<String,JSONObject> game:group.getValue()) item(game.getKey(),game.getValue(),false);
        }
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
            text(detail,saved==null?"尚未授权游戏库":libraryLabel(),16,PURPLE,true);gap(detail,12);
            if(saved==null) {
                text(detail,"首次使用请授权一个可写目录作为游戏库。",15,MUTED,false);
                gap(detail,12);
                action(detail,"授权目录",true).setOnClickListener(v->pick());
            } else text(detail,"将每款游戏放进该目录下的独立文件夹，无需区分引擎。复制后点「重新扫描」。",15,MUTED,false);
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
        int side=dp(compact?34:48); ImageView icon=new ImageView(this);Bitmap bmp=iconFor(id);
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
        gap(panel,5);TextView path=text(panel,(legacy?"旧版快捷方式  /  ":libraryLabel()+"  /  ")+folder,compact?12:14,MUTED,false);oneLine(path);
        gap(panel,compact?12:24);LinearLayout buttons=new LinearLayout(this);panel.addView(buttons,-1,-2);
        TextView play=action(buttons,"▶   开始游戏",true);play.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1.5f));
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
        buttons.addView(new Space(this),dp(10),1);
        TextView padButton=action(buttons,"虚拟按键",false);padButton.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));
        padButton.setOnClickListener(v->startActivity(new Intent(this,PadEditor.class).putExtra("id",id)));
        if(!legacy) {
            buttons.addView(new Space(this),dp(8),1);
            TextView cut=action(buttons,entry.optBoolean("processed")?"已裁剪":"本地裁剪",false);
            cut.setLayoutParams(new LinearLayout.LayoutParams(0,-2,1));
            cut.setOnClickListener(v->openCut(folder,entry.optBoolean("processed")));
        }
        if(!legacy) {
            gap(panel,8);
            String exe=entry.optString("exe","");
            TextView exeButton=action(panel,"启动EXE   "+(exe.isEmpty()?"自动":exe),false);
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
        head.setFocusable(true);head.setPadding(dp(8),dp(12),dp(8),dp(8));head.setBackground(pill(0xfff6f5fc,12));
        body.addView(head,-1,-2);
        text(head,(folded?"▸  ":"▾  ")+sectionLabel(key),13,INK,true);spacer(head);
        text(head,String.valueOf(count),12,MUTED,false);
        head.setOnClickListener(v->toggleSection(key));
        gap(body,4);
    }
    private void openCut(String folder,boolean processed) {
        if(processed) {
            new AlertDialog.Builder(this).setTitle("RPG 本地裁剪")
                .setMessage("当前游戏已有裁剪或共享标记，请选择未裁剪原版。")
                .setNegativeButton("关闭",null).show();
            return;
        }
        String saved=settings.getString("tree",null);
        if(saved==null) {setup();return;}
        Uri tree=Uri.parse(saved);
        startActivityForResult(new Intent(this,CutActivity.class).putExtra("tree",saved)
            .putExtra("dir",DocumentsContract.getTreeDocumentId(tree)).putExtra("source",folder),CUT);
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
                new AlertDialog.Builder(this).setTitle("手动指定启动 EXE")
                    .setSingleChoiceItems(choices.toArray(new String[0]),checked,(dialog,which)->{
                        try {
                            String selected=which==0?"":choices.get(which);
                            if(selected.isEmpty()) entry.remove("exe"); else entry.put("exe",selected);
                            manifest.put(id,entry);
                            saveManifest();
                        } catch(JSONException ignored) { }
                        dialog.dismiss();
                        drawLibrary();
                        Toast.makeText(this,"下次启动游戏生效",Toast.LENGTH_SHORT).show();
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
        if(request==CUT) {
            if(result==RESULT_OK) {
                String saved=settings.getString("tree",null);
                if(saved!=null) scan(Uri.parse(saved),false);
            }
            return;
        }
        if(request!=1 || result!=RESULT_OK || data==null || data.getData()==null) return;
        scan(data.getData(),true);
    }
    @Override protected void onResume() {
        super.onResume();
        if(dirtyOrder) { dirtyOrder=false; sortGames(); drawLibrary(); }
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
            String message; boolean success=false;
            try {
                String base=DocumentsContract.getTreeDocumentId(tree);
                if(!AUTH.equals(tree.getAuthority()) || base==null || base.isEmpty())
                    throw new IOException("请选择内部存储或存储卡中的可写目录。");
                ContentResolver cr=getContentResolver();
                String dir=base;
                int ignored=0;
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
                            .put("processed",game.delta || game.exists("js/cgt-webp.json") || game.exists("js/cgt-audio.json") || game.shared());
                        if(prev!=null) entry.put("lastPlayed",prev.optLong("lastPlayed",0));
                        if(prev!=null && prev.has("exe")) entry.put("exe",prev.optString("exe",""));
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
                message=e instanceof IOException && e.getMessage()!=null?e.getMessage():"无法读取游戏库，请重新授权目录。";
            }
            final String result=message; final boolean ok=success;
            runOnUiThread(()->{
                if(isDestroyed())return;
                if(ok){
                    for(Map.Entry<String,JSONObject> game:found.entrySet()) {
                        JSONObject old=manifest.get(game.getKey());
                        if(old!=null && old.optLong("lastPlayed",0)>game.getValue().optLong("lastPlayed",0)) try {
                            game.getValue().put("lastPlayed",old.optLong("lastPlayed",0));
                        } catch(JSONException badEntry) { }
                        manifest.put(game.getKey(),game.getValue());
                    }
                    saveManifest();
                    games.clear(); games.putAll(found); sortGames();
                }
                busy=false; status=result; drawLibrary();
                if(ok && !first && games.isEmpty()) Toast.makeText(this,"所选目录中未找到游戏",Toast.LENGTH_SHORT).show();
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
        text(options,libraryLabel()+" · 每款游戏一个文件夹",14,MUTED,false);
        AlertDialog dialog=new AlertDialog.Builder(this).setTitle("设置")
            .setView(scroll)
            .setPositiveButton("保存，下次启动生效",(d,i)->settings.edit().putInt("deltaWorkers",workers.getSelectedItemPosition()).putBoolean("deltaRgba",rgba.isChecked()).putBoolean("largeTextures",large.isChecked()).apply())
            .setNegativeButton("取消",null).create();
        action(options,"目录与存档授权",false).setOnClickListener(v->{
            dialog.dismiss();
            new AlertDialog.Builder(this).setTitle("游戏目录与存档").setMessage(libraryLabel()+"\n\n存档优先使用游戏的 save 文件夹。已有电脑档不会被旧手机档覆盖。未授权写入时，请重新授权游戏库目录。")
                .setPositiveButton("重新授权",(d,i)->pick()).setNeutralButton("初始化目录",(d,i)->setup()).setNegativeButton("关闭",null).show();
        });
        action(options,"检查移动端更新",false).setOnClickListener(v->{dialog.dismiss();checkMobileUpdate();});
        dialog.show();
    }
    @Override protected void onDestroy() { worker.shutdownNow(); super.onDestroy(); }
}
