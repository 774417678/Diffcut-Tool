package io.diffcut.mobile;

import android.content.Context;
import android.content.SharedPreferences;
import android.content.res.AssetManager;
import android.net.Uri;
import android.util.Log;
import android.webkit.ValueCallback;
import android.webkit.WebResourceResponse;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;

/** Local HTTP for Gecko's network stack. Each mount has a new entry ticket and HTTP-only cookie. */
final class GameOrigin implements Closeable, GameScript {
    private final ServerSocket listener = new ServerSocket();
    private final ThreadPoolExecutor workers = new ThreadPoolExecutor(3,16,10,TimeUnit.SECONDS,
        new SynchronousQueue<>(),new ThreadPoolExecutor.AbortPolicy());
    private final String ticket=UUID.randomUUID().toString();
    private final String cookie="dt="+UUID.randomUUID();
    private final LinkedBlockingQueue<String> queue=new LinkedBlockingQueue<>(128);
    private final ConcurrentHashMap<Integer,ValueCallback<String>> replies=new ConcurrentHashMap<>();
    private final AtomicInteger sequence=new AtomicInteger();
    private final android.os.Handler ui=new android.os.Handler(android.os.Looper.getMainLooper());
    private final byte[] bridge;
    final String host,origin;
    private GameClient client;
    private LinkedSaves saves;
    private final AutoSaveStore autoSave;

    GameOrigin(Context context,String id,GameTree tree) throws IOException {
        // A distinct, stable origin per library entry keeps IndexedDB and localStorage separate.
        SharedPreferences prefs=context.getSharedPreferences("gecko-origins",Context.MODE_PRIVATE);
        String label=prefs.getString(id,null);
        if(label==null) {
            label="g"+UUID.randomUUID().toString().replace("-","")+".localhost";
            prefs.edit().putString(id,label).apply();
        }
        host=label;
        try(InputStream in=context.getAssets().open("gecko-bridge.js")) {
            ByteArrayOutputStream bytes=new ByteArrayOutputStream();
            copy(in,bytes);
            bridge=bytes.toByteArray();
        }
        listener.setReuseAddress(true);
        listener.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"),prefs.getInt(id+".port",0)),32);
        prefs.edit().putInt(id+".port",listener.getLocalPort()).apply();
        origin="http://"+host+":"+listener.getLocalPort();
        autoSave=new AutoSaveStore(context,id,tree);
    }

    String entry() { return origin+"/__dt/start/"+ticket; }

    void start(GameClient files,LinkedSaves linked) {
        client=files;
        saves=linked;
        new Thread(()->{
            while(!listener.isClosed()) {
                try {
                    Socket socket=listener.accept();
                    try { workers.execute(()->handle(socket)); }
                    catch(RejectedExecutionException full) { socket.close(); }
                } catch(IOException e) {
                    if(!listener.isClosed()) Log.w("Diffcut","Game listener stopped",e);
                    break;
                }
            }
        },"dt-loopback").start();
    }

    @Override public void evaluateJavascript(String script,ValueCallback<String> done) {
        int id=sequence.incrementAndGet();
        if(done!=null) replies.put(id,done);
        if(!queue.offer(new JSONArray().put(id).put(script).put(done!=null).toString())) {
            replies.remove(id);
            if(done!=null) done.onReceiveValue(null);
        } else if(done!=null) {
            ui.postDelayed(()->{
                ValueCallback<String> expired=replies.remove(id);
                if(expired!=null) expired.onReceiveValue(null);
            },30000);
        }
    }

    private static void copy(InputStream in,OutputStream out) throws IOException {
        byte[] block=new byte[65536];
        for(int n;(n=in.read(block))!=-1;) if(n>0) out.write(block,0,n);
    }

    private static String line(InputStream in,int limit) throws IOException {
        StringBuilder s=new StringBuilder();
        for(int b;(b=in.read())>=0;) {
            if(b=='\n') return s.toString();
            if(b!='\r') s.append((char)b);
            if(s.length()>limit) throw new IOException("Header too long");
        }
        throw new EOFException();
    }

    private static void headers(OutputStream out,String status,Map<String,String> fields) throws IOException {
        StringBuilder text=new StringBuilder("HTTP/1.1 ").append(status)
            .append("\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n");
        for(Map.Entry<String,String> e:fields.entrySet()) {
            if(!e.getKey().equalsIgnoreCase("Cache-Control"))
                text.append(e.getKey()).append(": ").append(e.getValue()).append("\r\n");
        }
        out.write(text.append("\r\n").toString().getBytes(StandardCharsets.US_ASCII));
    }

    private static void send(OutputStream out,String status,String mime,byte[] data) throws IOException {
        Map<String,String> fields=new HashMap<>();
        fields.put("Content-Type",mime+"; charset=utf-8");
        fields.put("Content-Length",Integer.toString(data.length));
        headers(out,status,fields);
        out.write(data);
    }

    private static void reply(OutputStream out,String message) throws IOException {
        send(out,"200 OK","text/plain",message.getBytes(StandardCharsets.UTF_8));
    }

    private void handle(Socket socket) {
        try(Socket connection=socket) {
            connection.setSoTimeout(10000);
            InputStream in=new BufferedInputStream(connection.getInputStream());
            OutputStream out=connection.getOutputStream();
            String[] parts=line(in,16384).split(" ");
            if(parts.length!=3 || !parts[1].startsWith("/") || parts[1].startsWith("//")) return;
            Map<String,String> req=new TreeMap<>(String.CASE_INSENSITIVE_ORDER);
            int left=32768;
            while(true) {
                String h=line(in,left);
                if(h.isEmpty()) break;
                left-=h.length()+2;
                int sep=h.indexOf(':');
                if(sep<=0 || left<=0) return;
                String key=h.substring(0,sep);
                if(req.put(key,h.substring(sep+1).trim())!=null) return;
            }
            if(!origin.equals("http://"+req.get("Host")) || req.containsKey("Transfer-Encoding")) return;
            if("GET".equals(parts[0]) && parts[1].equals("/__dt/start/"+ticket)) {
                Map<String,String> h=new HashMap<>();
                h.put("Set-Cookie",cookie+"; Path=/; HttpOnly; SameSite=Strict");
                h.put("Location","/index.html");
                h.put("Content-Length","0");
                headers(out,"302 Found",h);
                return;
            }
            if(!Arrays.asList(req.getOrDefault("Cookie","").split("; *")).contains(cookie)) {
                send(out,"403 Forbidden","text/plain",new byte[0]);
                return;
            }
            Uri uri=Uri.parse(origin+parts[1]);
            String path=uri.getPath();
            if(path==null || path.contains("..") || path.indexOf(0)>=0) return;
            if("POST".equals(parts[0])) {
                if(!origin.equals(req.get("Origin")) || !"1".equals(req.get("X-Diffcut"))) return;
                int length=Integer.parseInt(req.getOrDefault("Content-Length","0"));
                int maxBody="/__dt/autosave".equals(path)?(16*1024*1024*6+256):9*1024*1024;
                if(length<0 || length>maxBody) return;
                byte[] body=new byte[length];
                new DataInputStream(in).readFully(body);
                command(path,new String(body,StandardCharsets.UTF_8),out);
                return;
            }
            if(!"GET".equals(parts[0]) && !"HEAD".equals(parts[0])) return;
            if(path.equals("/__dt/bridge.js")) {
                send(out,"200 OK","application/javascript",bridge);
                return;
            }
            WebResourceResponse r=client.serve(uri,req);
            if(path.endsWith(".webm")||path.endsWith(".mp4")) Log.i("Diffcut","Media request "+r.getStatusCode());
            Map<String,String> h=new HashMap<>();
            if(r.getResponseHeaders()!=null) h.putAll(r.getResponseHeaders());
            h.put("Content-Type",r.getMimeType());
            try(InputStream data=r.getData()) {
                if(r.getStatusCode()==200 && path.equalsIgnoreCase("/index.html") && data!=null) {
                    ByteArrayOutputStream bytes=new ByteArrayOutputStream();
                    copy(data,bytes);
                    String html=bytes.toString("ISO-8859-1");
                    int at=html.toLowerCase(Locale.ROOT).indexOf("<script");
                    if(at<0) at=html.indexOf('>')+1;
                    String tag="<script src=\"/__dt/bridge.js\"></script>";
                    byte[] page=(html.substring(0,at)+tag+html.substring(at)).getBytes(StandardCharsets.ISO_8859_1);
                    h.put("Content-Length",Integer.toString(page.length));
                    headers(out,"200 OK",h);
                    if("GET".equals(parts[0])) out.write(page);
                    return;
                }
                if(r.getStatusCode()==206) Log.i("Diffcut","Gecko 206 "+h.get("Content-Range"));
                headers(out,r.getStatusCode()+" "+r.getReasonPhrase(),h);
                if(data!=null && "GET".equals(parts[0])) copy(data,out);
            }
        } catch(EOFException | SocketException ignored) {
            // Speculative connections and media seeks routinely cancel active transfers.
        } catch(Exception e) {
            if(!listener.isClosed()) Log.w("Diffcut","Local resource: "+e.getClass().getSimpleName());
        }
    }

    private void command(String path,String data,OutputStream out) throws Exception {
        switch(path) {
            case "/__dt/save":
                JSONArray a=new JSONArray(data);
                reply(out,saves==null?"!":saves.access(a.getString(0),a.optString(1,""),a.optString(2,"")));
                break;
            case "/__dt/autosave":
                JSONArray b=new JSONArray(data);
                reply(out,autoSave.access(b.getString(0),b.optString(1,""),b.optString(2,"")));
                break;
            case "/__dt/poll":
                String command=queue.poll(2,TimeUnit.SECONDS);
                reply(out,command==null?"":command);
                break;
            case "/__dt/result":
                JSONArray answer=new JSONArray(data);
                ValueCallback<String> callback=replies.remove(answer.getInt(0));
                if(callback!=null) ui.post(()->callback.onReceiveValue(answer.optString(1,"null")));
                reply(out,"");
                break;
            case "/__dt/log":
                Log.i("Diffcut","Gecko "+data.substring(0,Math.min(260,data.length())).replace('\n',' '));
                reply(out,"");
                break;
            default: send(out,"404 Not Found","text/plain",new byte[0]);
        }
    }

    @Override public void close() {
        try { listener.close(); } catch(IOException ignored) {}
        workers.shutdownNow();
        replies.clear();
        ui.removeCallbacksAndMessages(null);
    }
}
