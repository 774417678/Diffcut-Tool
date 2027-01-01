// Keep the compressed form of a verified straight RGBA base, never a JS buffer.
#include <windows.h>
#include <array>
#include <vector>
#include <deque>
#include <bcrypt.h>
// Windows x64 Node-API codec using WIC (no third-party runtime DLLs).
#include <windows.h>
#include <string>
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
// Atlas file APIs need straight RGBA, including hidden RGB at alpha zero.
// Resolve the decoder adjacent to the addon, never by searching the game PATH.
HMODULE webpLibrary(){
 HMODULE self=nullptr;wchar_t file[32768];
 check(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&webpLibrary),&self),"Cannot locate image addon");
 DWORD size=GetModuleFileNameW(self,file,32768);
 check(size&&size<32768,"Cannot read addon path");
 std::wstring dir(file,size);dir.resize(dir.find_last_of(L"\\/")+1);
 const std::wstring sub=L"cgt-png\\";
 if(dir.size()>=sub.size() && dir.compare(dir.size()-sub.size(),sub.size(),sub)==0)dir.resize(dir.size()-sub.size());
 for(auto name:{L"libwebpdecoder.dll",L"cgt-png\\libwebpdecoder.dll"}){
  HMODULE lib=LoadLibraryExW((dir+name).c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
  if(lib)return lib;
 }
 return nullptr;
}
Value decodeWebP(Env env,Info info){
 try{
  Request r(env,info);
  check(r.bytes>=20&&r.bytes<=80*1024*1024,"Invalid WebP length");
  static HMODULE lib=webpLibrary();
  int (*header)(const unsigned char*,size_t,int*,int*)=nullptr;
  unsigned char* (*decode)(const unsigned char*,size_t,unsigned char*,size_t,int)=nullptr;
  check(lib&&load(header,lib,"WebPGetInfo")&&load(decode,lib,"WebPDecodeRGBAInto"),"Missing WebP decoder");
  int x=0,y=0;
  check(header(r.input,r.bytes,&x,&y)&&x==int(r.w)&&y==int(r.h),"WebP dimensions mismatch");
  Value out;void* data=nullptr;
  check(!api().alloc(env,r.rgba,&data,&out),"Cannot allocate WebP output");
  check(decode(r.input,r.bytes,static_cast<unsigned char*>(data),r.rgba,r.stride)!=nullptr,"Cannot decode WebP");
  return out;
 }catch(const std::exception& e){api().error(env,nullptr,e.what());return nullptr;}
}
void factory(Com<IWICImagingFactory>& p){
 hr(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,IID_IWICImagingFactory,reinterpret_cast<void**>(&p)),"Cannot create WIC factory");
}
using ByteVec=std::vector<unsigned char>;
using Key=std::array<unsigned char,32>;
static Key digest(const void* b, size_t n){
 Key hash{};
 BCRYPT_ALG_HANDLE alg=nullptr;
 check(BCryptOpenAlgorithmProvider(&alg,BCRYPT_SHA256_ALGORITHM,nullptr,0)==0,"sha init");
 auto status=BCryptHash(alg,nullptr,0,(PUCHAR)b,ULONG(n),hash.data(),32);
 BCryptCloseAlgorithmProvider(alg,0);check(!status,"sha");return hash;
}
struct Reuse {UINT w,h;Key key;ByteVec png;};
struct Cache {std::deque<Reuse> rows;size_t bytes=0;};
static thread_local Cache cache;
static unsigned get32(const unsigned char* p){
 return (unsigned(p[0])<<24)|(unsigned(p[1])<<16)|(unsigned(p[2])<<8)|p[3];
}
static uint32_t crc(const unsigned char* p,size_t n){
 static const auto lut=[](){std::array<unsigned,256> t{};for(unsigned i=0;i<256;i++){
 unsigned r=i;for(int j=0;j<8;j++)r=(r>>1)^((r&1)?0xedb88320u:0);t[i]=r;}return t;}();
 unsigned v=~0u;for(size_t i=0;i<n;i++)v=lut[(v^p[i])&255]^(v>>8);return ~v;
}
void keepBase(Request& r,void* pixels){
 if(r.input[24]!=8||r.input[25]!=6||r.bytes>(8u<<20))return;
 ByteVec v(r.input,r.input+8);
 size_t i=8;bool end=false;
 while(r.bytes-i>=12){
  auto b=r.input+i;size_t n=get32(b);
  if(n>r.bytes-i-12)return;
  if(!(b[4]&32)){
   if(crc(b+4,n+4)!=get32(b+8+n))return;
   v.insert(v.end(),b,b+12+n);
  }
  i+=n+12;
  if(!std::memcmp(b+4,"IEND",4)){end=true;break;}
 }
 if(!end||i!=r.bytes)return;
 auto k=digest(pixels,r.rgba);
 for(auto &q:cache.rows)if(q.w==r.w&&q.h==r.h&&q.key==k)return;
 while(!cache.rows.empty()&&(cache.bytes+v.size()>(32u<<20)||cache.rows.size()>=48)){
  cache.bytes-=cache.rows.front().png.size();cache.rows.pop_front();
 }
 cache.rows.push_back({r.w,r.h,k,std::move(v)});cache.bytes+=cache.rows.back().png.size();
}
static void put(unsigned char* p,unsigned v){p[0]=v>>24;p[1]=v>>16;p[2]=v>>8;p[3]=v;}
// Use Node's JS Buffer allocation path for output destined for legacy NW's Blob API.
static Value jsOutput(Env env,size_t n,void** dst){
 auto host=GetModuleHandleW(L"node.dll");
 int (*global)(Env,Value*)=nullptr;
 int (*prop)(Env,Value,const char*,Value*)=nullptr;
 int (*call)(Env,Value,Value,size_t,const Value*,Value*)=nullptr;
 int (*num)(Env,uint32_t,Value*)=nullptr;
 check(host&&load(global,host,"napi_get_global")&&load(prop,host,"napi_get_named_property")&&
  load(call,host,"napi_call_function")&&load(num,host,"napi_create_uint32"),"Node buffer API");
 Value root,b,fn,size,out;size_t got=0;bool valid=false;
 check(!global(env,&root)&&!prop(env,root,"Buffer",&b)&&!prop(env,b,"allocUnsafeSlow",&fn)
  &&!num(env,uint32_t(n),&size)&&!call(env,b,fn,1,&size,&out)&&!api().buffer(env,out,&valid)&&valid
  &&!api().data(env,out,dst,&got)&&got==n,"Node buffer allocation failed");
 return out;
}

static Value result(Env env,const unsigned char* b,size_t n){
 void* p=nullptr; Value out;
 out=jsOutput(env,n,&p);std::memcpy(p,b,n);return out;
}
// Emit a temporary stored-DEFLATE PNG for changed pixels. Never persist it.
Value encode(Env env,Info info){
 try{
  Request r(env,info);check(r.bytes==r.rgba,"RGBA length mismatch");
  bool candidate=false;
  for(const auto& q:cache.rows)if(q.w==r.w&&q.h==r.h){candidate=true;break;}
  if(candidate){
   auto k=digest(r.input,r.rgba);
   for(const auto& q:cache.rows)if(q.w==r.w&&q.h==r.h&&q.key==k)return result(env,q.png.data(),q.png.size());
  }
  size_t raw=r.rgba+r.h, packed=6+raw+5*((raw+65534)/65535);
  void* mem=nullptr;Value out;
  out=jsOutput(env,packed+57,&mem);
  auto b=static_cast<unsigned char*>(mem);
  std::memcpy(b,"\x89PNG\r\n\x1a\n\0\0\0\rIHDR",16);
  put(b+16,r.w);put(b+20,r.h);b[24]=8;b[25]=6;b[26]=b[27]=b[28]=0;put(b+29,crc(b+12,17));
  put(b+33,packed);std::memcpy(b+37,"IDAT\x78\x01",6);
  auto dst=b+43;size_t pos=0,src=0;unsigned a=1,z=0;
  while(pos<raw){
   size_t left=raw-pos, n=left>65535?65535:left;
   *dst++=(left==n)?1:0;*dst++=n;*dst++=n>>8;*dst++=~n;*dst++=(~n)>>8;
   size_t stop=pos+n;
   while(pos<stop){
    size_t col=pos%(r.stride+1);
    if(!col){*dst++=0;pos++;z=(z+a)%65521;continue;}
    size_t take=r.stride+1-col;if(take>stop-pos)take=stop-pos;if(take>5500)take=5500;
    for(size_t j=0;j<take;j++){auto v=r.input[src++];*dst++=v;a+=v;z+=a;}
    a%=65521;z%=65521;pos+=take;
   }
  }
  put(dst,(z<<16)|a);dst+=4;
  check(dst==b+41+packed&&src==r.rgba,"length");
  put(dst,crc(b+37,packed+4));std::memcpy(dst+4,"\0\0\0\0IEND\xae\x42\x60\x82",12);
  return out;
 }catch(const std::exception& e){api().error(env,nullptr,e.what());return nullptr;}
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
  hr(converter->CopyPixels(nullptr,r.stride,r.rgba,static_cast<BYTE*>(pixels)),"Cannot read PNG pixels");keepBase(r,pixels);return out;
 }catch(const std::exception& e){api().error(env,nullptr,e.what());return nullptr;}
}
} // namespace
extern "C" __declspec(dllexport) int node_api_module_get_api_version_v1(){return 1;}
extern "C" __declspec(dllexport) Value napi_register_module_v1(Env env,Value exports){
 const auto& a=api();if(!a.fn)return exports;
 for(const auto& def:{std::pair<const char*,Callback>{"decode",decode},{"encode",encode},{"decodeWebP",decodeWebP}}){
  Value f;if(a.fn(env,def.first,size_t(-1),def.second,nullptr,&f)||a.set(env,exports,def.first,f)){a.error(env,nullptr,"Cannot initialize PNG addon");return nullptr;}
 }
 return exports;
}
