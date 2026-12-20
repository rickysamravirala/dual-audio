#include <jni.h>
#include <memory>
#include <mutex>
#include "player/OboePlayer.h"

namespace {
std::mutex g_mutex;
std::unique_ptr<dualaudio::OboePlayer> g_player;
}

extern "C" JNIEXPORT jboolean JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativeStart(JNIEnv*, jobject, jint sampleRate, jint channels, jint targetBufferMs) {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_player = std::make_unique<dualaudio::OboePlayer>();
    return g_player->start(sampleRate, channels, targetBufferMs) ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT void JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativeStop(JNIEnv*, jobject) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_player) { g_player->stop(); g_player.reset(); }
}

extern "C" JNIEXPORT void JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativePushPcm(JNIEnv* env, jobject, jfloatArray samples, jint frameCount, jint channels, jlong timestampUs) {
    if (!samples) return;
    jsize len = env->GetArrayLength(samples);
    jfloat* data = env->GetFloatArrayElements(samples, nullptr);
    if (data) {
        dualaudio::OboePlayer* player = nullptr;
        { std::lock_guard<std::mutex> lock(g_mutex); player = g_player.get(); }
        if (player) player->pushPcm(data, frameCount, channels, timestampUs);
        env->ReleaseFloatArrayElements(samples, data, JNI_ABORT);
    }
}

extern "C" JNIEXPORT void JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativeSetManualOffsetMs(JNIEnv*, jobject, jint offsetMs) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_player) g_player->setManualOffsetMs(offsetMs);
}

extern "C" JNIEXPORT void JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativeSetClockOffsetMs(JNIEnv*, jobject, jdouble offsetMs) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_player) g_player->setClockOffsetMs(offsetMs);
}

extern "C" JNIEXPORT jfloatArray JNICALL
Java_com_dualaudio_audio_NativeAudioEngineBridge_nativeGetTelemetry(JNIEnv* env, jobject) {
    jfloatArray arr = env->NewFloatArray(5);
    float vals[5] = {0,0,0,0,1};
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (g_player) {
            vals[0] = (float)g_player->queueDepthMs();
            vals[1] = (float)g_player->driftPpm();
            vals[2] = (float)g_player->underruns();
            vals[3] = (float)g_player->jitterMs();
            vals[4] = (float)g_player->playbackRatio();
        }
    }
    env->SetFloatArrayRegion(arr, 0, 5, vals);
    return arr;
}
