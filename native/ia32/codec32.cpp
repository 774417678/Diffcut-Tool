// Windows IA-32, NW.js with the early Node-API registration interface.
#include "png-addon.cpp"
static_assert(sizeof(void*)==4, "build for x86 only");
namespace {
struct ModuleV1 {
 int version; unsigned flags; const char* file;
 Value (*init)(Env,Value); const char* name;
 void* context; void* reserved[4];
};
static ModuleV1 module32={1,0,"codec32.cpp",napi_register_module_v1,"diffcut_png",nullptr,{}};
__attribute__((constructor)) static void register32() {
 auto host=GetModuleHandleW(L"node.dll");
 void (*reg)(ModuleV1*)=nullptr;
 if(host && load(reg,host,"napi_module_register"))reg(&module32);
}
}
