package io.diffcut.mobile;

/** Reads the per-game DCP base key supplied by the desktop extractor. */
final class DcpKeyStore {
    private static final String KEY_FILE="dcp-key.txt";
    private DcpKeyStore() { }
    static byte[] resolve(String text) {
        if(text==null) throw new IllegalArgumentException("缺少 "+KEY_FILE);
        String value=text.replace("\uFEFF","").trim();
        if(!value.matches("[0-9a-fA-F]{64}"))
            throw new IllegalArgumentException(KEY_FILE+" 必须只包含 64 位十六进制密钥");
        byte[] out=new byte[32];
        for(int i=0;i<out.length;i++) out[i]=(byte)Integer.parseInt(value.substring(i*2,i*2+2),16);
        return out;
    }
}
