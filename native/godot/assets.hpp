// Opaque DCTool replacement resources are validated before resource creation.
extern "C" int restore_v1(U,int,int,U,int,int,int,uint8_t*,int);
static Variant diffcut(const Bytes &b){
    if(b.size()<111)return ERR_FILE_CORRUPT;
    int n=num<uint16_t>(b.ptr()+4);
    if(n<1||n>1024||b.size()<114+n)return ERR_FILE_CORRUPT;
    auto name=String::utf8((const char*)b.ptr()+6,n);
    if(!name.begins_with(".godot/imported/")||!name.ends_with(".ctex")||name.contains("..")||name.contains(":")||name.contains("\\"))return ERR_FILE_CORRUPT;
    U p=b.ptr()+6+n;
    if(memcmp(p,"CGTDELTA",8)||p[8]!=1||num<uint16_t>(p+10)!=32)return ERR_FILE_CORRUPT;
    int w=num<int32_t>(p+12),h=num<int32_t>(p+16),mode=p[9];
    auto body=num<uint64_t>(p+28),size=num<uint64_t>(p+36);
    if(w<=0||h<=0||int64_t(w)*h>(1<<24)||num<uint64_t>(p+20)!=uint64_t(w)*h*4||size!=uint64_t(b.size()-n-114)||body>(66<<20))return ERR_FILE_CORRUPT;
    Bytes tex=read_file(String("res://")+name,80<<20);
    if(tex.size()<72||memcmp(tex.ptr(),"GST2",4)||num<uint32_t>(tex.ptr()+52)!=tex.size()-56)return ERR_FILE_CORRUPT;
    Ref<Image> im;im.instantiate();
    if(im->load_webp_from_buffer(tex.slice(56))!=OK||im->get_width()!=w||im->get_height()!=h)return ERR_FILE_CORRUPT;
    im->convert(Image::FORMAT_RGBA8);
    Bytes base=im->get_data();
    if(base.size()!=w*h*4)return ERR_FILE_CORRUPT;
    if(mode!=2){
        Bytes out;out.resize(w*h*4);
        if(!restore_v1(base.ptr(),w,h,p+108,int(size),mode,int(body),out.ptrw(),w*h*4))return ERR_FILE_CORRUPT;
        im=Image::create_from_data(w,h,false,Image::FORMAT_RGBA8,out);
    }else if(size||body)return ERR_FILE_CORRUPT;
    return ImageTexture::create_from_image(im);
}
static Variant opus_clip(const Bytes &b){
    if(b.size()<19)return ERR_FILE_CORRUPT;
    U p=b.ptr();
    int ch=num<int32_t>(p+4),n=num<int32_t>(p+8),skip=num<int32_t>(p+12);
    if((ch!=1&&ch!=2)||n<=0||n>48000*120||skip<0||skip>5760)return ERR_FILE_CORRUPT;
    int error=0;
    auto dec=opus_decoder_create(48000,ch,&error);
    if(!dec)return ERR_FILE_CORRUPT;
    Bytes pcm;pcm.resize(n*ch*2);
    auto dst=pcm.ptrw();
    int off=16,pos=-skip,frames=0;
    opus_int16 tmp[1920];
    while(off+2<=b.size()&&pos<n){
        int len=num<uint16_t>(p+off);off+=2;
        if(!len||len>1275||off+len>b.size())break;
        int k=opus_decode(dec,p+off,len,tmp,960,0);
        if(k!=960)break;
        off+=len;
        int a=std::max(0,-pos),z=std::min(k,n-pos);
        if(z>a){
            memcpy(dst+frames*ch*2,tmp+a*ch,(z-a)*ch*2);
            frames+=z-a;
        }
        pos+=k;
    }
    opus_decoder_destroy(dec);
    if(frames!=n||off!=b.size())return ERR_FILE_CORRUPT;
    Ref<AudioStreamWAV> audio;audio.instantiate();
    audio->set_format(AudioStreamWAV::FORMAT_16_BITS);audio->set_mix_rate(48000);audio->set_stereo(ch==2);audio->set_data(pcm);
    return audio;
}
