#include <libdeflate.h>
#include <algorithm>
#include <memory>
#include <cstring>
#include <cstdint>
extern "C" int restore_v1(
    const unsigned char* base, int w, int h, const unsigned char* input, int bytes,
    int mode, int length, unsigned char* out, int capacity) {
    if (w<1 || h<1 || w>65536 || h>65536 || int64_t(w)*h>(1<<24) ||
        capacity!=w*h*4 || bytes<=0 || length<=0 || length>(66<<20)) return 0;
    const int masks=(w*h+7)/8;
    if (mode==3) {
        if (length<=masks || length>capacity+masks || (length-masks)%4) return 0;
    } else if (mode==0 ? length!=capacity : (mode!=1 || length<=4 || length>capacity+4+4*((w+31)/32)*((h+31)/32))) return 0;
    std::unique_ptr<unsigned char[]> tiles;
    if (mode!=0) {
        tiles.reset(new(std::nothrow) unsigned char[length]);
        if (!tiles) return 0;
    }
    auto decoder=libdeflate_alloc_decompressor();
    if (!decoder) return 0;
    size_t consumed=0;
    auto result=libdeflate_zlib_decompress_ex(decoder,input,bytes,mode ? tiles.get() : out,
                                              length,&consumed,nullptr);
    libdeflate_free_decompressor(decoder);
    if (result!=LIBDEFLATE_SUCCESS || consumed!=size_t(bytes)) return 0;
    if (mode==0) {
        for (int i=0; i<capacity; ++i) out[i]^=base[i];
        return 1;
    }
    if (mode==3) {
        const int count=(length-masks)/4;
        const auto planes=tiles.get()+masks;
        std::memcpy(out,base,capacity);
        int k=0;
        for(int i=0;i<masks;++i) {
            for(unsigned bits=tiles[i];bits;bits&=bits-1) {
                const int pos=i*8+__builtin_ctz(bits);
                if (pos>=w*h || k>=count) return 0;
                auto dst=out+4*pos;
                dst[0]=planes[k];dst[1]=planes[k+count];
                dst[2]=planes[k+count*2];dst[3]=planes[k+count*3];
                ++k;
            }
        }
        return k==count;
    }
    const int columns=(w+31)/32, total=columns*((h+31)/32);
    int count;
    std::memcpy(&count,tiles.get(),4);
    if (count<1 || count>total) return 0;
    std::memcpy(out,base,capacity);
    int offset=4, previous=-1;
    for (int i=0; i<count; ++i) {
        if (length-offset<4) return 0;
        int index;
        std::memcpy(&index,tiles.get()+offset,4);
        if (index<=previous || index>=total) return 0;
        previous=index;
        offset+=4;
        int x=(index%columns)*32, y=(index/columns)*32;
        int span=std::min(32,w-x)*4, rows=std::min(32,h-y);
        if (length-offset<span*rows) return 0;
        unsigned char changed=0;
        for (int r=0; r<rows; ++r) {
            auto* row=out+((y+r)*w+x)*4;
            for (int j=0; j<span; ++j) {
                changed|=tiles[offset+j];
                row[j]^=tiles[offset+j];
            }
            offset+=span;
        }
        if (!changed) return 0;
    }
    return offset==length;
}
