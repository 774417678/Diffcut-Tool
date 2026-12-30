#include <libdeflate.h>
// DCG1: original GST2 header, zlib stream containing exact GPU blocks.
static Variant gpu_texture(const Bytes &b){
    if(b.size()<64)return ERR_FILE_CORRUPT;
    U p=b.ptr()+4;
    if(memcmp(p,"GST2",4)||num<uint32_t>(p+4)!=1||num<uint32_t>(p+36)!=0)return ERR_FILE_CORRUPT;
    unsigned w=num<uint16_t>(p+40),h=num<uint16_t>(p+42),m=num<uint32_t>(p+44),fmt=num<uint32_t>(p+48);
    unsigned ow=num<uint32_t>(p+8),oh=num<uint32_t>(p+12);
    if(!w||!h||!ow||!oh||std::max({ow,oh,w,h})>16384||fmt<17||fmt>24||m>14)return ERR_FILE_CORRUPT;
    uint64_t bytes=0;
    unsigned levels=0;
    for(unsigned x=w,y=h;;x=std::max(1u,x>>1),y=std::max(1u,y>>1)){
        bytes+=uint64_t((x+3)/4)*((y+3)/4)*((fmt==17||fmt==20)?8:16);
        if(!m||(x==1&&y==1))break;
        ++levels;
    }
    if(levels!=m||bytes>(64u<<20))return ERR_FILE_CORRUPT;
    Bytes raw;if(raw.resize(bytes)!=OK)return ERR_OUT_OF_MEMORY;
    auto dec=libdeflate_alloc_decompressor();
    if(!dec)return ERR_OUT_OF_MEMORY;
    size_t consumed=0;
    auto rc=libdeflate_zlib_decompress_ex(dec,p+52,b.size()-56,raw.ptrw(),bytes,&consumed,nullptr);
    libdeflate_free_decompressor(dec);
    if(rc!=LIBDEFLATE_SUCCESS||consumed!=size_t(b.size()-56))return ERR_FILE_CORRUPT;
    // Preserve concrete CompressedTexture2D class, mipmaps and size override.
    auto tmp=FileAccess::create_temp(FileAccess::WRITE_READ,"dctgpu","ctex",false);
    if(tmp.is_null())return ERR_CANT_CREATE;
    tmp->store_buffer(p,52);
    if(!tmp->store_buffer(raw))return ERR_CANT_CREATE;
    tmp->flush();
    auto tex=ResourceLoader::get_singleton()->load(tmp->get_path_absolute(),"CompressedTexture2D",ResourceLoader::CACHE_MODE_IGNORE);
    if(tex.is_null()||!tex->is_class("CompressedTexture2D"))return ERR_FILE_CORRUPT;
    return tex;
}
