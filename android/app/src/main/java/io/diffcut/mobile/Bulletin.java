package io.diffcut.mobile;

import android.app.AlertDialog;
import android.content.*;
import java.io.*;
import java.net.URL;
import javax.net.ssl.HttpsURLConnection;
import org.json.*;
import java.nio.charset.StandardCharsets;

final class Bulletin {
    private final MainActivity a;
    private final SharedPreferences cache;
    private String release="正在检查移动端更新…", state="正在刷新公告…";
    private boolean fresh, loading;
    private int pending;
    private AlertDialog dialog;
    Bulletin(MainActivity activity){
        a=activity;cache=a.getSharedPreferences("bulletin",0);
    }
    String label(){return fresh?"发现新版":cache.getBoolean("unread",false)?"公告 •":"公告";}
    void start(){
        if(loading)return;
        loading=true;pending=2;state="正在刷新公告…";release="正在检查移动端更新…";refresh();
        new Thread(()->{
            try{
                MobileUpdate.Release r=MobileUpdate.check().latest;
                String v=a.getPackageManager().getPackageInfo(a.getPackageName(),0).versionName;
                boolean newer=r!=null && MobileUpdate.compare(r.version,v)>0;
                String result=r==null?"未找到 Android 发布":newer?"发现新版 v"+r.version+"，当前 v"+v:"当前 v"+v+"，暂无更新";
                a.runOnUiThread(()->{fresh=newer;release=result;complete();});
            }catch(Exception e){a.runOnUiThread(()->{release="版本检查失败，可在设置中重试";complete();});}
        },"startup-version").start();
        new Thread(()->{
            try{
                String raw="https://raw.githubusercontent.com/"+MobileUpdate.REPO+"/main/announcements.json";
                String s=null;
                for(String url:new String[]{raw,"https://api.github.com/repos/"+MobileUpdate.REPO+"/contents/announcements.json?ref=main","https://gh-proxy.com/"+raw}){
                    try{s=fetch(url);break;}catch(Exception e){android.util.Log.w("DCToolNews","公告源不可用: "+e.getClass().getSimpleName());}
                }
                if(s==null)throw new IOException();
                if(!s.equals(cache.getString("text","")))cache.edit().putString("text",s).putBoolean("unread",!s.isEmpty()).apply();
                a.runOnUiThread(()->{state="公告已刷新";complete();});
            }catch(Exception e){a.runOnUiThread(()->{state=cache.contains("text")?"离线 · 上次公告":"公告获取失败";complete();});}
        },"startup-news").start();
    }
    private void complete(){if(--pending==0)loading=false;refresh();}
    private String fetch(String url) throws Exception {
        HttpsURLConnection c=(HttpsURLConnection)new URL(url).openConnection();
        c.setRequestProperty("Accept","application/vnd.github.raw+json");
        c.setRequestProperty("User-Agent","Diffcut-Android-News");
        c.setConnectTimeout(5000);c.setReadTimeout(8000);c.setUseCaches(false);c.setInstanceFollowRedirects(false);
        try{
            if(c.getResponseCode()!=200)throw new IOException();
            ByteArrayOutputStream bytes=new ByteArrayOutputStream();
            try(InputStream input=c.getInputStream()){
                byte[] b=new byte[8192];
                for(int n;(n=input.read(b))!=-1;){if(bytes.size()+n>262144)throw new IOException();bytes.write(b,0,n);}
            }
            String v=a.getPackageManager().getPackageInfo(a.getPackageName(),0).versionName;
            JSONArray list=new JSONArray(bytes.toString("UTF-8"));
            StringBuilder out=new StringBuilder();
            for(int i=0;i<list.length();i++){
                JSONObject item=list.getJSONObject(i);
                String title=item.getString("title").trim(), body=item.getString("body").trim();
                if(title.isEmpty()||body.isEmpty())throw new IOException();
                if(title.startsWith("Windows ") || !item.optString("platform","android").matches("(?i)all|android"))continue;
                if(item.has("minVersion") && MobileUpdate.compare(v,item.getString("minVersion").replaceFirst("^[vV]",""))<0)continue;
                if(item.has("beforeVersion") && MobileUpdate.compare(v,item.getString("beforeVersion").replaceFirst("^[vV]",""))>=0)continue;
                out.append("【").append(title).append("】\n").append(body).append("\n\n");
            }
            return out.toString().trim();
        }finally{c.disconnect();}
    }
    private String text(){return release+"\n"+state+"\n\n"+cache.getString("text","");}
    private void refresh(){
        if(a.isDestroyed()||a.isFinishing())return;
        if(dialog!=null && dialog.isShowing()){
            dialog.setMessage(text());
            cache.edit().putBoolean("unread",false).apply();
        }
        a.newsChanged();
    }
    void show(){
        dialog=new AlertDialog.Builder(a).setTitle("版本与公告").setMessage(text()).setNegativeButton("关闭",null)
            .setPositiveButton("刷新",null).setNeutralButton("发布页",(d,i)->a.startActivity(new Intent(Intent.ACTION_VIEW,
            android.net.Uri.parse("https://github.com/"+MobileUpdate.REPO+"/releases")))).show();
        dialog.getButton(-1).setOnClickListener(v->start());refresh();
    }
}
