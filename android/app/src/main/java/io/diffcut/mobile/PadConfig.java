package io.diffcut.mobile;

import android.content.Context;
import android.graphics.Color;
import java.io.*;
import java.nio.charset.StandardCharsets;
import org.json.*;

/** JSON is the backing model: retain extra fields and original coordinate precision on round trip. */
final class PadConfig {
    static final int MAX=64, MAX_BYTES=256*1024;
    static final String GLOBAL="global"; // game IDs are 32 hex digits
    static final String[] PRESETS={"经典 · 方向摇杆 / A / B / Shift", "扩展 · 经典 + Q / W / Ctrl / Tab", "键盘 · 方向摇杆 / Z / X / C / Shift / 空格"};
    static JSONObject read(InputStream stream) throws Exception {
        if(stream==null) throw new IOException("无法读取文件");
        ByteArrayOutputStream bytes=new ByteArrayOutputStream();
        byte[] buf=new byte[8192]; int n;
        while((n=stream.read(buf))!=-1) {
            if(bytes.size()+n>MAX_BYTES) throw new IOException("布局不能超过 256 KiB");
            bytes.write(buf,0,n);
        }
        String s=new String(bytes.toByteArray(),StandardCharsets.UTF_8);
        if(s.startsWith("\ufeff")) s=s.substring(1);
        int depth=0; boolean quoted=false,escape=false;
        for(int i=0;i<s.length();i++) {
            char ch=s.charAt(i);
            if(escape) { escape=false; continue; }
            if(quoted && ch=='\\') { escape=true; continue; }
            if(ch=='"') quoted=!quoted;
            if(!quoted && (ch=='{'||ch=='[') && ++depth>16) throw new IOException("布局嵌套过深");
            if(!quoted && (ch=='}'||ch==']')) depth--;
        }
        if(depth!=0 || quoted || s.contains("\ufffd")) throw new IOException("需要 UTF-8 JSON");
        JSONTokener parser=new JSONTokener(s);
        JSONObject obj=new JSONObject(parser);
        if(parser.nextClean()!=0) throw new IOException("布局尾部有无效内容");
        validate(obj); return obj;
    }
    static String snapshot(JSONObject profile) throws Exception {
        validate(profile);
        String json=profile.toString();
        // Apply the same byte and nesting limits as the import path, so snapshots round-trip.
        read(new ByteArrayInputStream(json.getBytes(StandardCharsets.UTF_8)));
        return json;
    }
    static void number(JSONObject obj,String key,double min,double max,boolean integer) throws JSONException {
        Object value=obj.get(key);
        if(value instanceof Number) {
            double n=((Number)value).doubleValue();
            if(n>=min && n<=max && (!integer || n==Math.floor(n))) return;
        }
        throw new JSONException(key+" 必须在 "+min+" 到 "+max+" 之间");
    }
    static void color(JSONObject obj,String key) throws JSONException {
        if(!obj.getString(key).matches("#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?")) throw new JSONException("颜色请使用 #RRGGBB 或 #AARRGGBB");
        Color.parseColor(obj.getString(key));
    }
    static void validate(JSONObject profile) throws JSONException {
        JSONArray list=profile.getJSONArray("elements");
        if(list.length()>MAX) throw new JSONException("最多 64 个控件");
        for(String dir:new String[]{"Down","Up"}) {
            if(profile.has("vibrateMS"+dir)) number(profile,"vibrateMS"+dir,0,500,true);
            if(profile.has("vibrateAMP"+dir)) number(profile,"vibrateAMP"+dir,0,255,true);
        }
        for(int i=0;i<list.length();i++) {
            JSONObject e=list.getJSONObject(i);
            for(String k:new String[]{"x","y","alpha"}) number(e,k,0,1,false);
            number(e,"scale",0.25,4,false);
            color(e,"backgroundColor");color(e,"foregroundColor");
            switch(e.getString("type")) {
                case "button":
                    number(e,"keyCode",1,255,true);
                    if(!(e.get("name") instanceof String) || e.getString("name").length()>20) throw new JSONException("标签最长 20 字符");
                    break;
                case "stick":
                    for(String dir:directions) number(e.getJSONObject("maps"),dir,1,255,true);
                    number(e,"deadzone",0,0.95,false); color(e,"deadzoneColor"); break;
                default: throw new JSONException("仅支持 button 和 stick");
            }
        }
    }
    static final String[] directions={"up","down","left","right"};
    static JSONObject element(String label,int key,double x,double y) throws JSONException {
        JSONObject e=new JSONObject().put("x",x).put("y",y).put("alpha",0.55).put("scale",1)
            .put("foregroundColor","#ffffff").put("backgroundColor","#382555").put("vibrate",false);
        if(key>0) return e.put("type","button").put("name",label).put("keyCode",key);
        return e.put("type","stick").put("maps",new JSONObject().put("up",38).put("down",40).put("left",37).put("right",39))
            .put("deadzone",0.18).put("deadzoneColor","#160c29").put("centerCircle",true).put("autoCenter",false).put("fourWayMode",true);
    }
    static JSONObject defaults(Context context) {
        try(InputStream in=context.getAssets().open("default-pad.json")) { return read(in); }
        catch(Exception e) {
            android.util.Log.w("Diffcut","Cannot load default pad; using Classic",e);
            return classic();
        }
    }
    private static JSONObject classic() {
        try {
            JSONArray elements=new JSONArray().put(element("",0,.16,.73)).put(element("A",13,.91,.68))
                .put(element("B",27,.81,.81)).put(element("Shift",16,.81,.54));
            return new JSONObject().put("name","Diffcut").put("description","MV / MZ").put("elements",elements)
                .put("vibrateMSDown",18).put("vibrateAMPDown",50).put("vibrateMSUp",0).put("vibrateAMPUp",25);
        } catch(JSONException e) { throw new AssertionError(e); }
    }
    static JSONObject preset(int index) {
        JSONObject p=classic();
        if(index==0)return p;
        try {
            JSONArray keys=p.getJSONArray("elements");
            if(index==1) {
                keys.put(element("Q",81,.09,.36)).put(element("W",87,.21,.36))
                    .put(element("Ctrl",17,.81,.34)).put(element("Tab",9,.92,.34));
                p.put("name","扩展");
            } else if(index==2) {
                keys.put(1,element("Z",90,.91,.68)).put(2,element("X",88,.79,.81))
                    .put(element("C",67,.91,.43)).put(element("空格",32,.67,.81));
                p.put("name","键盘");
            } else throw new IllegalArgumentException();
            return p;
        } catch(JSONException e) { throw new AssertionError(e); }
    }
    static JSONObject stored(Context c,String id) {
        String value=c.getSharedPreferences("controls",0).getString(id,null);
        if(value!=null) try { JSONObject obj=new JSONObject(value); validate(obj); return obj; } catch(JSONException ignored) { }
        return null;
    }
    static JSONObject load(Context c,String id) {
        JSONObject p=stored(c,id);
        if(p==null && !GLOBAL.equals(id))p=stored(c,GLOBAL);
        return p!=null?p:defaults(c);
    }
}
