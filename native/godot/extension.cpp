// DCTool Godot 4 runtime, Windows x64. Only handles tagged replacements.
#include <godot_cpp/godot.hpp>
#include <godot_cpp/classes/resource_format_loader.hpp>
#include <godot_cpp/classes/resource_loader.hpp>
#include <godot_cpp/classes/video_stream.hpp>
#include <godot_cpp/classes/video_stream_playback.hpp>
#include <godot_cpp/classes/image_texture.hpp>
#include <godot_cpp/classes/image.hpp>
#include <godot_cpp/classes/audio_stream_wav.hpp>
#include <godot_cpp/classes/audio_stream_ogg_vorbis.hpp>
#include <godot_cpp/classes/audio_stream_playback.hpp>
#include <godot_cpp/classes/audio_server.hpp>
#include <godot_cpp/classes/file_access.hpp>
#include <godot_cpp/variant/utility_functions.hpp>
#include <dav1d/dav1d.h>
#include <opus.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>
using namespace godot;
using Bytes=PackedByteArray;
using U=const uint8_t *;
template<typename T> static T num(U p){T t;memcpy(&t,p,sizeof(t));return t;}
static Bytes read_file(const String &path,int limit){
    auto f=FileAccess::open(path,FileAccess::READ);
    if(f.is_null()||f->get_length()>uint64_t(limit))return {};
    return f->get_buffer(f->get_length());
}
static bool ivf(const Bytes &b){
    if(b.size()<44)return false;
    U p=b.ptr(); int w=num<uint16_t>(p+12),h=num<uint16_t>(p+14);
    auto fps=num<uint32_t>(p+16),n=num<uint32_t>(p+24);
    return !memcmp(p,"DKIF\0\0\x20\0AV01",12)&&w&&h&&w<=4096&&h<=2160&&fps>=1&&fps<=120&&num<uint32_t>(p+20)==1&&n>=1&&n<=60000;
}
static inline uint8_t sat(int n){return uint8_t(std::clamp((n+128)>>8,0,255));}
class DctAV1Playback: public VideoStreamPlayback{
    GDCLASS(DctAV1Playback,VideoStreamPlayback)
    Dav1dContext *ctx=nullptr;
    Dav1dData packet{};
    Bytes data,pixels;
    Ref<ImageTexture> texture;
    int width=0,height=0,count=0,rate=1,frame=-1,packet_no=0,offset=32;
    // The optional trailer carries the original Vorbis packets, never a file path.
    Ref<AudioStreamPlayback> sound;
    int hz=0, sent=0;
    PackedFloat32Array pending;
    void sync_audio(double t){
        if(sound.is_null())return;
        pending.clear();
        sent=int(t*hz);
        sound->start(t);
    }
    void pump_audio(){
        if(sound.is_null())return;
        int goal=int(std::min(_get_length(),pos+0.12)*hz);
        if(sent+hz/4<int(pos*hz))sync_audio(pos);
        while(sent<goal){
            if(pending.is_empty()){
                auto samples=sound->mix_audio(1.0f,std::min(2048,goal-sent));
                if(samples.is_empty())break;
                pending.resize(samples.size()*2);
                float *buf=pending.ptrw();
                for(int i=0;i<samples.size();++i){
                    buf[2*i]=samples[i].x;buf[2*i+1]=samples[i].y;
                }
            }
            int frames=int(pending.size()/2);
            int wrote=mix_audio(frames,pending,0);
            if(wrote<=0)break;
            sent+=wrote;
            if(wrote<frames){pending=pending.slice(2*wrote);break;}
            pending.clear();
        }
    }
    double pos=0;
    bool playing=false,paused=false;
    void reset(){
        dav1d_data_unref(&packet);
        if(ctx)dav1d_close(&ctx);
        offset=32;packet_no=0;frame=-1;pos=0;
    }
    bool open(){
        reset();
        Dav1dSettings s;dav1d_default_settings(&s);
        s.n_threads=2;s.max_frame_delay=1;s.frame_size_limit=4096*2160;s.apply_grain=0;
        return dav1d_open(&ctx,&s)==0;
    }
    bool next(Dav1dPicture &pic){
        while(true){
            int r=dav1d_get_picture(ctx,&pic);
            if(!r)return true;
            if(r!=DAV1D_ERR(EAGAIN))return false;
            if(!packet.sz){
                if(offset+12>data.size()||packet_no>=count)return false;
                U p=data.ptr()+offset;
                uint32_t len=num<uint32_t>(p);
                if(!len||len>16777216||len>data.size()-offset-12||num<uint64_t>(p+4)!=uint64_t(packet_no))return false;
                auto dst=dav1d_data_create(&packet,len);if(!dst)return false;
                memcpy(dst,p+12,len);offset+=len+12;packet_no++;
            }
            r=dav1d_send_data(ctx,&packet);
            if(r<0&&r!=DAV1D_ERR(EAGAIN))return false;
        }
    }
    bool present(int want){
        while(frame<want){
            Dav1dPicture p{};
            if(!next(p))return false;
            if(p.p.w!=width||p.p.h!=height||p.p.bpc!=8||p.p.layout!=DAV1D_PIXEL_LAYOUT_I420){
                dav1d_picture_unref(&p);return false;
            }
            if(++frame==want){
                auto d=pixels.ptrw();
                for(int y=0;y<height;++y){
                    U a=(U)p.data[0]+p.stride[0]*y;
                    U u=(U)p.data[1]+p.stride[1]*(y/2);
                    U v=(U)p.data[2]+p.stride[1]*(y/2);
                    for(int x=0;x<width;++x){
                        int l=298*(a[x]-16),b=u[x/2]-128,r=v[x/2]-128;
                        *d++=sat(l+409*r);*d++=sat(l-100*b-208*r);*d++=sat(l+516*b);*d++=255;
                    }
                }
                texture->update(Image::create_from_data(width,height,false,Image::FORMAT_RGBA8,pixels));
            }
            dav1d_picture_unref(&p);
        }
        return true;
    }
    void fail(){playing=false;UtilityFunctions::push_error("DCT AV1 decode failed at frame ",frame+1);}
protected:
    static void _bind_methods(){}
public:
    ~DctAV1Playback(){reset();}
    bool configure(const Bytes &bytes){
        if(!memcmp(bytes.ptr()+28,"DCA1",4)){
            auto size=num<uint32_t>(bytes.ptr()+bytes.size()-4);
            if(size<32||size>bytes.size()-48)return false;
            auto stream=AudioStreamOggVorbis::load_from_buffer(bytes.slice(bytes.size()-4-size,bytes.size()-4));
            if(stream.is_null())return false;
            stream->set_loop(false);
            sound=stream->instantiate_playback();
            hz=int(AudioServer::get_singleton()->get_mix_rate());
            if(sound.is_null()||hz<=0||hz>384000)return false;
        }
        data=bytes; U p=data.ptr();width=num<uint16_t>(p+12);height=num<uint16_t>(p+14);
        rate=num<uint32_t>(p+16);count=num<uint32_t>(p+24);
        pixels.resize(int64_t(width)*height*4);pixels.fill(0);
        texture=ImageTexture::create_from_image(Image::create_from_data(width,height,false,Image::FORMAT_RGBA8,pixels));
        return true;
    }
    void _stop() override{playing=false;paused=false;reset();if(sound.is_valid())sound->stop();}
    void _play() override{paused=false;playing=true;if(!open()||!present(0))fail();else sync_audio(0);}
    bool _is_playing() const override{return playing;}
    void _set_paused(bool v) override{paused=v;}
    bool _is_paused() const override{return paused;}
    double _get_length() const override{return double(count)/rate;}
    double _get_playback_position() const override{return pos;}
    void _seek(double t) override{
        if(!std::isfinite(t))return;
        t=std::clamp(t,0.,_get_length());
        int target=std::min(count-1,int(t*rate));
        if((!ctx||target<frame)&&!open()){fail();return;}
        pos=t;if(!present(target))fail();else sync_audio(t);
    }
    void _update(double dt) override{
        if(!playing||paused||dt<0||!std::isfinite(dt))return;
        pos=std::min(pos+dt,_get_length());
        if(!present(std::min(count-1,int(pos*rate+1e-7)))){fail();return;}
        pump_audio();
        if(pos+1e-8>=_get_length())playing=false;
    }
    int32_t _get_channels() const override{return hz?2:0;}
    int32_t _get_mix_rate() const override{return hz;}
    void _set_audio_track(int32_t) override{}
    Ref<Texture2D> _get_texture() const override{return texture;}
};
class DctAV1: public VideoStream{
    GDCLASS(DctAV1,VideoStream)
protected:
    static void _bind_methods(){}
public:
    Bytes data;
    Ref<VideoStreamPlayback> _instantiate_playback() override{
        if(!ivf(data))return {};
        Ref<DctAV1Playback> s;s.instantiate();if(!s->configure(data))return {};return s;
    }
};
#include "assets.hpp"
#include "gpu.hpp"
class DctMediaLoader: public ResourceFormatLoader{
    GDCLASS(DctMediaLoader,ResourceFormatLoader)
    static int kind(const String &path){
        auto ext=path.get_extension();
        if(ext!="ogv"&&ext!="ctex"&&ext!="oggvorbisstr"&&ext!="mp3str")return 0;
        auto f=FileAccess::open(path,FileAccess::READ);
        if(f.is_null()||f->get_length()<12)return 0;
        auto b=f->get_buffer(12);if(b.size()!=12)return 0;
        if(ext=="ogv"&&!memcmp(b.ptr(),"DKIF\0\0\x20\0AV01",12))return 1;
        if(ext=="ctex"&&!memcmp(b.ptr(),"DCG1",4))return 4; if(ext=="ctex"&&!memcmp(b.ptr(),"DCD1",4))return 2;
        if((ext=="oggvorbisstr"||ext=="mp3str")&&!memcmp(b.ptr(),"DCO1",4))return 3;
        return 0;
    }
protected:
    static void _bind_methods(){}
public:
    PackedStringArray _get_recognized_extensions() const override{
        PackedStringArray a;a.append("ogv");a.append("ctex");a.append("oggvorbisstr");a.append("mp3str");return a;
    }
    bool _handles_type(const StringName &) const override{return true;}
    bool _recognize_path(const String &p,const StringName &) const override{return kind(p)!=0;}
    String _get_resource_type(const String &p) const override{
        switch(kind(p)){case 1:return "DctAV1";case 4:return "CompressedTexture2D";case 2:return "ImageTexture";case 3:return "AudioStreamWAV";default:return "";}
    }
    Variant _load(const String &p,const String &,bool,int32_t) const override{
        int type=kind(p);
        auto bytes=read_file(p,96*1024*1024);
        if(type==1&&ivf(bytes)){
            Ref<DctAV1> v; v.instantiate();v->data=bytes;v->set_file(p);return v;
        }
        if(type==4)return gpu_texture(bytes); if(type==2)return diffcut(bytes);
        if(type==3)return opus_clip(bytes);
        return ERR_FILE_CORRUPT;
    }
};
static Ref<DctMediaLoader> loader;
static void init(ModuleInitializationLevel level){
    if(level!=MODULE_INITIALIZATION_LEVEL_SCENE)return;
    GDREGISTER_CLASS(DctAV1Playback);
    GDREGISTER_CLASS(DctAV1);
    GDREGISTER_CLASS(DctMediaLoader);
    loader.instantiate();ResourceLoader::get_singleton()->add_resource_format_loader(loader,true);
    UtilityFunctions::print("DCT_RUNTIME 2 GPU OPUS AV1 dav1d ",dav1d_version());
}
static void term(ModuleInitializationLevel level){
    if(level==MODULE_INITIALIZATION_LEVEL_SCENE && loader.is_valid()){
        ResourceLoader::get_singleton()->remove_resource_format_loader(loader);loader.unref();
    }
}
extern "C" GDExtensionBool GDE_EXPORT dct_init(GDExtensionInterfaceGetProcAddress a,GDExtensionClassLibraryPtr lib,GDExtensionInitialization *info){
    GDExtensionBinding::InitObject instance(a,lib,info);
    instance.register_initializer(init);instance.register_terminator(term);
    instance.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SCENE);
    return instance.init();
}
