#include <jni.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <memory>
#include <new>

namespace {
using Byte = uint8_t;
int checkedSize(JNIEnv* env, jbyteArray a, int w, int h) {
    if (!a || w < 1 || h < 1 || w > 65536 || h > 65536 || 4LL*w*h > (16<<20)) return 0;
    return env->GetArrayLength(a)==4*w*h ? 4*w*h : 0;
}
// Critical regions contain only bounded memory operations, never compression or allocation.
struct Pixels {
    JNIEnv* env;
    jbyteArray array;
    Byte* data;
    jint release;
    Pixels(JNIEnv* e, jbyteArray a, jint mode=JNI_ABORT):env(e),array(a),
        data(static_cast<Byte*>(e->GetPrimitiveArrayCritical(a,nullptr))),release(mode) {}
    ~Pixels() { if (data) env->ReleasePrimitiveArrayCritical(array,data,release); }
};
void put32(Byte* dst, int value) { std::memcpy(dst,&value,4); } // All Android ABIs are little endian.
int get32(const Byte* src) { int n; std::memcpy(&n,src,4); return n; }
}

extern "C" JNIEXPORT jlong JNICALL
Java_io_diffcut_mobile_DeltaCodec_luma(JNIEnv* env,jclass,jbyteArray image,jint w,jint h) {
    if (!checkedSize(env,image,w,h)) return 0;
    Pixels src(env,image);
    if (!src.data) return 0;
    uint64_t bits=0;
    for (int y=0;y<8;++y) {
        int last=0, top=y*h/8, bottom=std::max(top+1,(y+1)*h/8);
        for (int x=0;x<9;++x) {
            int left=x*w/9, right=std::max(left+1,(x+1)*w/9);
            uint64_t sum=0;
            for (int j=top;j<bottom;++j) {
                const auto* p=src.data+4*(j*w+left);
                for (int i=left;i<right;++i,p+=4) {
                    int l=(77*p[0]+150*p[1]+29*p[2])>>8;
                    sum+=p[3]*l+(255-p[3])*127;
                }
            }
            int value=int(sum/(255LL*(right-left)*(bottom-top)));
            if (x) bits=(bits<<1)|(value>last);
            last=value;
        }
    }
    return static_cast<jlong>(bits);
}

// Write changed tiles directly, without allocating and scanning a full XOR frame first.
// Result is a tile body, or a full XOR when the tile representation crosses the cutoff.
extern "C" JNIEXPORT jbyteArray JNICALL
Java_io_diffcut_mobile_DeltaCodec_difference(JNIEnv* env,jclass,jbyteArray base,jbyteArray target,
        jint w,jint h,jintArray mode) {
    int len=checkedSize(env,base,w,h);
    if (!len || checkedSize(env,target,w,h)!=len || !mode || env->GetArrayLength(mode)!=1) return nullptr;
    int cols=(w+31)/32, tiles=cols*((h+31)/32);
    std::unique_ptr<Byte[]> buf(new(std::nothrow) Byte[len+4+4*tiles]);
    if (!buf) return nullptr;
    int pos=4,count=0;
    jint kind=1;
    {
        Pixels a(env,base); if (!a.data) return nullptr;
        Pixels b(env,target); if (!b.data) return nullptr;
        for (int id=0;id<tiles;++id) {
            int x=id%cols*32,y=id/cols*32,end=std::min(h,y+32),row=4*std::min(32,w-x);
            int j=y;
            for (;j<end;++j) {
                int offset=4*(j*w+x);
                if (std::memcmp(a.data+offset,b.data+offset,row)) break;
            }
            if (j==end) continue;
            if ((count+1)*3>=tiles) {
                kind=0; pos=len;
                for (int i=0;i<len;++i) buf[i]=a.data[i]^b.data[i];
                break;
            }
            put32(buf.get()+pos,id); pos+=4; ++count;
            for (j=y;j<end;++j) {
                int offset=4*(j*w+x);
                for (int i=0;i<row;++i) buf[pos+i]=a.data[offset+i]^b.data[offset+i];
                pos+=row;
            }
        }
    }
    if (kind==1) {
        put32(buf.get(),count);
        if (!count) { kind=2; pos=0; }
    }
    env->SetIntArrayRegion(mode,0,1,&kind);
    jbyteArray result=env->NewByteArray(pos);
    if (result && pos) env->SetByteArrayRegion(result,0,pos,reinterpret_cast<const jbyte*>(buf.get()));
    return result;
}

// The Java layer validates the header, zlib stream, base and final SHA-256.
extern "C" JNIEXPORT jboolean JNICALL
Java_io_diffcut_mobile_DeltaCodec_applyXor(JNIEnv* env,jclass,jbyteArray output,jbyteArray raw,
        jint w,jint h,jint mode,jint size) {
    int len=checkedSize(env,output,w,h);
    if (!len || !raw || size<0 || size>=env->GetArrayLength(raw)) return false;
    Pixels out(env,output,0); if (!out.data) return false;
    Pixels body(env,raw); if (!body.data) return false;
    if (mode==0 && size==len) {
        for (int i=0;i<len;++i) out.data[i]^=body.data[i];
        return true;
    }
    if (mode!=1 || size<=4) return false;
    int cols=(w+31)/32, tiles=cols*((h+31)/32), n=get32(body.data), pos=4,last=-1;
    if (n<1 || n>tiles) return false;
    for (int t=0;t<n;++t) {
        if (size-pos<4) return false;
        int id=get32(body.data+pos); pos+=4;
        if (id<=last || id>=tiles) return false;
        last=id;
        int x=id%cols*32,y=id/cols*32,end=std::min(h,y+32),row=4*std::min(32,w-x);
        if (size-pos<row*(end-y)) return false;
        int changed=0;
        for (;y<end;++y) {
            int offset=4*(y*w+x);
            for (int i=0;i<row;++i) {
                Byte v=body.data[pos+i]; changed|=v; out.data[offset+i]^=v;
            }
            pos+=row;
        }
        if (!changed) return false;
    }
    return pos==size;
}
extern "C" JNIEXPORT jint JNICALL Java_io_diffcut_mobile_DeltaCodec_nativeVersion(JNIEnv*,jclass) { return 1; }
