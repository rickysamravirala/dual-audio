#pragma once
#include <oboe/Oboe.h>
#include <atomic>
#include <cstdint>
#include <memory>
#include <vector>
#include "jitter/JitterBuffer.h"

namespace dualaudio {

class OboePlayer : public oboe::AudioStreamDataCallback {
public:
    OboePlayer() = default;
    ~OboePlayer() override;

    bool start(int sampleRate, int channels, int targetBufferMs);
    void stop();
    void pushPcm(const float* interleaved, int frameCount, int channels, int64_t senderTimestampUs);
    void setManualOffsetMs(int offsetMs);
    void setClockOffsetMs(double offsetMs);

    // Telemetry snapshot
    double queueDepthMs() const;
    double driftPpm() const;
    double jitterMs() const;
    double playbackRatio() const;
    int64_t underruns() const;

    // oboe callback
    oboe::DataCallbackResult onAudioReady(oboe::AudioStream *audioStream, void *audioData, int32_t numFrames) override;

private:
    void resetResync();
    void updateDriftControl(int queuedFrames, double dtSeconds);
    float applySlew(float targetRatio, double dtSeconds);

    std::shared_ptr<oboe::AudioStream> stream_;
    JitterBuffer jitter_;
    TelemetryCounters telemetry_;

    int sampleRate_ = 48000;
    int channels_ = 2;
    int targetBufferMs_ = 120;
    int minBufferMs_ = 60;
    int maxBufferMs_ = 240;

    std::atomic<int> manualOffsetMs_{0};
    std::atomic<uint32_t> clockOffsetMsBits_{floatToBits(0.0f)};

    // RT state (callback thread only)
    double sourcePosition_ = 0.0;
    std::vector<float> lastFrame_;
    bool hasLastFrame_ = false;
    bool needsResync_ = true;
    float currentRatio_ = 1.0f;
    double integralError_ = 0.0;
    int consecutiveUnderruns_ = 0;
    int fadeInFramesRemaining_ = 0;
    int framesSinceControlUpdate_ = 0;
};

} // namespace dualaudio
