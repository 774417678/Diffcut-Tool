package io.diffcut.mobile;

import java.io.*;
import java.net.*;
import javax.net.ssl.HttpsURLConnection;

/** Public release only. No cookies, API tokens, arbitrary URLs or game identifiers. */
final class PluginDownload {
    private static final String ASSET="https://github.com/774417678/Diffcut-Tool/releases/download/android-cut-v1/Diffcut-RPG-Cut.apk";
    static final String[] URLS={ASSET,"https://gh-proxy.com/"+ASSET};
    static final int MAX=32*1024*1024;
    interface Progress { void update(int route,int bytes,int total) throws IOException; }
    static boolean allowed(URL url,int route) {
        String host=url.getHost();
        return "https".equals(url.getProtocol()) && url.getUserInfo()==null && (url.getPort()==-1||url.getPort()==443)
            && ("github.com".equals(host)||"release-assets.githubusercontent.com".equals(host)||"objects.githubusercontent.com".equals(host)
                ||"github-releases.githubusercontent.com".equals(host)||(route==1 && "gh-proxy.com".equals(host)));
    }
    static void copy(InputStream in,OutputStream out,int size,int route,Progress progress) throws IOException {
        if(size>MAX || size==0 || size< -1)throw new IOException("插件大小异常");
        byte[] buf=new byte[32768];int n=0;
        for(int k;(k=in.read(buf))!=-1;) {
            n+=k;if(n>MAX || (size>0 && n>size))throw new IOException("插件超出长度限制");
            progress.update(route,n,size);out.write(buf,0,k);
        }
        if(n==0 || (size>0 && n!=size))throw new IOException("下载不完整");
    }
    static void fetch(int route,File path,Progress progress) throws IOException {
        URL url=new URL(URLS[route]);
        for(int i=0;i<5;i++) {
            if(!allowed(url,route))throw new IOException("拒绝未知下载地址");
            progress.update(route,0,-1);
            HttpsURLConnection c=(HttpsURLConnection)url.openConnection();
            try {
                c.setInstanceFollowRedirects(false);c.setUseCaches(false);c.setConnectTimeout(6500);c.setReadTimeout(12000);
                c.setRequestProperty("Accept-Encoding","identity");c.setRequestProperty("User-Agent","Diffcut-Android/0.4.3");
                int code=c.getResponseCode();
                if(code==301||code==302||code==303||code==307||code==308) {
                    String next=c.getHeaderField("Location");if(next==null)throw new IOException("无效重定向");
                    url=new URL(url,next);continue;
                }
                if(code!=200)throw new IOException("HTTP "+code);
                if(c.getContentLengthLong()>MAX)throw new IOException("插件过大");
                try(InputStream input=c.getInputStream();FileOutputStream output=new FileOutputStream(path)) {
                    copy(input,output,c.getContentLength(),route,progress);output.getFD().sync();
                }
                return;
            } finally {c.disconnect();}
        }
        throw new IOException("重定向次数过多");
    }
}
