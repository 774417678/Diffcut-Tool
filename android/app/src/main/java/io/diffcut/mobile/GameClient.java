package io.diffcut.mobile;

import android.net.Uri;
import android.webkit.*;
import java.io.*;
import java.util.*;
import java.util.regex.*;

/** Private HTTPS origin. Never fall through to a network or external URI handler. */
final class GameClient extends WebViewClient {
    private final String host;
    private final GameTree tree;
    private static final Pattern RANGE=Pattern.compile("bytes=(\\d*)-(\\d*)");
    private final DeltaImages images;
    private final byte[] translation;
    GameClient(GameTree tree,String host,android.content.res.AssetManager assets) throws Exception {
        this.tree=tree; this.host=host;
        images=tree.delta?new DeltaImages(tree):null;
        translation=asset(assets,"translation.js");
        atlas="MV".equals(tree.engine)?asset(assets,"mv-atlas.js"):null;
    }
    private final byte[] atlas;
    private static byte[] asset(android.content.res.AssetManager assets,String name) throws IOException {
        try(InputStream in=assets.open(name); ByteArrayOutputStream bytes=new ByteArrayOutputStream()) {
            byte[] buf=new byte[4096]; int n;
            while((n=in.read(buf))!=-1) bytes.write(buf,0,n);
            return bytes.toByteArray();
        }
    }
    private byte[] replacement(String path) throws IOException {
        if(atlas!=null && path.equalsIgnoreCase("js/rpg_core.js") && tree.size(path)>=0 && tree.size(path)<=4*1024*1024) {
            byte[] source=DeltaImages.read(tree,path,4*1024*1024);
            byte[] result=Arrays.copyOf(source,source.length+2+atlas.length);
            result[source.length]='\n'; result[source.length+1]=';';
            System.arraycopy(atlas,0,result,source.length+2,atlas.length);
            return result;
        }
        // Text2Frame is an NW.js desktop event authoring tool, not a runtime dependency.
        if(path.equalsIgnoreCase("js/plugins/Text2Frame.js") && tree.exists(path)) {
            byte[] source=DeltaImages.read(tree,path,2*1024*1024);
            String js=new String(source,java.nio.charset.StandardCharsets.UTF_8);
            if(js.contains("Laurus.Text2Frame") && js.contains("process.mainModule.filename") && js.contains("require('fs')")) return new byte[0];
            return source;
        }
        if(images!=null && (path.equalsIgnoreCase("js/cgt-delta.js") || path.equalsIgnoreCase("js/plugins/cgt-delta.js"))) return new byte[0];
        if(path.equalsIgnoreCase("js/cgt-mtool.js") && tree.exists(path)) return translation;
        return images==null?null:images.resolve(path);
    }
    private boolean local(Uri u) { return "https".equals(u.getScheme()) && host.equals(u.getEncodedAuthority()); }
    @Override public boolean shouldOverrideUrlLoading(WebView v,WebResourceRequest r) { return !local(r.getUrl()); }
    private static WebResourceResponse fail(int status) {
        return new WebResourceResponse("text/plain","UTF-8",status,"Unavailable",null,new ByteArrayInputStream(new byte[0]));
    }
    private static String type(String path) {
        String ext=path.substring(path.lastIndexOf('.')+1).toLowerCase(Locale.ROOT);
        switch(ext) {
            case "js": case "mjs": return "application/javascript";
            case "wasm": return "application/wasm";
            case "json": return "application/json";
            case "woff": case "woff2": case "ttf": case "otf": return "font/"+ext;
            case "ogg": return "audio/ogg";
            case "m4a": return "audio/mp4";
            case "webm": return "video/webm";
            case "html": return "text/html";
            case "css": return "text/css";
            default: String mime=MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
                return mime==null?"application/octet-stream":mime;
        }
    }
    @Override public WebResourceResponse shouldInterceptRequest(WebView view,WebResourceRequest request) {
        Uri uri=request.getUrl();
        if(!local(uri) || !"GET".equals(request.getMethod())) return fail(403);
        try {
            String path=uri.getPath();
            if(path==null || !path.startsWith("/")) return fail(400);
            path=path.length()==1?"index.html":path.substring(1);
            // MV mobile chooses M4A even when a desktop distribution contains only OGG.
            if(path.endsWith(".m4a") && !tree.exists(path)) path=path.substring(0,path.length()-4)+".ogg";
            if(path.endsWith(".rpgmvm") && !tree.exists(path)) path=path.substring(0,path.length()-7)+".rpgmvo";
            byte[] data=replacement(path);
            long size=data==null?tree.size(path):data.length, start=0, end=size-1;
            Map<String,String> headers=new HashMap<>();
            headers.put("Cache-Control","no-store");
            headers.put("Content-Security-Policy","worker-src blob:; frame-src 'none'; object-src 'none'; base-uri 'self'; form-action 'none'");
            String range=null;
            for(Map.Entry<String,String> e:request.getRequestHeaders().entrySet())
                if(e.getKey().equalsIgnoreCase("Range")) range=e.getValue();
            boolean partial=range!=null && size>=0;
            if(partial) {
                Matcher m=RANGE.matcher(range);
                if(!m.matches() || (m.group(1).isEmpty() && m.group(2).isEmpty())) return fail(416);
                if(m.group(1).isEmpty()) start=Math.max(0,size-Long.parseLong(m.group(2)));
                else {
                    start=Long.parseLong(m.group(1));
                    if(!m.group(2).isEmpty()) end=Math.min(end,Long.parseLong(m.group(2)));
                }
                if(start>end) return fail(416);
                headers.put("Content-Range","bytes "+start+"-"+end+"/"+size);
            }
            if(size>=0) {
                headers.put("Accept-Ranges","bytes");
                headers.put("Content-Length",Long.toString(end-start+1));
            }
            InputStream in=data==null?tree.open(path):new ByteArrayInputStream(data);
            try {
                if(partial) {
                    for(long left=start;left>0;) {
                        long n=in.skip(left);
                        if(n==0) { if(in.read()==-1) throw new EOFException(); n=1; }
                        left-=n;
                    }
                    in=new Slice(in,end-start+1);
                }
                return new WebResourceResponse(type(path),null,partial?206:200,partial?"Partial Content":"OK",headers,in);
            } catch(Exception e) { in.close(); throw e; }
        } catch(FileNotFoundException e) { android.util.Log.w("Diffcut","404: "+uri.getPath()); return fail(404); }
          catch(Exception e) { android.util.Log.e("Diffcut","500: "+uri.getPath(),e); return fail(500); }
    }
    static final class Slice extends FilterInputStream {
        long remaining;
        Slice(InputStream stream,long bytes) { super(stream); remaining=bytes; }
        @Override public int read() throws IOException {
            if(remaining<=0) return -1;
            int b=in.read(); if(b!=-1) remaining--; return b;
        }
        @Override public int read(byte[] buf,int off,int len) throws IOException {
            if(remaining<=0) return -1;
            int count=in.read(buf,off,(int)Math.min(len,remaining)); if(count>0) remaining-=count; return count;
        }
        @Override public long skip(long n) throws IOException { long v=in.skip(Math.min(n,remaining)); remaining-=v; return v; }
        @Override public int available() throws IOException { return (int)Math.min(in.available(),remaining); }
    }
}
