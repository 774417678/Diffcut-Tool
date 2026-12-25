#include <algorithm>
#include <cstdint>
#include <cstring>
#include <cmath>
#include <vector>
#include <immintrin.h>

namespace {
constexpr int scale = 1 << 22;
struct Kernel {
    int start;
    std::vector<int> weights;
};

// Match the fixed-point rounding of the existing two-pass Lanczos resize.
static std::vector<Kernel> lanczos(int input, int output) {
    std::vector<Kernel> kernels(output);
    const double ratio = double(input)/output;
    const double width = std::max(1.0,ratio);
    constexpr double pi = 3.14159265358979323846;
    for (int i=0; i<output; ++i) {
        double center = (i+0.5)*ratio;
        int start = std::max(0,int(center-3*width+0.5));
        int end = std::min(input,int(center+3*width+0.5));
        std::vector<double> values;
        double sum=0;
        for (int j=start; j<end; ++j) {
            double x = (j-center+0.5)*(1.0/width);
            double t = pi*x;
            double value = x==0 ? 1 : std::sin(t)/t * (std::sin(t/3)/(t/3));
            values.push_back(value);
            sum+=value;
        }
        kernels[i].start=start;
        for (double value: values) kernels[i].weights.push_back(int(std::round(value/sum*scale)));
    }
    return kernels;
}

static void filter_pixel(const unsigned char* src, int stride, const Kernel& kernel, unsigned char* dst) {
    int sums[4]={scale/2,scale/2,scale/2,scale/2};
    int index=kernel.start;
    for (int weight:kernel.weights) {
        const auto* pixel=src+index++*stride;
        for (int c=0; c<4; ++c) sums[c]+=pixel[c]*weight;
    }
    for (int c=0; c<4; ++c) dst[c]=std::clamp(sums[c]>>22,0,255);
}

// Each pair of weights is broadcast across two RGBA pixels. Keep the same
// fixed-point coefficients, rounding and clipping as the scalar fallback.
__attribute__((target("avx2")))
static void horizontal_avx2(const unsigned char* row, const Kernel& kernel, unsigned char* dst) {
    const auto* src=row+4*kernel.start;
    auto sum=_mm256_setzero_si256();
    size_t i=0;
    for (; i+2<=kernel.weights.size(); i+=2) {
        const auto pair=_mm_loadl_epi64(reinterpret_cast<const __m128i*>(src+4*i));
        const auto weights=_mm256_set_m128i(_mm_set1_epi32(kernel.weights[i+1]),
                                            _mm_set1_epi32(kernel.weights[i]));
        sum=_mm256_add_epi32(sum,_mm256_mullo_epi32(_mm256_cvtepu8_epi32(pair),weights));
    }
    auto total=_mm_add_epi32(_mm256_castsi256_si128(sum),_mm256_extracti128_si256(sum,1));
    if (i<kernel.weights.size()) {
        int pixel;
        std::memcpy(&pixel,src+4*i,4);
        const auto rgba=_mm_cvtepu8_epi32(_mm_cvtsi32_si128(pixel));
        total=_mm_add_epi32(total,_mm_mullo_epi32(rgba,_mm_set1_epi32(kernel.weights[i])));
    }
    total=_mm_srai_epi32(_mm_add_epi32(total,_mm_set1_epi32(scale/2)),22);
    const auto words=_mm_packs_epi32(total,total);
    int pixel=_mm_cvtsi128_si32(_mm_packus_epi16(words,words));
    std::memcpy(dst,&pixel,4);
}

struct ResizeCache {
    int width=0, height=0;
    std::vector<Kernel> horizontal, vertical;
    std::vector<unsigned char> line, reduced;
    void prepare(int w,int h) {
        if (width!=w) {
            line.resize(4*w);
            horizontal=lanczos(w,9);
            width=w;
        }
        if (height!=h) {
            reduced.resize(36*h);
            vertical=lanczos(h,8);
            height=h;
        }
    }
};
}

extern "C" __declspec(dllexport) int features_v1(const unsigned char* pixels, int w, int h,
    uint64_t* hash, unsigned char* samples, int capacity) {
    if (w<=9 || h<=8 || w>65536 || h>65536 || int64_t(w)*h>(1<<24)) return 0;
    int dx=std::max(1,w/48), dy=std::max(1,h/48);
    if (capacity!=4*((w+dx-1)/dx)*((h+dy-1)/dy)) return 0;
    try {
        static thread_local ResizeCache cache;
        cache.prepare(w,h);
        auto& line=cache.line;
        auto& reduced=cache.reduced;
        static const bool avx2=__builtin_cpu_supports("avx2");
        for (int y=0; y<h; ++y) {
            const auto* row=pixels+y*w*4;
            if (y%dy==0) for (int x=0; x<w; x+=dx) {
                std::memcpy(samples,row+4*x,4);
                samples+=4;
            }
            for (int x=0; x<w*4; x+=4) {
                const int alpha=row[x+3];
                for (int c=0; c<3; ++c) {
                    int t=row[x+c]*alpha+128;
                    line[x+c]=(t+(t>>8))>>8;
                }
                line[x+3]=alpha;
            }
            for (int x=0; x<9; ++x) {
                auto* dst=reduced.data()+36*y+4*x;
                if (avx2) horizontal_avx2(line.data(),cache.horizontal[x],dst);
                else filter_pixel(line.data(),4,cache.horizontal[x],dst);
            }
        }
        uint64_t bits=0;
        for (int y=0; y<8; ++y) {
            int previous=0;
            for (int x=0; x<9; ++x) {
                unsigned char pixel[4];
                filter_pixel(reduced.data()+4*x,36,cache.vertical[y],pixel);
                const int alpha=pixel[3];
                for (int c=0; c<3; ++c) {
                    int value=alpha ? std::min(255,255*pixel[c]/alpha) : 0;
                    pixel[c]=(value*alpha + 127*(255-alpha) + 127)/255;
                }
                int gray=(19595*pixel[0]+38470*pixel[1]+7471*pixel[2]+32768)>>16;
                if (x) bits=(bits<<1)|(gray>previous);
                previous=gray;
            }
        }
        *hash=bits;
        return 1;
    } catch (...) { return 0; }
}
#ifdef DCTOOL_DEFLATE
#include <libdeflate.h>
#include <cstdlib>
#include <memory>

// Decode only the body. The caller validates header fields and both RGBA digests.
extern "C" __declspec(dllexport) int restore_v1(
    const unsigned char* base, int w, int h, const unsigned char* input, int bytes,
    int mode, int length, unsigned char* out, int capacity) {
    if (w<1 || h<1 || w>65536 || h>65536 || int64_t(w)*h>(1<<24) ||
        capacity!=w*h*4 || bytes<=0 || length<=0 || length>(64<<20)+262148) return 0;
    if (mode==0 ? length!=capacity : (mode!=1 || length<=4)) return 0;
    std::unique_ptr<unsigned char[]> tiles;
    if (mode==1) {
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

extern "C" __declspec(dllexport) int compress_body_v1(
    const unsigned char* body, int length, int level, unsigned char* out, int capacity) {
    if (length <= 0 || capacity <= 0 || level < 1 || level > 9) return 0;
    auto compressor = libdeflate_alloc_compressor(level);
    if (!compressor) return 0;
    size_t used = libdeflate_zlib_compress(compressor, body, length, out, capacity);
    libdeflate_free_compressor(compressor);
    return static_cast<int>(used);
}

static int paeth(int left, int up, int corner) {
    int a = std::abs(up-corner), b = std::abs(left-corner);
    int c = std::abs(left+up-2*corner);
    if (a <= b && a <= c) return left;
    return b <= c ? up : corner;
}

namespace {
// Keep ordinary scanline buffers per worker. Large outliers expire after decode.
struct Scratch {
    std::unique_ptr<unsigned char[]> storage;
    int capacity=0;
    unsigned char* acquire(int bytes, int limit, std::unique_ptr<unsigned char[]>& temporary) {
        if (bytes>limit) {
            temporary.reset(new(std::nothrow) unsigned char[bytes]);
            return temporary.get();
        }
        if (bytes>capacity) {
            storage.reset(new(std::nothrow) unsigned char[bytes]);
            capacity=storage ? bytes : 0;
        }
        return storage.get();
    }
};

static __m128i rgba16(const unsigned char* p) {
    int pixel;
    std::memcpy(&pixel,p,4);
    return _mm_unpacklo_epi8(_mm_cvtsi32_si128(pixel),_mm_setzero_si128());
}

// Paeth chooses the high endpoint below the first third, the low endpoint
// above the last third, and the corner in between. Ties prefer endpoints.
static __m128i predict(__m128i left, __m128i up, __m128i corner) {
    const auto lo=_mm_min_epi16(left,up);
    const auto hi=_mm_max_epi16(left,up);
    const auto boundary=_mm_sub_epi16(_mm_add_epi16(corner,_mm_slli_epi16(corner,1)),
                                      _mm_add_epi16(left,up));
    const auto above=_mm_cmpgt_epi16(boundary,lo);
    const auto below=_mm_cmpgt_epi16(hi,boundary);
    const auto middle=_mm_and_si128(above,below);
    return _mm_or_si128(_mm_and_si128(middle,corner),
                         _mm_or_si128(_mm_andnot_si128(above,hi),_mm_andnot_si128(below,lo)));
}

static void unfilterSub(const unsigned char* src, unsigned char* row, int length) {
    auto carry=_mm_setzero_si128();
    int i=0;
    for (; i+16<=length; i+=16) {
        auto values=_mm_loadu_si128(reinterpret_cast<const __m128i*>(src+i));
        values=_mm_add_epi8(values,_mm_slli_si128(values,4));
        values=_mm_add_epi8(values,_mm_slli_si128(values,8));
        values=_mm_add_epi8(values,carry);
        _mm_storeu_si128(reinterpret_cast<__m128i*>(row+i),values);
        carry=_mm_shuffle_epi32(values,0xff);
    }
    for (; i<length; ++i) row[i]=src[i]+(i>=4 ? row[i-4] : 0);
}

template<bool usePaeth>
static void unfilterPredict(const unsigned char* src, unsigned char* row, const unsigned char* prev, int length) {
    auto left=_mm_setzero_si128(), corner=left;
    for (int i=0; i<length; i+=4) {
        const auto up=prev ? rgba16(prev+i) : _mm_setzero_si128();
        const auto prediction=usePaeth ? predict(left,up,corner) : _mm_srli_epi16(_mm_add_epi16(left,up),1);
        left=_mm_add_epi8(prediction,rgba16(src+i));
        int pixel=_mm_cvtsi128_si32(_mm_packus_epi16(left,left));
        std::memcpy(row+i,&pixel,4);
        corner=up;
    }
}
}

// Pillow has already checked the PNG header and metadata. Only handle
// non-interlaced 8-bit RGBA and palette images here.
extern "C" __declspec(dllexport) int decode_rgba_v1(
    const unsigned char* png, int length, int w, int h, unsigned char* out, int capacity) {
    if (length < 45 || w < 1 || h < 1 || w > 65536 || h > 65536 ||
        int64_t(w)*h > (1<<24) || capacity != w*h*4 ||
        png[24]!=8 || (png[25]!=6 && png[25]!=3) || png[26] || png[27] || png[28]) return 0;
    const bool indexed = png[25]==3;
    const int channels = indexed ? 1 : 4;
    const int stride = w*channels;
    const int filtered_size = (stride+1)*h;
    unsigned char palette[256][4];
    int colors = 0;
    static thread_local Scratch idat, scanlines;
    std::unique_ptr<unsigned char[]> largeIdat, largeRows;
    auto* compressed=idat.acquire(length,2<<20,largeIdat);
    auto* filtered=scanlines.acquire(filtered_size,8<<20,largeRows);
    if (!compressed || !filtered) return 0;
    int used = 0, pos = 33;
    bool ended = false;
    while (length-pos >= 12) {
        const auto* chunk = png+pos;
        uint32_t size = (uint32_t(chunk[0])<<24) | (chunk[1]<<16) | (chunk[2]<<8) | chunk[3];
        if (size > uint32_t(length-pos-12)) return 0;
        if (indexed && !std::memcmp(chunk+4,"PLTE",4)) {
            if (colors || used || !size || size>768 || size%3) return 0;
            colors = size/3;
            for (int i=0; i<colors; ++i) {
                std::memcpy(palette[i],chunk+8+3*i,3);
                palette[i][3]=255;
            }
        } else if (indexed && !std::memcmp(chunk+4,"tRNS",4)) {
            if (used || !colors || size>uint32_t(colors)) return 0;
            for (uint32_t i=0; i<size; ++i) palette[i][3]=chunk[8+i];
        } else if (!std::memcmp(chunk+4,"IDAT",4)) {
            std::memcpy(compressed+used,chunk+8,size);
            used += size;
        } else if (!std::memcmp(chunk+4,"IEND",4)) {
            ended = size == 0;
            break;
        } else if (!std::memcmp(chunk+4,"acTL",4)) return 0;
        pos += size+12;
    }
    if (!ended || !used || (indexed && !colors)) return 0;
    auto decoder = libdeflate_alloc_decompressor();
    if (!decoder) return 0;
    auto result = libdeflate_zlib_decompress(decoder, compressed, used,
                                            filtered, filtered_size, nullptr);
    libdeflate_free_decompressor(decoder);
    if (result != LIBDEFLATE_SUCCESS) return 0;
    for (int y=0; y<h; ++y) {
        auto* src = filtered+y*(stride+1)+1;
        auto* row = out+y*stride;
        const int filter = src[-1];
        if (filter > 4) return 0;
        if (indexed) {
            for (int x=0; x<w; ++x) {
                int left = x ? src[x-1] : 0;
                int up = y ? src[x-stride-1] : 0;
                int corner = y && x ? src[x-stride-2] : 0;
                switch (filter) {
                    case 1: src[x]+=left; break;
                    case 2: src[x]+=up; break;
                    case 3: src[x]+=(left+up)/2; break;
                    case 4: src[x]+=paeth(left,up,corner); break;
                }
                if (src[x]>=colors) return 0;
                std::memcpy(out+4*(y*w+x),palette[src[x]],4);
            }
            continue;
        }
        if (filter == 0 || (filter == 2 && !y)) {
            std::memcpy(row,src,stride);
        } else if (filter == 2 && y) {
            for (int i=0; i<stride; ++i) row[i] = src[i]+row[i-stride];
        } else if (filter == 1 || (filter == 4 && !y)) {
            unfilterSub(src,row,stride);
        } else if (filter == 3) {
            unfilterPredict<false>(src,row,y ? row-stride : nullptr,stride);
        } else {
            unfilterPredict<true>(src,row,row-stride,stride);
        }
    }
    return 1;
}

extern "C" __declspec(dllexport) int decode_features_v1(
    const unsigned char* png, int length, int w, int h, unsigned char* out, int capacity,
    uint64_t* hash, unsigned char* samples, int sampleBytes) {
    if (!decode_rgba_v1(png,length,w,h,out,capacity)) return 0;
    return features_v1(out,w,h,hash,samples,sampleBytes) ? 2 : 1;
}
#endif

// The caller provides w*h*4 bytes of scratch space. A sparse body can
// exceed that size on clipped edges, so reserve the index overhead too.
extern "C" __declspec(dllexport) int diff_body_v1(
    const unsigned char* base, const unsigned char* target, int w, int h,
    unsigned char* output, int capacity) {
    if (w <= 0 || h <= 0 || w > 65536 || h > 65536 || int64_t(w)*h > (1<<24)) return -1;
    const int columns = (w+31)/32;
    const int tiles = columns*((h+31)/32);
    const int bytes = w*h*4;
    if (capacity < bytes+4*(tiles+1)) return -1;
    int count = 0, offset = 4;
    for (int y = 0; y < h; y += 32) {
        const int rows = std::min(32, h-y);
        for (int x = 0; x < w; x += 32) {
            const int span = std::min(32, w-x)*4;
            const int start = (y*w+x)*4;
            int row = 0;
            for (; row < rows; ++row) {
                const int pos = start+row*w*4;
                if (std::memcmp(base+pos, target+pos, span)) break;
            }
            if (row == rows) continue;
            if (++count*3 >= tiles) {
                for (int i = 0; i < bytes; ++i) output[i] = base[i]^target[i];
                return 0;
            }
            const int index = (y/32)*columns+x/32;
            std::memcpy(output+offset, &index, 4);
            offset += 4;
            for (int r = 0; r < rows; ++r) {
                const int pos = start+r*w*4;
                for (int i = 0; i < span; ++i) output[offset+i] = base[pos+i]^target[pos+i];
                offset += span;
            }
        }
    }
    std::memcpy(output, &count, 4);
    return offset;
}
