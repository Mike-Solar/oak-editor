/* Test-only device copies. No CUDA/OpenCL SDK dependency at build time. */
#include <stdint.h>
#ifdef _WIN32
#define LIB(name) LoadLibraryA(name)
#define SYM(lib,name) GetProcAddress(lib,name)
#define CLOSE(lib) FreeLibrary(lib)
#define API __stdcall
#define CUDA_LIB "nvcuda.dll"
#define CL_LIB "OpenCL.dll"
#else
#include <dlfcn.h>
#define LIB(name) dlopen(name,RTLD_NOW|RTLD_LOCAL)
#define SYM(lib,name) dlsym(lib,name)
#define CLOSE(lib) dlclose(lib)
#define API
#define CUDA_LIB "libcuda.so.1"
#ifdef __APPLE__
#define CL_LIB "/System/Library/Frameworks/OpenCL.framework/OpenCL"
#else
#define CL_LIB "libOpenCL.so.1"
#endif
#endif

static OfxStatus deviceCopy(const char *action, const void *handle, OfxPropertySetHandle in,
                            OfxPropertySetHandle out,int cuda,int only,int decline)
{
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st=describeFilter(handle,0,0);
        if (st) return st;
        if (only) propSetString(handle,"OfxImageEffectPropCPURenderSupported",0,"false");
        return propSetString(handle,cuda?kOfxImageEffectPropCudaRenderSupported:kOfxImageEffectPropOpenCLRenderSupported,0,"true");
    }
    if (strcmp(action,kOfxImageEffectActionRender)) return mainEntry(action,handle,in,out);
    int active=0;
    propGetInt(in,cuda?kOfxImageEffectPropCudaEnabled:kOfxImageEffectPropOpenCLEnabled,0,&active);
    if (!active) {
        if (only) return kOfxStatFailed;
        return floatcopyEntry(action,handle,in,out);
    }
    if (decline) {
        const OfxOpenCLProgramSuiteV1 *suite=g_host->fetchSuite(g_host->host,kOfxOpenCLProgramSuite,1);
        void *program=NULL;
        if (!suite || suite->compileProgram("__kernel void invalid(",0,&program)!=kOfxStatFailed || program)
            return kOfxStatErrValue;
        interact_record("rejected invalid OpenCL kernel\n");
        return kOfxStatGPURenderFailed;
    }
    double t=0;
    OfxPropertySetHandle img[2]={NULL,NULL};
    void *data[2]={NULL,NULL}, *queue=NULL, *lib=NULL;
    int stride[2]={0},b[2][4]={{0}};
    OfxStatus rc=kOfxStatFailed;
    if (propGetDouble(in,kOfxPropTime,0,&t)) return rc;
    for (int i=0;i<2;i++) {
        OfxImageClipHandle clip=NULL;
        char *depth=NULL,*components=NULL;
        if (g_imageEffectSuite->clipGetHandle((OfxImageEffectHandle)handle,i?"Output":"Source",&clip,NULL) ||
            g_imageEffectSuite->clipGetImage(clip,t,NULL,&img[i]) ||
            g_propSuite->propGetString(img[i],"OfxImageEffectPropPixelDepth",0,&depth) || !depth || strcmp(depth,kOfxBitDepthFloat) ||
            g_propSuite->propGetString(img[i],kOfxImageEffectPropComponents,0,&components) || !components || strcmp(components,kOfxImageComponentRGBA) ||
            propGetPointer(img[i],kOfxImagePropData,0,&data[i]) || !data[i] ||
            propGetInt(img[i],kOfxImagePropRowBytes,0,&stride[i]) ||
            propGetIntN(img[i],kOfxImagePropBounds,4,b[i]) || b[i][0] || b[i][1] || stride[i]!=16*b[i][2]) goto done;
    }
    if (memcmp(b[0],b[1],sizeof(b[0]))) goto done;
    size_t bytes=(size_t)stride[0]*b[0][3];
    lib=LIB(cuda?CUDA_LIB:CL_LIB);
    if (!lib) goto done;
    if (cuda) {
        typedef int(API *Copy)(uint64_t,uint64_t,size_t);
        Copy copy=(Copy)SYM(lib,"cuMemcpyDtoD_v2");
        if (!copy || copy((uintptr_t)data[1],(uintptr_t)data[0],bytes)) goto done;
    } else {
        typedef int(API *Copy)(void*,void*,void*,size_t,size_t,size_t,unsigned int,const void*,void*);
        Copy copy=(Copy)SYM(lib,"clEnqueueCopyBuffer");
        if (!copy || propGetPointer(in,kOfxImageEffectPropOpenCLCommandQueue,0,&queue) || !queue ||
            copy(queue,data[0],data[1],0,0,bytes,0,NULL,NULL)) goto done;
    }
    rc=kOfxStatOK;
done:
    if (lib) CLOSE(lib);
    for (int i=0;i<2;i++) if (img[i]) g_imageEffectSuite->clipReleaseImage(img[i]);
    return rc;
}
#define DEVICE(name,cuda,only,decline) \
static OfxStatus name##Entry(const char *a,const void *h,OfxPropertySetHandle i,OfxPropertySetHandle o) \
{ return deviceCopy(a,h,i,o,cuda,only,decline); } \
static const OfxPlugin name##Plugin={kOfxImageEffectPluginApi,1,"org.oak.test-plugin." #name,1,0,setHost,name##Entry};
DEVICE(clcopy,0,0,0)
DEVICE(clonly,0,1,0)
DEVICE(clfail,0,0,1)
DEVICE(cudacopy,1,1,0)
