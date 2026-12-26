#include <jni.h>
#include <webp/encode.h>

// The platform Bitmap encoder can discard RGB at alpha=0. Preserve those bytes too.
JNIEXPORT jbyteArray JNICALL Java_io_diffcut_mobile_CutImage_encodeExact(
        JNIEnv *env, jclass clazz, jbyteArray rgba, jint w, jint h, jint limit, jint level) {
    (void)clazz;
    if (!rgba || w < 1 || h < 1 || w > 16383 || h > 16383 || w*h > 4194304 ||
        (*env)->GetArrayLength(env,rgba) != 4*w*h || limit <= 0) return NULL;
    WebPConfig cfg;
    WebPPicture pic;
    if (!WebPConfigInit(&cfg) || !WebPPictureInit(&pic)) return NULL;
    cfg.lossless = 1;
    cfg.exact = 1;
    // Search effort only: lossless + exact and the independent pixel check stay on.
    cfg.method = level == 9 ? 6 : level == 6 ? 4 : level == 3 ? 2 : 0;
    cfg.quality = 92;
    if (!WebPValidateConfig(&cfg)) return NULL;
    pic.width = w;
    pic.height = h;
    pic.use_argb = 1;
    jbyte *src = (*env)->GetByteArrayElements(env,rgba,NULL);
    if (!src) return NULL;
    int ok = WebPPictureImportRGBA(&pic,(const uint8_t *)src,4*w);
    (*env)->ReleaseByteArrayElements(env,rgba,src,JNI_ABORT);
    WebPMemoryWriter writer;
    WebPMemoryWriterInit(&writer);
    pic.writer = WebPMemoryWrite;
    pic.custom_ptr = &writer;
    jbyteArray result = NULL;
    if (ok && WebPEncode(&cfg,&pic) && writer.size < (size_t)limit) {
        result = (*env)->NewByteArray(env,(jsize)writer.size);
        if (result) (*env)->SetByteArrayRegion(env,result,0,(jsize)writer.size,(const jbyte *)writer.mem);
    }
    WebPMemoryWriterClear(&writer);
    WebPPictureFree(&pic);
    return result;
}
