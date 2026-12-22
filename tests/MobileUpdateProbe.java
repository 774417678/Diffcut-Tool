package io.diffcut.mobile;

import java.nio.file.*;
import org.json.*;

/** Run with MobileUpdate.java and a JVM org.json implementation. */
public final class MobileUpdateProbe {
    private static JSONObject release(String tag,String name,boolean draft) throws JSONException {
        return new JSONObject().put("tag_name",tag).put("draft",draft).put("prerelease",true)
            .put("assets",new JSONArray().put(new JSONObject().put("name",name).put("state","uploaded").put("size",512)
                .put("browser_download_url","https://github.com/"+MobileUpdate.REPO+"/releases/download/"+tag+"/"+name)));
    }
    private static void check(boolean ok) {if(!ok) throw new AssertionError();}
    public static void main(String[] args) throws Exception {
        JSONObject bad=release("android-v30.0.0","Diffcut-Android-v30.0.0.apk",false);
        bad.getJSONArray("assets").getJSONObject(0).put("browser_download_url","https://example.com/file.apk");
        JSONArray rows=new JSONArray().put(release("v99.1.0","Diffcut-Android-v99.1.0.apk",false))
            .put(release("android-cut-v1","Diffcut-RPG-Cut.apk",false)).put(release("android-v10.0.0","Diffcut-Android-v10.0.0.apk",true))
            .put(release("android-v9.0.0","Diffcut-Android-v8.0.0.apk",false)).put(bad);
        check(MobileUpdate.select(rows,null)==null);
        rows.put(release("android-v0.4.10","Diffcut-Android-v0.4.10-debug.apk",false))
            .put(release("android-v0.4.9","Diffcut-Android-v0.4.9.apk",false));
        check("0.4.10".equals(MobileUpdate.select(rows,null).version));
        check(MobileUpdate.compare("0.3.1","0.4.5")<0);
        check(MobileUpdate.compare("0.4.5","0.4.5")==0);
        if(args.length>0) {
            MobileUpdate.Release found=MobileUpdate.select(new JSONArray(Files.readString(Paths.get(args[0]))),null);
            System.out.println("GitHub latest mobile APK: "+(found==null?"none":found.version));
        }
        System.out.println("Mobile update selection tests passed");
    }
}
