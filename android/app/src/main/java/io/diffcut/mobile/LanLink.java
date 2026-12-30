package io.diffcut.mobile;

import android.content.*;
import android.os.Build;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.*;
import java.util.*;
import javax.net.ssl.*;

final class LanLink implements Closeable {
    static final int PORT=48427;
    static final long MAX=32L<<30;
    static final class PC {
        final String pin,host,name;
        final Set<String> routes=new LinkedHashSet<>();
        String destinations(){return String.join(",",routes);}
        String info(){
            if(routes.size()>1)return routes.contains("127.0.0.1")?"USB + Wi-Fi · 可聚合":"多地址 · 聚合";
            return host.equals("127.0.0.1")?"USB 直连":host;
        }
        PC(String pin,String host,String name){this.pin=pin;this.host=host;this.name=name;routes.add(host);}
    }
    static SharedPreferences prefs(Context c){return c.getSharedPreferences("lan-bindings-v1",0);}
    static boolean local(InetAddress ip){
        return ip instanceof Inet4Address && (ip.isSiteLocalAddress()||ip.isLinkLocalAddress()||ip.isLoopbackAddress());
    }
    static PC greet(Socket s)throws IOException{
        s.setSoTimeout(1200);
        ByteArrayOutputStream b=new ByteArrayOutputStream();
        while(b.size()<256){
            int v=s.getInputStream().read();if(v<0)break;
            if(v==10){
                String[] f=b.toString("UTF-8").split(" ",3);
                if(f.length==3 && f[0].equals("DCTOOL-USB/1") && f[1].matches("[0-9a-f]{64}") && f[2].matches("[\\p{L}\\p{Nd}_.-]{1,63}"))
                    return new PC(f[1],"127.0.0.1",f[2]);
                break;
            }
            b.write(v);
        }
        throw new IOException("USB 设备应答错误");
    }
    static String resolve(String pin,String saved){
        Set<String> routes=new LinkedHashSet<>();
        try{find(pc->{if(pin.equals(pc.pin))routes.add(pc.host);});}catch(IOException|SecurityException ignored){}
        if(saved!=null)for(String h:saved.split(","))if(!h.isEmpty()&&!h.equals("127.0.0.1"))routes.add(h);
        String wifi=null;
        for(String h:routes)if(!h.equals("127.0.0.1")){wifi=h;break;}
        // Pin validation in LanLink is mandatory, including for saved addresses.
        return wifi==null?"127.0.0.1":"127.0.0.1,"+wifi;
    }
    static void find(java.util.function.Consumer<PC> add) throws IOException {
        try(Socket usb=new Socket()){
            usb.connect(new InetSocketAddress("127.0.0.1",48428),600);
            add.accept(greet(usb));usb.getOutputStream().write(0);
        }catch(IOException ignored){}
        try(DatagramSocket s=new DatagramSocket()){
            s.setBroadcast(true);s.setSoTimeout(300);
            Set<InetAddress> targets=new HashSet<>();
            targets.add(InetAddress.getByName("255.255.255.255"));
            for(NetworkInterface nic:Collections.list(NetworkInterface.getNetworkInterfaces()))
                if(nic.isUp()&&!nic.isLoopback()) for(InterfaceAddress a:nic.getInterfaceAddresses())
                    if(a.getBroadcast()!=null && local(a.getAddress()))targets.add(a.getBroadcast());
            byte[] q="DCTOOL-LAN/1?".getBytes(StandardCharsets.US_ASCII);
            for(int round=0;round<3;round++){
                for(InetAddress t:targets)try{s.send(new DatagramPacket(q,q.length,t,PORT));}catch(IOException ignored){}
                long end=System.nanoTime()+750000000L;
                while(System.nanoTime()<end){
                    if(Thread.currentThread().isInterrupted())return;
                    DatagramPacket p=new DatagramPacket(new byte[256],256);
                    try{s.receive(p);}catch(SocketTimeoutException e){continue;}
                    String[] f=new String(p.getData(),0,p.getLength(),StandardCharsets.UTF_8).split(" ",3);
                    if(!local(p.getAddress()) || f.length!=3 || !f[0].equals("DCTOOL-LAN/1") ||
                        !f[1].matches("[0-9a-f]{64}") || !f[2].matches("[\\p{L}\\p{Nd}_.-]{1,63}"))continue;
                    add.accept(new PC(f[1],p.getAddress().getHostAddress(),f[2]));
                }
            }
        }
    }
    private final SSLSocket socket;
    final BufferedInputStream input;
    final BufferedOutputStream output;
    static String hex(byte[] b){
        StringBuilder s=new StringBuilder();
        for(byte v:b)s.append(Character.forDigit((v>>4)&15,16)).append(Character.forDigit(v&15,16));
        return s.toString();
    }
    LanLink(String host,String pin) throws Exception{
        if(!host.matches("[0-9.]{7,15}") || !local(InetAddress.getByName(host)) || !pin.matches("[a-f0-9]{64}"))throw new IOException("无效的电脑地址");
        SSLContext ctx=SSLContext.getInstance("TLS");
        ctx.init(null,new TrustManager[]{new X509TrustManager(){
            public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            public void checkClientTrusted(X509Certificate[] c,String t) throws CertificateException {throw new CertificateException();}
            public void checkServerTrusted(X509Certificate[] c,String t) throws CertificateException{
                try{
                    if(c==null||c.length!=1||!hex(MessageDigest.getInstance("SHA-256").digest(c[0].getEncoded())).equals(pin))
                        throw new CertificateException("电脑身份不一致");
                    c[0].checkValidity();
                }catch(NoSuchAlgorithmException e){throw new CertificateException(e);}
            }
        }},null);
        Socket raw=new Socket();
        try{
            boolean usb=host.equals("127.0.0.1");
            raw.setTcpNoDelay(true);
            raw.connect(new InetSocketAddress(host,usb?48428:PORT),usb?1200:3500);
            if(usb){
                if(!greet(raw).pin.equals(pin))throw new IOException("USB 电脑身份不一致");
                raw.getOutputStream().write(1);
            }
            socket=(SSLSocket)ctx.getSocketFactory().createSocket(raw,host,usb?48428:PORT,true);
        }catch(Exception ex){raw.close();throw ex;}
        try{
            socket.setTcpNoDelay(true);
            socket.setEnabledProtocols(new String[]{"TLSv1.2"});
            socket.setSoTimeout(12000);socket.startHandshake();
            socket.setSoTimeout(90000);input=new BufferedInputStream(socket.getInputStream(),131072);
            output=new BufferedOutputStream(socket.getOutputStream(),131072);
        }catch(Exception e){close();throw e;}
    }
    void inboxTimeout()throws IOException{socket.setSoTimeout(4500);}
    void send(String command)throws IOException{
        output.write((command+"\n").getBytes(StandardCharsets.UTF_8));output.flush();
    }
    static final class Busy extends IOException{Busy(){super("电脑正在处理其他任务");}}
    String line()throws IOException{
        ByteArrayOutputStream b=new ByteArrayOutputStream();
        while(b.size()<1024){
            int x=input.read();if(x==-1)throw new EOFException("电脑已断开连接");
            if(x==10){
                String s=b.toString("UTF-8");
                if(s.equals("ERR 电脑正在处理其他任务"))throw new Busy();
                if(s.startsWith("ERR ")||s.startsWith("AUTH "))throw new IOException(s.substring(s.indexOf(' ')+1));
                return s;
            }
            b.write(x);
        }
        throw new IOException("电脑返回的消息过长");
    }
    void pair(Context c,PC pc)throws IOException{
        send("PAIR "+Base64.getEncoder().encodeToString(Build.MODEL.getBytes(StandardCharsets.UTF_8)));
        String r=line();if(!r.matches("TOKEN [a-f0-9]{64}"))throw new IOException("绑定回复无效");
        send("ACK");if(!line().equals("OK"))throw new IOException("电脑未保存绑定");
        if(!prefs(c).edit().putString(pc.pin,r.substring(6)).putString("name:"+pc.pin,pc.name).commit())throw new IOException("本地保存失败");
    }
    public void close()throws IOException{socket.close();}
}
