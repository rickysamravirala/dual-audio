namespace DualAudio.Windows.AudioEngine.Dsp;

public static class AudioMath
{
    public static int FramesToSamples(int frames, int channels) => checked(frames * channels);
    public static int SamplesToFrames(int samples, int channels) => channels == 0 ? 0 : samples / channels;
    public static int MsToFrames(double ms, int sampleRate) => (int)Math.Round(sampleRate * (ms / 1000.0));
    public static double FramesToMs(long frames, int sampleRate) => frames * 1000.0 / sampleRate;

    public static void ApplyFadeIn(Span<float> buffer, int channels)
    {
        int frames = SamplesToFrames(buffer.Length, channels);
        if (frames <= 1) return;
        for (int f = 0; f < frames; f++)
        {
            float gain = f / (float)(frames - 1);
            int offset = f * channels;
            for (int c = 0; c < channels; c++) buffer[offset + c] *= gain;
        }
    }

    public static void ApplyFadeOut(Span<float> buffer, int channels)
    {
        int frames = SamplesToFrames(buffer.Length, channels);
        if (frames <= 1) return;
        for (int f = 0; f < frames; f++)
        {
            float gain = 1f - (f / (float)(frames - 1));
            int offset = f * channels;
            for (int c = 0; c < channels; c++) buffer[offset + c] *= gain;
        }
    }
}
