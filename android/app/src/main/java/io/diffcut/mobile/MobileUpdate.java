package io.diffcut.mobile;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.regex.*;
import javax.net.ssl.HttpsURLConnection;
import org.json.*;

/** Checks published mobile APKs, independently of Windows releases and the cut plugin. */
final class MobileUpdate {
    static final String REPO="774417678/Diffcut-Tool";
    private static final String API="https://api.github.com/repos/"+REPO+"/releases?per_page=100";
    private static final String ASSETS="https://github.com/"+REPO+"/releases/download/";
    private static final String MIRROR="https://gh-proxy.com/";
    private static final int MAX=4*1024*1024, MAX_PAGES=10;
    private static final Pattern VERSION=Pattern.compile("(0|[1-9][0-9]{0,7})\\.(0|[1-9][0-9]{0,7})\\.(0|[1-9][0-9]{0,7})");
    private static final Pattern NEXT=Pattern.compile("<[^>]+>\\s*;\\s*rel=\"next\"");
    static final class Release {
        final String version;
        Release(String version) {this.version=version;}
    }
    static int compare(String left,String right) {
        Matcher a=VERSION.matcher(left),b=VERSION.matcher(right);
        if(!a.matches()||!b.matches()) throw new IllegalArgumentException("Invalid Android version");
        for(int i=1;i<=3;i++) {
            int result=Integer.compare(Integer.parseInt(a.group(i)),Integer.parseInt(b.group(i)));
            if(result!=0) return result;
        }
        return 0;
    }
    static Release select(JSONArray releases,Release best) throws JSONException {
        for(int i=0;i<releases.length();i++) {
            JSONObject release=releases.getJSONObject(i);
            if(release.optBoolean("draft")) continue;
            String tag=release.optString("tag_name");
            if(!tag.startsWith("android-v")) continue;
            String version=tag.substring(9);
            if(!VERSION.matcher(version).matches() || (best!=null && compare(version,best.version)<=0)) continue;
            JSONArray assets=release.optJSONArray("assets");
            if(assets==null) continue;
            for(int j=0;j<assets.length();j++) {
                JSONObject asset=assets.getJSONObject(j);
                String name=asset.optString("name");
                String base="Diffcut-Android-v"+version;
                if(!(name.equals(base+".apk") || name.equals(base+"-debug.apk"))) continue;
                if(!"uploaded".equals(asset.optString("state")) || asset.optLong("size",0)<=0) continue;
                if(!asset.optString("browser_download_url").equals(ASSETS+tag+"/"+name)) continue;
                best=new Release(version);
                break;
            }
        }
        return best;
    }
    static final class Result {
        final Release latest;
        final boolean mirror;
        Result(Release latest,boolean mirror) {this.latest=latest;this.mirror=mirror;}
    }
    static Result check() throws IOException {
        try { return new Result(fetch(false),false); }
        catch(IOException primary) {
            try {return new Result(fetch(true),true);}
            catch(IOException fallback) {fallback.addSuppressed(primary);throw fallback;}
        }
    }
    private static Release fetch(boolean mirror) throws IOException {
        Release best=null;
        long deadline=System.nanoTime()+18_000_000_000L;
        for(int page=1;page<=MAX_PAGES;page++) {
            URL url=new URL((mirror?MIRROR:"")+API+(page==1?"":"&page="+page));
            HttpsURLConnection c=(HttpsURLConnection)url.openConnection();
            try {
                c.setInstanceFollowRedirects(false);c.setUseCaches(false);
                c.setConnectTimeout(timeout(deadline,6500));c.setReadTimeout(timeout(deadline,8500));
                c.setRequestProperty("Accept","application/vnd.github+json");
                c.setRequestProperty("Accept-Encoding","identity");
                c.setRequestProperty("User-Agent","Diffcut-Android-Update");
                int status=c.getResponseCode();
                if(status!=200) throw new IOException("HTTP "+status);
                if(c.getContentLengthLong()>MAX) throw new IOException("Response too large");
                JSONArray releases;
                try(InputStream in=c.getInputStream();ByteArrayOutputStream out=new ByteArrayOutputStream()) {
                    byte[] buf=new byte[8192];
                    for(int n;(n=in.read(buf))!=-1;) {
                        timeout(deadline,8500);
                        if(out.size()+n>MAX) throw new IOException("Response too large");
                        out.write(buf,0,n);
                    }
                    releases=new JSONArray(new String(out.toByteArray(),StandardCharsets.UTF_8));
                }
                if(releases.length()>100) throw new IOException("Unexpected page size");
                best=select(releases,best);
                String link=c.getHeaderField("Link");
                if(releases.length()<100 && (link==null || !NEXT.matcher(link).find())) return best;
                // Construct the next request ourselves. Never follow URLs in external metadata.
            } catch(JSONException e) {throw new IOException("Invalid release metadata",e);}
            finally {c.disconnect();}
        }
        throw new IOException("Release page limit reached");
    }
    private static int timeout(long deadline,int maxMs) throws SocketTimeoutException {
        long remaining=(deadline-System.nanoTime())/1_000_000L;
        if(remaining<1) throw new SocketTimeoutException("Update check timed out");
        return (int)Math.min(remaining,maxMs);
    }
}
