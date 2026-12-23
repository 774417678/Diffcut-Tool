// Windows x64 Node-API codec using WIC (no third-party runtime DLLs).
#include <windows.h>
#include <bcrypt.h>
#include "libdeflate.h"
#include <memory>
#include <cstdint>
#include <wincodec.h>
#include <objidl.h>
#include <cmath>
#include <cstring>
#include <stdexcept>
#include <utility>
#include <initializer_list>
namespace {
struct napi_env__; struct napi_value__; struct napi_callback_info__;
using Env=napi_env__*;using Value=napi_value__*;using Info=napi_callback_info__*;
using Callback=Value(*)(Env,Info);
struct Api {
 int (*args)(Env,Info,size_t*,Value*,Value*,void**);
 int (*buffer)(Env,Value,bool*);
 int (*data)(Env,Value,void**,size_t*);
 int (*number)(Env,Value,double*);
 int (*alloc)(Env,size_t,void**,Value*);
 int (*copy)(Env,size_t,const void*,void**,Value*);
 int (*fn)(Env,const char*,size_t,Callback,void*,Value*);
 int (*set)(Env,Value,const char*,Value);
 int (*error)(Env,const char*,const char*);
};
template<class T> bool load(T& out,HMODULE host,const char* name){out=reinterpret_cast<T>(GetProcAddress(host,name));return out!=nullptr;}
// Node.exe and NW.js export the same public Node-API ABI from different PE modules.
Api resolve(){
 for(auto h:{GetModuleHandleW(L"node.dll"),GetModuleHandleW(nullptr),GetModuleHandleW(L"nw.dll")}){
  Api a{};if(h&&load(a.args,h,"napi_get_cb_info")&&load(a.buffer,h,"napi_is_buffer")&&load(a.data,h,"napi_get_buffer_info")&&
   load(a.number,h,"napi_get_value_double")&&load(a.alloc,h,"napi_create_buffer")&&load(a.copy,h,"napi_create_buffer_copy")&&
   load(a.fn,h,"napi_create_function")&&load(a.set,h,"napi_set_named_property")&&load(a.error,h,"napi_throw_error"))return a;
 }
 return {};
}
const Api& api(){static const Api a=resolve();return a;}
void check(bool ok,const char* why){if(!ok)throw std::runtime_error(why);}
void hr(HRESULT result,const char* why){check(SUCCEEDED(result),why);}
template<class T> struct Com {
 T* p=nullptr;~Com(){if(p)p->Release();}
 T** operator&(){return &p;}T* operator->()const{return p;}
 Com()=default;Com(const Com&)=delete;Com& operator=(const Com&)=delete;
};
struct Apartment {
 HRESULT result=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
 Apartment(){check(SUCCEEDED(result)||result==RPC_E_CHANGED_MODE,"Cannot initialize COM");}
 ~Apartment(){if(SUCCEEDED(result))CoUninitialize();}
};
struct Request {
 unsigned char* input;size_t bytes;UINT w,h,stride,rgba;
 Request(Env env,Info info){
  Value v[4];size_t argc=4;bool valid=false;void* data=nullptr;double x=0,y=0;
  auto& a=api();
  check(!a.args(env,info,&argc,v,nullptr,nullptr)&&argc==3,"Expected Buffer, width, height");
  check(!a.buffer(env,v[0],&valid)&&valid&&!a.data(env,v[0],&data,&bytes),"Expected Buffer");
  check(!a.number(env,v[1],&x)&&!a.number(env,v[2],&y)&&x>=1&&y>=1&&x<=65536&&y<=65536&&
   std::floor(x)==x&&std::floor(y)==y&&x*y*4<=64*1024*1024,"Invalid image dimensions");
  w=UINT(x);h=UINT(y);stride=w*4;rgba=stride*h;input=static_cast<unsigned char*>(data);
 }
};
void factory(Com<IWICImagingFactory>& p){
 hr(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,IID_IWICImagingFactory,reinterpret_cast<void**>(&p)),"Cannot create WIC factory");
}
Value decode(Env env,Info info){
 try {
  Request r(env,info);const unsigned char sig[]={137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82};
  check(r.bytes>=33&&r.bytes<=80*1024*1024&&!std::memcmp(r.input,sig,sizeof(sig)),"Expected bounded PNG input");
  check(r.input[24]<=8,"Unsupported PNG bit depth"); // WIC rounds 16-bit samples differently.
  Apartment apt;Com<IWICImagingFactory> w;factory(w);Com<IWICStream> stream;
  hr(w->CreateStream(&stream),"Cannot create input stream");
  hr(stream->InitializeFromMemory(r.input,DWORD(r.bytes)),"Cannot initialize input stream");
  Com<IWICBitmapDecoder> decoder;
  hr(CoCreateInstance(CLSID_WICPngDecoder,nullptr,CLSCTX_INPROC_SERVER,IID_IWICBitmapDecoder,reinterpret_cast<void**>(&decoder)),"Cannot create PNG decoder");
  hr(decoder->Initialize(stream.p,WICDecodeMetadataCacheOnDemand),"Cannot decode PNG");
  Com<IWICBitmapFrameDecode> frame;hr(decoder->GetFrame(0,&frame),"Cannot decode PNG frame");
  UINT x,y;hr(frame->GetSize(&x,&y),"Cannot get PNG size");check(x==r.w&&y==r.h,"PNG dimensions mismatch");
  Com<IWICFormatConverter> converter;hr(w->CreateFormatConverter(&converter),"Cannot create pixel converter");
  // Format conversion only: no IWICColorTransform and no premultiplication.
  hr(converter->Initialize(frame.p,GUID_WICPixelFormat32bppRGBA,WICBitmapDitherTypeNone,nullptr,0,WICBitmapPaletteTypeCustom),"Cannot convert PNG to RGBA");
  Value out;void* pixels;check(!api().alloc(env,r.rgba,&pixels,&out),"Cannot allocate RGBA");
  hr(converter->CopyPixels(nullptr,r.stride,r.rgba,static_cast<BYTE*>(pixels)),"Cannot read PNG pixels");return out;
 }catch(const std::exception& e){api().error(env,nullptr,e.what());return nullptr;}
}
struct Locked {
 HGLOBAL memory;void* bytes;
 explicit Locked(HGLOBAL p):memory(p),bytes(GlobalLock(p)){check(bytes!=nullptr,"Cannot lock PNG output");}
 ~Locked(){GlobalUnlock(memory);}
};
void stripMetadata(unsigned char* bytes,size_t& count){
 // Copy only critical chunks emitted by WIC; the bridge restores the original
 // color chunks. Chunks are independent, so their existing CRCs remain valid.
 size_t src=8,dst=8;bool end=false;
 for(;count-src>=12;){
  const auto* p=bytes+src;
  size_t n=(size_t(p[0])<<24)|(size_t(p[1])<<16)|(size_t(p[2])<<8)|p[3];
  check(n<=count-src-12,"Invalid WIC PNG chunk");n+=12;
  if(!(p[4]&32)){end=!std::memcmp(p+4,"IEND",4);std::memmove(bytes+dst,p,n);dst+=n;}
  src+=n;if(end)break;
 }
 check(end&&src==count,"Invalid WIC PNG end");count=dst;
}
Value encodeWic(Env env,Info info){
 try {
  Request r(env,info);check(r.rgba==r.bytes,"RGBA length mismatch");
  Apartment apt;Com<IWICImagingFactory> w;factory(w);Com<IStream> stream;
  hr(CreateStreamOnHGlobal(nullptr,TRUE,&stream),"Cannot create PNG output stream");
  Com<IWICBitmapEncoder> enc;hr(w->CreateEncoder(GUID_ContainerFormatPng,nullptr,&enc),"Cannot create PNG encoder");
  hr(enc->Initialize(stream.p,WICBitmapEncoderNoCache),"Cannot initialize PNG encoder");
  Com<IWICBitmapFrameEncode> frame;Com<IPropertyBag2> opts;hr(enc->CreateNewFrame(&frame,&opts),"Cannot create PNG frame");
  wchar_t option[]=L"FilterOption";PROPBAG2 name{};name.pstrName=option;VARIANT choice{};choice.vt=VT_UI1;choice.bVal=WICPngFilterNone;
  if(opts.p)hr(opts->Write(1,&name,&choice),"Cannot configure PNG filters");
  hr(frame->Initialize(opts.p),"Cannot initialize PNG frame");hr(frame->SetSize(r.w,r.h),"Cannot set PNG dimensions");
  WICPixelFormatGUID fmt=GUID_WICPixelFormat32bppBGRA;
  hr(frame->SetPixelFormat(&fmt),"Cannot set PNG format");check(IsEqualGUID(fmt,GUID_WICPixelFormat32bppBGRA),"Unexpected PNG format");
  Com<IWICBitmap> bitmap;hr(w->CreateBitmapFromMemory(r.w,r.h,GUID_WICPixelFormat32bppRGBA,r.stride,r.rgba,r.input,&bitmap),"Cannot wrap RGBA");
  Com<IWICFormatConverter> converter;hr(w->CreateFormatConverter(&converter),"Cannot create pixel converter");
  hr(converter->Initialize(bitmap.p,fmt,WICBitmapDitherTypeNone,nullptr,0,WICBitmapPaletteTypeCustom),"Cannot convert RGBA to BGRA");
  hr(frame->WriteSource(converter.p,nullptr),"Cannot encode PNG pixels");hr(frame->Commit(),"Cannot commit PNG frame");hr(enc->Commit(),"Cannot commit PNG");
  STATSTG stat{};hr(stream->Stat(&stat,STATFLAG_NONAME),"Cannot get output length");
  check(stat.cbSize.QuadPart>0&&stat.cbSize.QuadPart<=80*1024*1024,"Invalid PNG output length");
  HGLOBAL mem;hr(GetHGlobalFromStream(stream.p,&mem),"Cannot get PNG output");Locked lock(mem);Value out;
  size_t outputBytes=size_t(stat.cbSize.QuadPart);stripMetadata(static_cast<unsigned char*>(lock.bytes),outputBytes);
  check(!api().copy(env,outputBytes,lock.bytes,nullptr,&out),"Cannot allocate PNG output");return out;
 }catch(const std::exception& e){api().error(env,nullptr,e.what());return nullptr;}
}

struct Provider {
 BCRYPT_ALG_HANDLE handle=nullptr;
 Provider(){check(BCryptOpenAlgorithmProvider(&handle,BCRYPT_SHA256_ALGORITHM,nullptr,0)>=0,"SHA-256 unavailable");}
 ~Provider(){if(handle)BCryptCloseAlgorithmProvider(handle,0);}
};
Value digest(Env e, Info info){
 try{
  static Provider provider;Value args[2],out;size_t n=2,len=0;void *data=nullptr;bool ok=false;
  check(!api().args(e,info,&n,args,nullptr,nullptr)&&n==1&&!api().buffer(e,args[0],&ok)&&ok&&!api().data(e,args[0],&data,&len)&&len<=67108864,"expected bounded Buffer");
  unsigned char b[32];
  BCRYPT_HASH_HANDLE h=nullptr;
  check(BCryptCreateHash(provider.handle,&h,nullptr,0,nullptr,0,0)>=0,"create failed");
  bool success=(!len || BCryptHashData(h,(PUCHAR)data,(ULONG)len,0)>=0) && BCryptFinishHash(h,b,32,0)>=0;
  BCryptDestroyHash(h);
  check(success,"hash failed");
  check(!api().copy(e,32,b,nullptr,&out),"allocation failed");return out;
 }catch(const std::exception& err){api().error(e,nullptr,err.what());return nullptr;}
}

using Byte=unsigned char;
void be32(Byte* p, uint32_t n){p[0]=n>>24;p[1]=n>>16;p[2]=n>>8;p[3]=n;}
void chunk(Byte* p,const char* tag,size_t n){
 be32(p,uint32_t(n));std::memcpy(p+4,tag,4);
 be32(p+8+n,libdeflate_crc32(0,p+4,n+4));
}
// Pixels stay straight RGBA. The caller manages original color chunks.
Value encode(Env env,Info info){
 try {
  Request r(env,info);check(r.bytes==r.rgba,"RGBA length mismatch");
  const size_t pitch=size_t(r.stride)+1, size=pitch*r.h;
  constexpr int level=1;
  using C=libdeflate_compressor;
  std::unique_ptr<C,decltype(&libdeflate_free_compressor)> codec(libdeflate_alloc_compressor(level),libdeflate_free_compressor);
  check(bool(codec),"Cannot allocate compressor");
  const size_t cap=libdeflate_zlib_compress_bound(codec.get(),size);
  check(cap<=80*1024*1024-57,"PNG capacity exceeded");
  auto packed=std::unique_ptr<Byte[]>(new Byte[cap]);size_t n;
  {
   auto scan=std::unique_ptr<Byte[]>(new Byte[size]);
   for(size_t y=0;y<r.h;y++){
    Byte* row=scan.get()+y*pitch;row[0]=0;
    std::memcpy(row+1,r.input+y*r.stride,r.stride);
   }
   n=libdeflate_zlib_compress(codec.get(),scan.get(),size,packed.get(),cap);
   check(n && n<=cap,"Compression failed");
  }
  Value out;void* data=nullptr;check(!api().alloc(env,n+57,&data,&out),"Cannot allocate PNG");
  Byte* p=static_cast<Byte*>(data);
  const Byte sig[]={137,80,78,71,13,10,26,10};std::memcpy(p,sig,8);
  be32(p+16,r.w);be32(p+20,r.h);p[24]=8;p[25]=6;p[26]=p[27]=p[28]=0;
  chunk(p+8,"IHDR",13);std::memcpy(p+41,packed.get(),n);chunk(p+33,"IDAT",n);chunk(p+45+n,"IEND",0);
  return out;
 }catch(const std::exception&){return encodeWic(env,info);}
}

} // namespace
extern "C" __declspec(dllexport) int node_api_module_get_api_version_v1(){return 1;}
extern "C" __declspec(dllexport) Value napi_register_module_v1(Env env,Value exports){
 const auto& a=api();if(!a.fn)return exports;
 for(const auto& def:{std::pair<const char*,Callback>{"decode",decode},{"encode",encode},{"sha256",digest}}){
  Value f;if(a.fn(env,def.first,size_t(-1),def.second,nullptr,&f)||a.set(env,exports,def.first,f)){a.error(env,nullptr,"Cannot initialize PNG addon");return nullptr;}
 }
 return exports;
}
