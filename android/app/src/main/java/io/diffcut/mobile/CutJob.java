package io.diffcut.mobile;

import android.content.*;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import java.io.*;
import java.util.zip.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.*;
import org.json.*;

/** All write destinations are descendants of the newly allocated, unpublished stage. */
final class CutJob {
    private static final String DIR=Document.MIME_TYPE_DIR;
    private final ContentResolver cr;
    private final Uri tree;
    private final String gameDir,source,stageName;
    private String output;
    private String stage,web="";
    private byte[] key;
    private final int level,threads,limit=(int)Math.min(DeltaCodec.MAX,Runtime.getRuntime().maxMemory()/20);
    private boolean webp;
    private final Progress progress;
    private final Map<String,Long> files=new TreeMap<>();
    private final Set<String> names=new HashSet<>();
    private final List<String> directories=new ArrayList<>();
    private final Map<String,byte[]> bases=new ConcurrentHashMap<>();
    private final Set<String> targets=ConcurrentHashMap.newKeySet();
    private final Map<Long,CutIndex<Ref>> groups=new HashMap<>();
    private final Map<String,Ref> originals=new ConcurrentHashMap<>();
    private final DeltaWork decoding=new DeltaWork(1); // only same-key coalescing; CutPool owns admission
    private final Map<String,JSONObject> records=new ConcurrentHashMap<>();
    private final Map<String,Integer> converted=new ConcurrentHashMap<>();
    private final ThreadLocal<byte[]> buffers=ThreadLocal.withInitial(()->new byte[131072]);
    private final AtomicLong written=new AtomicLong();
    private final AtomicInteger hits=new AtomicInteger(), decodes=new AtomicInteger();
    private int references,pairs,completed,total;
    private long before;
    private final long cacheLimit=Math.min(48L<<20,Runtime.getRuntime().maxMemory()/8);
    private long cached;
    private final LinkedHashMap<String,CutImage> cache=new LinkedHashMap<>(32,.75f,true);
    private final Map<String,Ref> anchors=new HashMap<>();
    private static final AtomicBoolean active=new AtomicBoolean();
    interface Progress { void show(String action,int n,int total); }
    CutJob(ContentResolver cr,Uri tree,String gameDir,String name,int level,boolean webp,int threads,boolean alternate,String stageName,Progress progress) throws IOException {
        this.cr=cr;this.tree=tree;this.gameDir=gameDir;this.level=level;this.threads=threads;this.webp=webp;this.progress=progress;
        String root=DocumentsContract.getTreeDocumentId(tree);
        require("content".equals(tree.getScheme()) && root!=null && !root.isEmpty(),"请先授权游戏库目录");
        require(gameDir!=null && (gameDir.equals(root) || gameDir.startsWith(root+"/")),"游戏目录不在已授权范围内");
        valid(name);require(!name.startsWith("."),"请选择游戏库中的原版");
        require(validStage(stageName),"临时目录名称无效");this.stageName=stageName;
        source=gameDir+"/"+name; output=source+(alternate?"-Delta-Android":"-Delta");
    }
    private static boolean validStage(String name) {
        return name!=null && name.matches("\\.dc-[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}");
    }
    static void cleanAbandoned(ContentResolver cr,Uri tree,String dir,String stage) throws IOException {
        String root=DocumentsContract.getTreeDocumentId(tree);
        require(validStage(stage) && "content".equals(tree.getScheme())
            && "com.android.externalstorage.documents".equals(tree.getAuthority()) && !root.isEmpty()
            && dir.equals(root),"无法确认中断副本所在目录");
        String id=dir+"/"+stage;
        Uri list=DocumentsContract.buildChildDocumentsUriUsingTree(tree,dir);
        try(Cursor c=cr.query(list,new String[]{Document.COLUMN_DOCUMENT_ID,Document.COLUMN_MIME_TYPE},null,null,null)) {
            require(c!=null,"目录读取失败");
            while(c.moveToNext()) if(id.equals(c.getString(0)) && DIR.equals(c.getString(1))) {
                require(DocumentsContract.deleteDocument(cr,DocumentsContract.buildDocumentUriUsingTree(tree,id)),"无法清理临时目录");
                return;
            }
        }
    }
    private static void require(boolean ok,String error) throws IOException { if(!ok)throw new IOException(error); }
    private static void valid(String s) throws IOException {
        require(s!=null && !s.isEmpty() && !s.endsWith(".") && !s.endsWith(" ") && !s.contains("/") && !s.contains("\\") && !s.contains(":") && !s.contains("\0"),"不支持的文件名");
    }
    private static void check() throws InterruptedIOException {
        if(Thread.currentThread().isInterrupted())throw new InterruptedIOException("裁剪已取消");
    }
    private Uri doc(String id) {return DocumentsContract.buildDocumentUriUsingTree(tree,id);}
    private Cursor children(String id) throws IOException {
        Cursor cursor=cr.query(DocumentsContract.buildChildDocumentsUriUsingTree(tree,id),new String[]{Document.COLUMN_DOCUMENT_ID,Document.COLUMN_DISPLAY_NAME,Document.COLUMN_MIME_TYPE,Document.COLUMN_SIZE},null,null,null);
        require(cursor!=null,"目录读取失败");return cursor;
    }
    private boolean incomingGame;
    void prepareIncoming(long bytes)throws IOException{
        incomingGame=true;output=source;before=bytes;web="";
        require("com.android.externalstorage.documents".equals(tree.getAuthority()),"请选择本机游戏库目录");
        noCollision();
    }
    private void noCollision() throws IOException {
        boolean found=false;
        try(Cursor c=children(gameDir)) {
            while(c.moveToNext()) {
                require(!output.equalsIgnoreCase(c.getString(0)) && (!incomingGame || !leaf(output).equalsIgnoreCase(c.getString(1))),incomingGame?"游戏库已有同名游戏，未覆盖":"同名副本已存在，不会覆盖。可勾选另存 Android 副本。");
                if(source.equals(c.getString(0)) && DIR.equals(c.getString(2)))found=true;
            }
        }
        require(incomingGame || found,"找不到原版游戏，请重新扫描");
    }
    private void scan(String parent,int depth) throws IOException {
        check();require(depth<=44,"目录层级过深");
        String id=parent.isEmpty()?source:source+"/"+parent;
        List<String> nested=new ArrayList<>();
        try(Cursor c=children(id)) {
            while(c.moveToNext()) {
                check();String name=c.getString(1);valid(name);
                require((id+"/"+name).equals(c.getString(0)),"不支持的目录映射");
                String path=parent.isEmpty()?name:parent+"/"+name;
                require(path.length()<4000 && names.size()<100000 && names.add(path.toLowerCase(Locale.ROOT)),"路径冲突或文件数超限");
                if(DIR.equals(c.getString(2))) {directories.add(path);nested.add(path);}
                else {require(!c.isNull(3) && c.getLong(3)>=0,"无法读取文件大小"); files.put(path,c.getLong(3));before+=c.getLong(3);}
            }
        }
        for(String path:nested)scan(path,depth+1);
    }
    private boolean engine(String prefix) {
        return files.containsKey(prefix+"index.html") && files.containsKey(prefix+"data/System.json") && (files.containsKey(prefix+"js/rpg_core.js")||files.containsKey(prefix+"js/rmmz_core.js"));
    }
    private static String leaf(String path) {return path.substring(path.lastIndexOf('/')+1);}
    private String create(String parent,String name,boolean folder) throws IOException {
        check();String expected=parent+"/"+name;
        Uri out=DocumentsContract.createDocument(cr,doc(parent),folder?DIR:"application/octet-stream",name);
        require(out!=null,"无法创建副本："+name);
        String actual=DocumentsContract.getDocumentId(out);
        if(!expected.equals(actual)) {
            if(folder && parent.equals(gameDir) && actual.startsWith(gameDir+"/.dc-"))DocumentsContract.deleteDocument(cr,out);
            throw new IOException("系统重命名了文件，已停止："+name);
        }
        return actual;
    }
    private synchronized void tick(String stage) {
        progress.show(stage,++completed,total);
    }
    private byte[] read(String path) throws IOException {
        long size=files.get(path);require(size<=DeltaCodec.MAX+1310720,"资源过大");
        byte[] bytes=new byte[(int)size];
        try(DataInputStream in=new DataInputStream(cr.openInputStream(doc(source+"/"+path)))) {in.readFully(bytes);require(in.read()==-1,"源文件已改变");}
        return bytes;
    }
    private void write(String path,byte[] replacement) throws Exception {
        byte[] transfer=buffers.get();
        check();int slash=path.lastIndexOf('/');
        String id=create(slash<0?stage:stage+"/"+path.substring(0,slash),leaf(path),false);
        long expected=replacement==null?files.get(path):replacement.length;
        MessageDigest digest=MessageDigest.getInstance("SHA-256");
        try(InputStream in=replacement==null?cr.openInputStream(doc(source+"/"+path)):new ByteArrayInputStream(replacement);
            OutputStream out=cr.openOutputStream(doc(id),"w")) {
            long n=0;
            for(int k;(k=in.read(transfer))!=-1;) {
                check();n+=k;require(n<=expected,"文件在裁剪时发生变化");digest.update(transfer,0,k);out.write(transfer,0,k);
            }
            require(n==expected,"源文件不完整");
        }
        byte[] hash=digest.digest();
        require(!bases.containsKey(path) || Arrays.equals(hash,bases.get(path)),"基准图在裁剪时发生变化");
        try(InputStream in=cr.openInputStream(doc(id))) {
            long n=0;
            for(int k;(k=in.read(transfer))!=-1;) {check();n+=k;require(n<=expected,"副本长度异常");digest.update(transfer,0,k);}
            require(n==expected && Arrays.equals(hash,digest.digest()),"副本校验失败："+path);
        }
        written.addAndGet(expected);
    }
    private void json(String name,JSONObject obj) throws Exception {
        byte[] data=obj.toString().getBytes(StandardCharsets.UTF_8);
        require(data.length<=8*1024*1024,"索引过大");write(web+"js/"+name,data);
    }
    private static final class Ref {
        final String path;final long hash;final byte[] sha;final int bytes;final int[] sample=new int[24*24];
        Ref(String path,CutImage image,byte[] sha) {
            this.sha=sha;bytes=image.pixels.length;
            this.path=path;int w=image.w,h=image.h;byte[] p=image.pixels;
            hash=CutEncoder.hash(p,w,h);
            for(int y=0;y<24;y++)for(int x=0;x<24;x++) {
                int i=4*((y*h/24)*w+x*w/24);
                sample[y*24+x]=(p[i]&255)|((p[i+1]&255)<<8)|((p[i+2]&255)<<16)|(p[i+3]<<24);
            }
        }
        int distance(Ref other) {
            int n=0;for(int i=0;i<sample.length;i++)if(sample[i]!=other.sample[i])n++;return n;
        }
    }
    private static long weight(int pixels,long sourceBytes) {
        return 1048576L+9L*pixels+2L*sourceBytes;
    }
    private synchronized void remember(Ref ref,CutImage image) {
        if(ref.bytes>cacheLimit || cache.containsKey(ref.path))return;
        cached+=ref.bytes+image.color.length+256;
        cache.put(ref.path,image);
        Iterator<CutImage> it=cache.values().iterator();
        while(cached>cacheLimit && it.hasNext()) {
            CutImage old=it.next();cached-=old.pixels.length+old.color.length+256;it.remove();
        }
    }
    private CutImage reuse(Ref ref) throws Exception {
        // Coalesce simultaneous misses for the same reference, not unrelated decodes.
        synchronized(ref) {
            CutImage hit;
            synchronized(this) {hit=cache.get(ref.path);}
            if(hit!=null) {hits.incrementAndGet();return hit;}
            byte[] src=read(ref.path);
            require(Arrays.equals(ref.sha,MessageDigest.getInstance("SHA-256").digest(src)),"源图已改变");
            CutImage image=CutImage.parse(src,key,limit);decodes.incrementAndGet();
            require(image!=null,"无法读取基准图");remember(ref,image);return image;
        }
    }
    // Only the cheap path-ordered selection is serialized. Pending targets never become references.
    private Ref select(Ref ref,CutImage target) {
        long size=((long)target.w<<32)|target.h;
        CutIndex<Ref> group=groups.get(size);
        String key=Base64.getEncoder().encodeToString(ref.sha);
        Ref exact=originals.get(key);
        if(exact!=null && pairs<40000) {pairs++;return exact;}
        Ref best=null;int diff=346;
        if(group!=null)for(Ref candidate:group.near(ref.hash)) {
            int n=ref.distance(candidate);if(n<diff) {diff=n;best=candidate;if(n==0)break;}
        }
        if(best!=null && pairs<40000) {pairs++;return best;}
        if(references<5000) {
            if(group==null)groups.put(size,group=new CutIndex<>());
            group.add(ref.hash,ref);references++;anchors.put(ref.path,ref);
            originals.put(key,ref);remember(ref,target);
        }
        return null;
    }
    private boolean delta(String path,CutImage target,Ref best) throws Exception {
        int w=target.w,h=target.h;
        JSONObject record=new JSONObject().put("name",path.substring(web.length())).put("base",best.path.substring(web.length()))
            .put("width",w).put("height",h).put("color",Base64.getEncoder().encodeToString(target.color)).put("prefix",CutImage.hex(target.prefix));
        int budget=files.get(path).intValue()-Math.max(512,record.toString().getBytes(StandardCharsets.UTF_8).length+1)-1;
        if(budget<108)return false;
        CutImage base=reuse(best);
        require(base.w==w && base.h==h,"基准图尺寸已改变");
        byte[] payload=CutEncoder.encode(base.reference(),target.pixels,w,h,level,budget);
        if(payload==null)return false;
        require(Arrays.equals(target.pixels,DeltaCodec.decode(base.reference(),payload,w,h)),"差分像素校验失败");
        bases.put(best.path,best.sha);write(path,payload);records.put(path,record);targets.add(path);return true;
    }
    private void independent(String path,CutImage image) throws Exception {
        byte[] result=null;
        if(webp && image!=null && (image.prefix.length>0 || path.toLowerCase(Locale.ROOT).endsWith(".png"))) {
            result=image.webp(key,files.get(path).intValue(),level);
            if(result!=null)converted.put(path,result.length);
        }
        write(path,result);targets.add(path);
    }
    private void analyze(CutPool pool,int index,String path) throws Exception {
        check();int permits=0;
        try {
            int size=files.get(path).intValue();byte[] head=new byte[48],src=null;
            try(DataInputStream in=new DataInputStream(cr.openInputStream(doc(source+"/"+path)))) {
                in.readFully(head);
                int pixels=CutImage.pixelBytes(head,limit);
                pool.admission.enter(index);
                if(pixels>0)permits=pool.reserve(weight(pixels,size));
                pool.admission.leave();
                if(pixels>0) {
                    src=Arrays.copyOf(head,size);in.readFully(src,head.length,size-head.length);
                    require(in.read()==-1,"源文件已改变");
                }
            }
            check();byte[] sha=src==null?null:MessageDigest.getInstance("SHA-256").digest(src);
            final byte[] bytes=src;
            String digest=sha==null?null:Base64.getEncoder().encodeToString(sha);
            CutImage target=bytes==null?null:decoding.base(digest,()->{
                Ref matching=originals.get(digest);
                if(matching!=null) synchronized(this) {
                    CutImage hit=cache.get(matching.path);
                    if(hit!=null){hits.incrementAndGet();return hit;}
                }
                decodes.incrementAndGet();return CutImage.parse(bytes,key,limit);
            });
            Ref ref=target==null?null:new Ref(path,target,sha);
            pool.planning.enter(index);
            Ref best=ref==null?null:select(ref,target);
            boolean deferred=anchors.containsKey(path);
            pool.planning.leave();
            check();
            if(!deferred) {
                if(best==null || !delta(path,target,best))independent(path,target);
                tick("图片处理与校验");
            }
            tick("图片处理与校验");
        } finally {pool.release(permits);}
    }
    private void finishFile(CutPool pool,String path) throws Exception {
        check();Ref ref=anchors.get(path);
        if(webp && ref!=null && !bases.containsKey(path)) {
            int permits=pool.reserve(weight(ref.bytes,files.get(path)));
            try {independent(path,reuse(ref));} finally {pool.release(permits);}
        } else write(path,null);
        tick(webp?"无损 WebP · 复制与复核":"复制与复核");
    }
    private long omitDesktopHost() throws IOException {
        // Restrict recognition to files, not same-named folders. No recursive extension filter.
        Set<String> flat=new HashSet<>();
        for(String path:files.keySet())if(!path.contains("/"))flat.add(path.toLowerCase(Locale.ROOT));
        String manifestPath=files.containsKey("package.json")?"package.json":web+"package.json";
        if(!DesktopRuntime.standard(flat) || !files.containsKey(manifestPath) || files.get(manifestPath)>262144)return 0;
        try {
            String manifest=new String(read(manifestPath),StandardCharsets.UTF_8);
            String main=new JSONObject(manifest).optString("main");
            String entry=manifestPath.equals("package.json")?main:web+main;
            if(!(web+"index.html").equals(entry))return 0;
        } catch(JSONException invalid) {return 0;}
        long skipped=0;
        Iterator<Map.Entry<String,Long>> it=files.entrySet().iterator();
        while(it.hasNext()) {
            Map.Entry<String,Long> file=it.next();
            if(DesktopRuntime.omit(file.getKey())) {skipped+=file.getValue();it.remove();}
        }
        return skipped;
    }
    private void initKey() throws IOException {
        String system=web+"data/System.json";
        if(files.get(system)>2*1024*1024)return;
        try {
            String value=new JSONObject(new String(read(system),StandardCharsets.UTF_8)).optString("encryptionKey");
            if(value.matches("[a-fA-F0-9]{32}")) {
                key=new byte[16];for(int i=0;i<16;i++)key[i]=(byte)Integer.parseInt(value.substring(i*2,i*2+2),16);
            }
        } catch(JSONException ignored) { }
    }
    String run() throws Exception {
        require(active.compareAndSet(false,true),"已有裁剪任务");
        try {return process();}
        finally {
            if(stage!=null) {
                Thread.interrupted();
                try { if(!DocumentsContract.deleteDocument(cr,doc(stage)))android.util.Log.w("DiffcutCut","未清理 "+stage); }
                catch(Exception e) {android.util.Log.w("DiffcutCut","未清理 "+stage,e);}
            }
            active.set(false);
        }
    }
    private boolean requiresPng() throws IOException {
        if(names.contains(web+"js/plugins/pixiapngandgif.js"))return true;
        String manifest=web+"js/plugins.js";
        if(!files.containsKey(manifest))return false;
        if(files.get(manifest)>4*1024*1024)return true;
        return new String(read(manifest),StandardCharsets.UTF_8).toLowerCase(Locale.ROOT).contains("pixiapngandgif");
    }
    private String process() throws Exception {
        progress.show("扫描原版",0,0);noCollision();scan("",0);
        if(!engine("")) {
            String prefix=null;
            for(String candidate:new String[]{"www/","package.nw/","package.nw/www/"})
                if(engine(candidate)) { prefix=candidate; break; }
            require(prefix!=null,"未识别到 MV/MZ 原版");
            web=prefix;
        }
        for(String marker:new String[]{"game.rvf",".diffcut-nw",".diffcut-nw.json",".diffcut-loader","下载游戏后打不开点我.txt","有损压缩参数.json",web+"js/cgt-index.json",web+"js/cgt-png",web+"js/cgt-delta.js",web+"js/cgt-webp.json",web+"js/cgt-audio.json"})
            require(!names.contains(marker),"检测到裁剪标记或文件冲突，请使用原版");
        boolean pngOnly=webp && requiresPng();
        if(pngOnly)webp=false;
        long desktop=omitDesktopHost();
        initKey();List<String> images=new ArrayList<>();
        for(String path:files.keySet()) {
            String lower=path.toLowerCase(Locale.ROOT);long size=files.get(path);
            if(path.startsWith(web+"img/") && !lower.contains("/save/") && size>620 && size<=limit+1310720 && (lower.endsWith(".png")||lower.endsWith(".rpgmvp")||lower.endsWith(".png_")))images.add(path);
        }
        require(!images.isEmpty(),"没有可裁剪的图片");
        stage=create(gameDir,stageName,true);
        total=directories.size()+images.size()+files.size()+1;
        for(String p:directories) {
            create(stage+(p.contains("/")?"/"+p.substring(0,p.lastIndexOf('/')):""),leaf(p),true);
            tick("准备副本目录");
        }
        try(CutPool pool=new CutPool(threads,Runtime.getRuntime().maxMemory())) {
            pool.run(images.size(),i->analyze(pool,i,images.get(i)));
            groups.clear();originals.clear();
            // Visit anchors in reverse order to reuse the hot tail of the LRU.
            List<String> pending=new ArrayList<>(),copies=new ArrayList<>();
            for(String path:files.keySet())if(!targets.contains(path)) {
                if(anchors.containsKey(path) && !bases.containsKey(path))pending.add(path);
                else copies.add(path);
            }
            Collections.reverse(pending);pending.addAll(copies);
            pool.run(pending.size(),i->finishFile(pool,pending.get(i)));
        }
        cache.clear();anchors.clear();
        check();require(completed==total-1,"文件处理计数不完整");
        progress.show("校验索引与发布",completed,total);
        JSONArray frames=new JSONArray(),webps=new JSONArray();long webpSaved=0;
        for(String path:files.keySet()) {
            if(records.containsKey(path))frames.put(records.get(path));
            if(converted.containsKey(path)) {webps.put(path.substring(web.length()));webpSaved+=files.get(path)-converted.get(path);}
        }
        if(frames.length()>0)json("cgt-index.json",new JSONObject().put("version",2).put("files",frames));
        if(webps.length()>0)json("cgt-webp.json",new JSONObject().put("version",1).put("lossy",false).put("encoder","libwebp 1.6.0 exact").put("quality",92).put("count",webps.length()).put("saved",webpSaved).put("files",webps));
        write("下载游戏后打不开点我.txt","此副本供 Diffcut Tool Android 0.4.0 或以上版本在本机运行。请保留原版，严禁直接分发裁剪目录。".getBytes(StandardCharsets.UTF_8));
        long after=written.get();
        require(after<before,"计入索引后没有净节省，未生成副本");
        check();noCollision();check();
        Uri finished=DocumentsContract.renameDocument(cr,doc(stage),leaf(output));
        require(finished!=null,"无法发布副本");stage=null;
        tick("已完成");
        android.util.Log.i("DiffcutCut","native="+DeltaCodec.NATIVE+" level="+level+" workers="+threads+" images="+images.size()+" decodes="+decodes+" cacheHits="+hits+" files="+files.size());
        String name=leaf(DocumentsContract.getDocumentId(finished));
        return (pngOnly?"插件兼容保护：保留 PNG，跳过 WebP。\n":"")+String.format(Locale.ROOT,"已生成 %s\n差分 %d 张  ·  无损 WebP %d 张  ·  跳过 Windows 组件 %.2f MiB\n%.2f MiB → %.2f MiB，节省 %.2f MiB",name,frames.length(),webps.length(),desktop/1048576.,before/1048576.,after/1048576.,(before-after)/1048576.);
    }
    // Same SAF identity, scan and collision checks as the local cutter.
    boolean fastRead;
    LanStore planLan(boolean bench) throws Exception {
        output=source+"-Delta-PC";
        progress.show("扫描原版",0,0);
        if(!bench)noCollision();
        if(LanFiles.enabled() && source.startsWith("primary:") &&
            "com.android.externalstorage.documents".equals(tree.getAuthority())){
            try{
                // Retain the document grant as the authority for selecting a folder.
                try(Cursor allowed=children(source)){require(allowed.getCount()>0,"游戏目录为空");}
                LanFiles direct=LanFiles.fromPrimary(source);
                LanStore plan=direct.plan();
                before=direct.bytes();web=direct.web;fastRead=true;
                return plan;
            }catch(InterruptedIOException e){throw e;}
            catch(IOException|SecurityException denied){progress.show("切换至目录授权读取",0,0);}
        }
        scan("",0);
        if(!engine("")){require(engine("www/"),"请使用松散目录的 MV/MZ 原版");web="www/";}
        require(before>0 && before<LanLink.MAX,"游戏为空或超过 32 GiB");
        LanStore plan=new LanStore(directories,files,path->{
            InputStream in=cr.openInputStream(doc(source+"/"+path));
            if(in==null)throw new IOException("打开原文件失败");
            return in;
        });
        require(plan.length()<=LanLink.MAX,"归档超过 32 GiB");
        return plan;
    }
    String unpackLan(File zip) throws Exception {
        noCollision();check();
        Set<String> seen=new HashSet<>(),dirs=new HashSet<>();
        long total=0;byte[] block=buffers.get();
        try{
            try(ZipFile archive=new ZipFile(zip)){
                require(archive.size()>0 && archive.size()<=100000,"文件数异常");
                stage=create(gameDir,stageName,true);
                File direct=null;
                if(LanFiles.enabled() && stage.startsWith("primary:") && "com.android.externalstorage.documents".equals(tree.getAuthority())){
                    try{File candidate=LanFiles.fromPrimary(stage).stageRoot();if(candidate.canWrite())direct=candidate;}
                    catch(IOException|SecurityException unavailable){ /* SAF remains available */ }
                }
                if(direct!=null){
                    progress.show("准备并行解压",0,archive.size());
                    total=LanExtract.unpack(archive,direct,web,8,progress::show);
                }else{
                String unpackMode="解压 · 系统目录";
                progress.show(unpackMode,0,archive.size());
                Enumeration<? extends ZipEntry> entries=archive.entries();
                while(entries.hasMoreElements()){
                    check();ZipEntry e=entries.nextElement();
                    String path=e.getName();
                    if(e.isDirectory())path=path.substring(0,path.length()-1);
                    require(path.length()<4000 && seen.add(path.toLowerCase(Locale.ROOT)) && e.getMethod()==ZipEntry.STORED &&
                        e.getSize()>=0 && e.getSize()==e.getCompressedSize() && e.getSize()<=LanLink.MAX-total,"回传条目无效");
                    total+=e.getSize();
                    String[] parts=path.split("/",-1);require(parts.length<=46,"目录层级过深");
                    String parent=stage;
                    for(int k=0;k<parts.length;k++){
                        String part=parts[k];valid(part);
                        if(k==parts.length-1&&!e.isDirectory())break;
                        String next=parent+"/"+part;
                        if(dirs.add(next))create(parent,part,true);
                        parent=next;
                    }
                    progress.show(unpackMode,seen.size()-1,archive.size());
                    if(e.isDirectory())continue;
                    String id=create(parent,leaf(path),false);
                    CRC32 crc=new CRC32();long read=0;
                    try(InputStream in=archive.getInputStream(e);OutputStream out=cr.openOutputStream(doc(id),"w")){
                        for(int n;(n=in.read(block))!=-1;){
                            check();read+=n;require(read<=e.getSize(),"条目越界");out.write(block,0,n);crc.update(block,0,n);
                        }
                    }
                    require(read==e.getSize() && crc.getValue()==e.getCrc(),"解压校验失败");
                }
                require(seen.contains(web+"index.html") && seen.contains(web+"data/system.json") &&
                    (seen.contains(web+"js/rpg_core.js") || seen.contains(web+"js/rmmz_core.js")),"回传游戏不完整");
                }
                progress.show("校验完成 · 发布副本",archive.size(),archive.size());
            }
            check();noCollision();check();
            Uri published=DocumentsContract.renameDocument(cr,doc(stage),leaf(output));
            require(published!=null,"发布副本失败");stage=null;
            return "已生成 "+leaf(DocumentsContract.getDocumentId(published))+" · "+SizeFormat.bytes(before)+" → "+SizeFormat.bytes(total);
        }finally{
            if(stage!=null){DocumentsContract.deleteDocument(cr,doc(stage));stage=null;}
        }
    }

}