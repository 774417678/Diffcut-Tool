package io.diffcut.mobile;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.SharedPreferences;
import android.os.Build;
import android.widget.Toast;
import io.diffcut.mobile.RenderPlan.Mode;

final class RendererSettings {
    private final SharedPreferences prefs;
    private final String key, cache;
    private final boolean mv;
    private static final String[] labels={"自动（优先内置）","内置 Gecko","系统 WebView","内置 Gecko · Canvas"};

    RendererSettings(Activity activity,String id,String engine) {
        prefs=activity.getSharedPreferences("workspace",Activity.MODE_PRIVATE);
        mv="MV".equals(engine);
        key="renderer."+id+"."+engine;
        cache=key+".ok."+BuildConfig.VERSION_CODE+"."+Build.FINGERPRINT.hashCode();
    }

    private Mode read(String name,Mode fallback) {
        try {
            Mode mode=Mode.valueOf(prefs.getString(name,fallback.name()));
            return !mv && mode==Mode.CANVAS ? fallback : mode;
        } catch(IllegalArgumentException e) { return fallback; }
    }

    private Mode preference() {
        return read(key,prefs.getBoolean("gecko",true)?Mode.AUTO:Mode.WEBVIEW);
    }

    RenderPlan plan(boolean linked) {
        return new RenderPlan(preference(),read(cache,Mode.AUTO),mv,linked);
    }

    void remember(RenderPlan plan,boolean canvas) {
        if(plan.preference!=Mode.AUTO || preference()!=Mode.AUTO || !plan.confirmed) return;
        Mode mode=mv && canvas && plan.current==Mode.GECKO ? Mode.CANVAS : plan.current;
        prefs.edit().putString(cache,mode.name()).apply();
    }

    static String label(Mode mode) { return labels[mode.ordinal()]; }

    void choose(Activity activity) {
        String[] choices=java.util.Arrays.copyOf(labels,mv?4:3);
        new AlertDialog.Builder(activity).setTitle("本游戏的渲染模式")
            .setSingleChoiceItems(choices,preference().ordinal(),(dialog,i)->{
                prefs.edit().putString(key,Mode.values()[i].name()).remove(cache).apply();
                dialog.dismiss();
                Toast.makeText(activity,"下次启动生效",Toast.LENGTH_SHORT).show();
            }).setNeutralButton("跟随全局设置",(dialog,i)->{
                prefs.edit().remove(key).remove(cache).apply();
                Toast.makeText(activity,"下次启动生效",Toast.LENGTH_SHORT).show();
            }).setNegativeButton("取消",null).show();
    }
}
