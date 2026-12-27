package io.diffcut.mobile;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

/** Read-only overlay for files embedded in an Enigma Virtual Box executable. */
final class EvbArchive {
    static final class Node {
        final String path;
        final long offset, originalSize, storedSize;
        Node(String path,long offset,long originalSize,long storedSize) {
            this.path=path; this.offset=offset; this.originalSize=originalSize; this.storedSize=storedSize;
        }
    }
    private static final class Offset { long value; Offset(long value) { this.value=value; } }
    private final File file;
    private final Map<String,Node> files=new HashMap<>();

    private EvbArchive(File file) { this.file=file; }

    Map<String,Node> files() { return files; }

    static EvbArchive open(File archive) throws IOException {
        long magic=findMagic(archive);
        if(magic<0) return null;
        try(RandomAccessFile raf=new RandomAccessFile(archive,"r")) {
            raf.seek(magic);
            byte[] header=new byte[64]; raf.readFully(header);
            if(header[0]!='E' || header[1]!='V' || header[2]!='B' || header[3]!=0) return null;
            long mainSize=readU32(raf);
            raf.skipBytes(8);
            long mainCount=readU32(raf);
            long absOffset=raf.getFilePointer()+mainSize-12;
            raf.seek(raf.getFilePointer()-1);
            EvbArchive result=new EvbArchive(archive);
            result.readChildren(raf,new Offset(absOffset),"",mainCount,0);
            if(result.files.isEmpty()) return null;
            return result;
        }
    }

    private static long findMagic(File archive) throws IOException {
        final byte[] magic={'E','V','B',0};
        try(RandomAccessFile raf=new RandomAccessFile(archive,"r")) {
            byte[] block=new byte[1024*1024+3];
            long position=0;
            int carry=0;
            while(position<raf.length()) {
                int want=(int)Math.min(1024*1024,raf.length()-position);
                raf.seek(position);
                raf.readFully(block,carry,want);
                int length=carry+want;
                for(int i=0;i+4<=length;i++) {
                    if(block[i]==magic[0] && block[i+1]==magic[1] && block[i+2]==magic[2] && block[i+3]==magic[3])
                        return position-carry+i;
                }
                position+=want;
                carry=Math.min(3,length);
                System.arraycopy(block,length-carry,block,0,carry);
            }
        }
        return -1;
    }

    private void readChildren(RandomAccessFile raf,Offset offset,String parent,long count,int depth) throws IOException {
        if(depth>64) throw new IOException("EVB folder depth exceeded");
        for(long i=0;i<count;i++) {
            readU32(raf); // header size
            raf.skipBytes(8);
            long objects=readU32(raf);
            String name=readName(raf);
            int type=raf.read();
            if(type==2) {
                raf.skipBytes(2);
                long original=readU32(raf);
                raf.skipBytes(4+8+8+8+15);
                long stored=readU32(raf);
                long fileOffset=offset.value;
                offset.value+=stored;
                String path=join(parent,name);
                files.put(path.toLowerCase(Locale.ROOT),new Node(path,fileOffset,original,stored));
            } else if(type==3) {
                raf.skipBytes(25);
                String path=join(parent,name);
                readChildren(raf,offset,path,objects,depth+1);
            } else {
                throw new IOException("Unknown EVB node type "+type);
            }
        }
    }

    private static String join(String parent,String name) {
        if(name.equals("%DEFAULT FOLDER%")) return parent;
        name=name.replace('\\','/');
        while(name.startsWith("/")) name=name.substring(1);
        while(name.endsWith("/")) name=name.substring(0,name.length()-1);
        if(name.isEmpty()) return parent;
        return parent.isEmpty()?name:parent+"/"+name;
    }

    private static String readName(RandomAccessFile raf) throws IOException {
        ByteArrayOutputStream bytes=new ByteArrayOutputStream();
        while(true) {
            int a=raf.read(),b=raf.read();
            if(a<0 || b<0) throw new EOFException();
            if(a==0 && b==0) break;
            bytes.write(a); bytes.write(b);
            if(bytes.size()>8192) throw new IOException("EVB name too long");
        }
        return new String(bytes.toByteArray(),StandardCharsets.UTF_16LE);
    }

    private static long readU32(RandomAccessFile raf) throws IOException {
        int a=raf.read(),b=raf.read(),c=raf.read(),d=raf.read();
        if((a|b|c|d)<0) throw new EOFException();
        return (a | (long)b<<8 | (long)c<<16 | (long)d<<24) & 0xffffffffL;
    }

    private static long readU32(byte[] b,int at) {
        return (b[at]&255L) | (b[at+1]&255L)<<8 | (b[at+2]&255L)<<16 | (b[at+3]&255L)<<24;
    }

    void extract(Node node,File out) throws IOException {
        try(RandomAccessFile raf=new RandomAccessFile(file,"r"); FileOutputStream output=new FileOutputStream(out)) {
            if(node.originalSize==node.storedSize) {
                raf.seek(node.offset);
                copy(raf,output,node.originalSize);
                return;
            }
            raf.seek(node.offset);
            long chunkBlock=readU32(raf);
            readU32(raf);
            if(chunkBlock<8 || chunkBlock>node.storedSize || chunkBlock>16*1024*1024)
                throw new IOException("EVB chunk block invalid");
            long tableLength=chunkBlock-8;
            if(tableLength>16*1024*1024) throw new IOException("EVB chunk table too large");
            byte[] table=new byte[(int)tableLength];
            raf.readFully(table);
            List<Integer> chunkSizes=new ArrayList<>();
            for(int i=0;i+4<=table.length;i+=12) chunkSizes.add((int)readU32(table,i));
            long remaining=node.storedSize-chunkBlock;
            long written=0;
            int index=0;
            while(remaining>0) {
                if(index>=chunkSizes.size()) throw new IOException("EVB chunk table ended early");
                int chunkSize=chunkSizes.get(index++);
                int toRead=(int)Math.min(chunkSize,remaining);
                byte[] compressed=new byte[toRead];
                raf.readFully(compressed);
                remaining-=toRead;
                byte[] plain=Aplib.decompress(compressed);
                output.write(plain);
                written+=plain.length;
            }
            if(written!=node.originalSize) throw new IOException("EVB file size mismatch");
        }
    }

    private static void copy(RandomAccessFile raf,OutputStream out,long size) throws IOException {
        byte[] buffer=new byte[65536];
        long left=size;
        while(left>0) {
            int n=raf.read(buffer,0,(int)Math.min(buffer.length,left));
            if(n<0) throw new EOFException();
            out.write(buffer,0,n);
            left-=n;
        }
    }
}
