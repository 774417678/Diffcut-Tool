package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.widget.Toast;
import java.io.*;
import java.nio.file.*;
import java.util.Arrays;
import java.util.concurrent.atomic.AtomicBoolean;

/** Explicitly initiated update. The game WebView never performs the download. */
final class CutPlugin {
    private static final String ID="io.diffcut.cut", CLASS="io.diffcut.mobile.CutActivity";
    static final int REQUEST=42, SETTINGS=43, INSTALL=44;
    private static final AtomicBoolean busy=new AtomicBoolean();
    private static boolean api(ActivityInfo info) {
        return info!=null && info.exported && info.enabled && CLASS.equals(info.name) && info.metaData!=null && info.metaData.getInt("diffcut.api")==1;
    }
    static void open(Activity a,String folder,boolean processed) {
        PackageManager pm=a.getPackageManager();
        Intent intent=new Intent().setClassName(ID,CLASS);
        String status="未安装 · 可在应用内下载，安装后离线使用。";
        boolean ready=false;
        try {
            PackageInfo info=pm.getPackageInfo(ID,0);
            if(pm.checkSignatures(a.getPackageName(),ID)!=PackageManager.SIGNATURE_MATCH)
                status="签名不匹配，已拒绝启动。请核实插件来源。";
            else if(api(pm.getActivityInfo(intent.getComponent(),PackageManager.GET_META_DATA))) {
                ready=true; status="已安装  "+info.versionName+"   ·   签名已验证";
            } else status="接口不兼容，请更新插件。";
        } catch(PackageManager.NameNotFoundException ignored) { }
        AlertDialog.Builder dialog=new AlertDialog.Builder(a).setTitle("RPG 本地裁剪")
            .setMessage(status+"\n\n"+(processed?"当前游戏已有裁剪或共享标记，请选择未裁剪原版。":
                folder==null?"在游戏详情中选择「本地裁剪」开始。":"原版："+folder+"\n插件在本机生成独立副本，不覆盖原游戏。")+
                "\n\n应用内下载：GitHub 直连 → 国内加速镜像（GH-Proxy）。仅请求公开插件，不上传游戏或存档。")
            .setNegativeButton("关闭",null)
            .setNeutralButton(ready?"检查更新":"下载插件",(d,i)->download(a));
        if(ready && folder!=null && !processed)dialog.setPositiveButton("打开插件",(d,i)->{
            try { a.startActivityForResult(intent.putExtra("source",folder),REQUEST); }
            catch(ActivityNotFoundException | SecurityException e) { Toast.makeText(a,"插件不可用，请重新安装同签名版本",Toast.LENGTH_LONG).show(); }
        });
        dialog.show();
    }
    private static long code(PackageInfo info) { return Build.VERSION.SDK_INT>=28?info.getLongVersionCode():info.versionCode; }
    private static Signature[] signers(PackageInfo info) {
        return Build.VERSION.SDK_INT>=28?(info.signingInfo==null?null:info.signingInfo.getApkContentsSigners()):info.signatures;
    }
    private static PackageInfo verify(Activity a,File apk) throws Exception {
        PackageManager pm=a.getPackageManager();
        int flags=Build.VERSION.SDK_INT>=28?PackageManager.GET_SIGNING_CERTIFICATES:PackageManager.GET_SIGNATURES;
        PackageInfo info=pm.getPackageArchiveInfo(apk.getAbsolutePath(),flags|PackageManager.GET_ACTIVITIES|PackageManager.GET_META_DATA);
        if(info==null || !ID.equals(info.packageName) || code(info)<1 || info.applicationInfo==null || info.applicationInfo.minSdkVersion>Build.VERSION.SDK_INT)
            throw new IOException("不是兼容的裁剪安装包");
        Signature[] sig=signers(info);
        if(sig==null || sig.length!=1 || !Arrays.equals(sig,signers(pm.getPackageInfo(a.getPackageName(),flags))))throw new IOException("拒绝非同签名安装包");
        boolean matched=false;
        if(info.activities!=null)for(ActivityInfo activity:info.activities)matched|=api(activity);
        if(!matched)throw new IOException("插件接口不兼容");
        try {
            PackageInfo installed=pm.getPackageInfo(ID,0);
            if(pm.checkSignatures(ID,a.getPackageName())!=PackageManager.SIGNATURE_MATCH)throw new IOException("已安装的插件签名不匹配");
            if(code(info)<code(installed))throw new IOException("拒绝降级");
            if(code(info)==code(installed))return null;
        } catch(PackageManager.NameNotFoundException notInstalled) { }
        return info;
    }
    private static void download(Activity a) {
        if(!busy.compareAndSet(false,true)) {toast(a,"下载仍在进行，请稍后重试");return;}
        AtomicBoolean cancel=new AtomicBoolean();
        ProgressDialog dialog=new ProgressDialog(a);dialog.setTitle("下载 RPG 裁剪插件");dialog.setProgressStyle(ProgressDialog.STYLE_HORIZONTAL);
        dialog.setMessage("连接 GitHub…");dialog.setCancelable(true);dialog.setOnCancelListener(d->cancel.set(true));
        dialog.setButton(DialogInterface.BUTTON_NEGATIVE,"取消",(d,i)->cancel.set(true));dialog.show();
        new Thread(()->{
            StringBuilder error=new StringBuilder();
            File temp=new File(a.getCacheDir(),"incoming-cut.apk");
            try {
                for(int i=0;i<PluginDownload.URLS.length;i++) {
                    if(cancel.get()||a.isDestroyed())return;
                    final long deadline=SystemClock.elapsedRealtime()+45000;
                    try {
                        PluginDownload.fetch(i,temp,(route,n,total)->{
                            if(cancel.get()||a.isDestroyed()||SystemClock.elapsedRealtime()>deadline)throw new InterruptedIOException();
                            a.runOnUiThread(()->{
                                if(!dialog.isShowing())return;
                                dialog.setMessage((route==0?"GitHub 直连":"国内加速镜像 · GH-Proxy")+"   "+n/1024+" KiB");
                                dialog.setIndeterminate(total<=0);if(total>0){dialog.setMax(total);dialog.setProgress(n);}
                            });
                        });
                        PackageInfo info=verify(a,temp);
                        if(cancel.get()||a.isDestroyed())return;
                        if(info!=null)Files.move(temp.toPath(),PluginFile.file(a).toPath(),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
                        a.runOnUiThread(()->{
                            if(a.isDestroyed()||a.isFinishing()||cancel.get())return;
                            if(info==null)toast(a,"已是当前版本，无需更新");
                            else new AlertDialog.Builder(a).setTitle("插件已下载 · "+info.versionName).setMessage("包名、签名与接口已核对。继续后由系统确认安装。")
                                .setNegativeButton("取消",(d,k)->PluginFile.file(a).delete()).setPositiveButton("安装",(d,k)->install(a,true)).show();
                        });
                        return;
                    } catch(Exception e) {
                        error.append(i==0?"GitHub：":"镜像：").append(reason(e)).append('\n');
                    }
                }
                a.runOnUiThread(()->{
                    if(!a.isDestroyed()&&!a.isFinishing()&&!cancel.get())new AlertDialog.Builder(a).setTitle("未能取得插件")
                        .setMessage(error+"\n请检查网络或插件是否已发布。已有版本不受影响。")
                        .setNegativeButton("关闭",null).setPositiveButton("重试",(d,k)->download(a)).show();
                });
            } finally {
                temp.delete();busy.set(false);a.runOnUiThread(()->{if(!a.isDestroyed()&&dialog.isShowing())dialog.dismiss();});
            }
        },"Diffcut-Plugin-Download").start();
    }
    private static String reason(Exception e) {
        if(e instanceof java.net.UnknownHostException)return "无法解析地址";
        if(e instanceof InterruptedIOException)return "连接超时";
        if(e instanceof javax.net.ssl.SSLException)return "安全连接失败";
        if(e.getClass()==IOException.class && e.getMessage()!=null && e.getMessage().length()<48)return e.getMessage();
        return "下载或校验失败";
    }
    private static void toast(Activity a,String s){Toast.makeText(a,s,Toast.LENGTH_LONG).show();}
    static void install(Activity a,boolean ask) {
        try {
            if(!a.getPackageManager().canRequestPackageInstalls()) {
                if(ask)a.startActivityForResult(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+a.getPackageName())),SETTINGS);
                else toast(a,"系统未允许此来源安装，请授权后重试");
                return;
            }
            if(verify(a,PluginFile.file(a))==null){toast(a,"已安装同一版本");return;}
            Intent intent=new Intent(Intent.ACTION_INSTALL_PACKAGE).setDataAndType(PluginFile.URI,PluginFile.MIME)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION).putExtra(Intent.EXTRA_RETURN_RESULT,true);
            a.startActivityForResult(intent,INSTALL);
        } catch(Exception e){toast(a,"无法安装，请重新下载或检查系统安装权限");}
    }
    static void finished(Activity a,int result) {
        a.revokeUriPermission(PluginFile.URI,Intent.FLAG_GRANT_READ_URI_PERMISSION);
        PluginFile.file(a).delete();
        toast(a,result==Activity.RESULT_OK?"插件安装完成，请从游戏详情打开":"未完成安装");
    }
}
