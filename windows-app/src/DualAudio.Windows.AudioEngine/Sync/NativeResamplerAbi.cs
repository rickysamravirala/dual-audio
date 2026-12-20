namespace DualAudio.Windows.AudioEngine.Dsp;

/// <summary>
/// Optional C-ABI resampler hook. A high-quality polyphase/Sinc resampler (e.g. libsamplerate/soxr)
/// can be plugged in behind this interface without changing the engine.
/// The default engine uses LinearResampler; this type shows the expected P/Invoke shape.
/// </summary>
internal static class NativeResamplerAbi
{
    // Example expected C ABI (not required at runtime unless a native resampler is used):
    // void* da_resampler_create(int channels, double maxRatioDeviation);
    // void  da_resampler_reset(void* handle);
    // int   da_resampler_process(void* handle,
    //          const float* input, int inputFrames,
    //          float* output, int maxOutputFrames,
    //          double ratio, double* ioSourcePosition,
    //          int* outConsumedFrames, int* outProducedFrames);
    // void  da_resampler_destroy(void* handle);

    // [DllImport("dualaudio_resampler.dll", CallingConvention = CallingConvention.Cdecl)]
    // internal static extern IntPtr da_resampler_create(int channels, double maxRatioDeviation);
    // ...
}
