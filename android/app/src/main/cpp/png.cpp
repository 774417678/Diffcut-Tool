#include <jni.h>
#include <zlib.h>
#include <cstddef>
#include <cstring>
#include <memory>
#include <new>

// Filter zero preserves the exact straight RGBA bytes (including RGB at alpha=0).
// Java retains responsibility for PNG chunks, color metadata and the engine prefix.
extern "C" JNIEXPORT jbyteArray JNICALL
Java_io_diffcut_mobile_NativePng_encodeLocal(JNIEnv* env, jclass, jbyteArray rgba, jint w, jint h, jboolean store) {
    if (!rgba || w < 1 || h < 1 || w > 65536 || h > 65536 ||
        4LL*w*h > 16*1024*1024 || env->GetArrayLength(rgba) != 4LL*w*h) return nullptr;
    const size_t row = size_t(w)*4, stride = row+1, size = stride*h;
    std::unique_ptr<unsigned char[]> scan(new (std::nothrow) unsigned char[size]);
    if (!scan) return nullptr;
    jbyte* pixels = env->GetByteArrayElements(rgba, nullptr);
    if (!pixels) return nullptr;
    for (int y = 0; y < h; ++y) {
        scan[y*stride] = 0;
        std::memcpy(scan.get()+y*stride+1, pixels+y*row, row);
    }
    env->ReleaseByteArrayElements(rgba, pixels, JNI_ABORT);
    uLongf length = compressBound(size);
    std::unique_ptr<unsigned char[]> packed(new (std::nothrow) unsigned char[length]);
    if (!packed || compress2(packed.get(), &length, scan.get(), size, store ? Z_NO_COMPRESSION : Z_BEST_SPEED) != Z_OK) return nullptr;
    jbyteArray out = env->NewByteArray(static_cast<jsize>(length));
    if (out) env->SetByteArrayRegion(out, 0, static_cast<jsize>(length), reinterpret_cast<const jbyte*>(packed.get()));
    return out;
}
