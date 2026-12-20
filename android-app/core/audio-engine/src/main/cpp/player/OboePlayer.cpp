#include "OboePlayer.h"
#include <android/log.h>
#include <algorithm>
#include <cmath>
#include <cstring>

namespace dualaudio {
namespace {
constexpr const char* kTag = "DualAudioOboe";
constexpr float kMaxRatioDeviation = 0.005f; // +/-0.5%
constexpr float kMaxSlewPerSecond = 0.001f;  // 0.1%/sec
constexpr float kKp = 0.00004f; // ratio per ms
constexpr float kKi = 0.000002f; // ratio per (ms*sec)

static inline void applyFade(float* interleaved, int frames, int channels, bool fadeIn) {
    if (frames <= 1) return;
    for (int f = 0; f < frames; ++f) {
        float g = (float)f / (float)(frames - 1);
        if (!fadeIn) g = 1.0f - g;
        for (int c = 0; c < channels; ++c) {
            interleaved[(size_t)f * channels + c] *= g;
        }
    }
}
}

OboePlayer::~OboePlayer() { stop(); }

bool OboePlayer::start(int sampleRate, int channels, int targetBufferMs) {
    stop();
    sampleRate_ = std::max(8000, sampleRate);
    channels_ = std::max(1, channels);
    targetBufferMs_ = std::clamp(targetBufferMs, 40, 1000);
    minBufferMs_ = std::max(20, targetBufferMs_ / 2);
    maxBufferMs_ = std::max(targetBufferMs_ + 40, targetBufferMs_ * 2);

    int capacityFrames = (sampleRate_ * maxBufferMs_ * 4) / 1000;
    jitter_.configure(channels_, capacityFrames);
    lastFrame_.assign((size_t)channels_, 0.0f);
    resetResync();
    telemetry_.underruns.store(0);
    telemetry_.framesPushed.store(0);
    telemetry_.framesPopped.store(0);
    telemetry_.playbackRatioBits.store(floatToBits(1.0f));

    oboe::AudioStreamBuilder builder;
    builder.setDirection(oboe::Direction::Output)
        ->setPerformanceMode(oboe::PerformanceMode::LowLatency)
        ->setSharingMode(oboe::SharingMode::Shared)
        ->setFormat(oboe::AudioFormat::Float)
        ->setChannelCount(channels_)
        ->setSampleRate(sampleRate_)
        ->setDataCallback(this);

    oboe::Result result = builder.openStream(stream_);
    if (result != oboe::Result::OK || !stream_) {
        __android_log_print(ANDROID_LOG_ERROR, kTag, "openStream failed: %s", oboe::convertToText(result));
        return false;
    }
    stream_->setBufferSizeInFrames(stream_->getFramesPerBurst() * 2);
    result = stream_->requestStart();
    if (result != oboe::Result::OK) {
        __android_log_print(ANDROID_LOG_ERROR, kTag, "requestStart failed: %s", oboe::convertToText(result));
        stream_->close();
        stream_.reset();
        return false;
    }
    return true;
}

void OboePlayer::stop() {
    if (stream_) {
        stream_->requestStop();
        stream_->close();
        stream_.reset();
    }
    jitter_.clear();
    resetResync();
}

void OboePlayer::pushPcm(const float* interleaved, int frameCount, int /*channels*/, int64_t /*senderTimestampUs*/) {
    if (!interleaved || frameCount <= 0) return;
    jitter_.push(interleaved, frameCount);
    telemetry_.framesPushed.fetch_add(frameCount, std::memory_order_relaxed);
    telemetry_.queueDepthFrames.store(jitter_.availableFrames(), std::memory_order_relaxed);
}

void OboePlayer::setManualOffsetMs(int offsetMs) { manualOffsetMs_.store(offsetMs, std::memory_order_relaxed); }
void OboePlayer::setClockOffsetMs(double offsetMs) { clockOffsetMsBits_.store(floatToBits((float)offsetMs), std::memory_order_relaxed); }

double OboePlayer::queueDepthMs() const { return (jitter_.availableFrames() * 1000.0) / std::max(1, sampleRate_); }
double OboePlayer::driftPpm() const { return (double)(currentRatio_ - 1.0f) * 1000000.0; }
double OboePlayer::jitterMs() const { return bitsToFloat(telemetry_.jitterMsBits.load(std::memory_order_relaxed)); }
double OboePlayer::playbackRatio() const { return bitsToFloat(telemetry_.playbackRatioBits.load(std::memory_order_relaxed)); }
int64_t OboePlayer::underruns() const { return telemetry_.underruns.load(std::memory_order_relaxed); }

void OboePlayer::resetResync() {
    sourcePosition_ = 0.0;
    std::fill(lastFrame_.begin(), lastFrame_.end(), 0.0f);
    hasLastFrame_ = false;
    needsResync_ = true;
    currentRatio_ = 1.0f;
    integralError_ = 0.0;
    consecutiveUnderruns_ = 0;
    fadeInFramesRemaining_ = 0;
    framesSinceControlUpdate_ = 0;
}

void OboePlayer::updateDriftControl(int queuedFrames, double dtSeconds) {
    if (dtSeconds <= 0.0) return;
    double fillMs = (queuedFrames * 1000.0) / std::max(1, sampleRate_);
    double targetMs = (double)targetBufferMs_ + (double)manualOffsetMs_.load(std::memory_order_relaxed);
    // Manual offset is applied as extra target depth (positive = more buffering / later playback).
    if (targetMs < minBufferMs_) targetMs = minBufferMs_;
    if (targetMs > maxBufferMs_) targetMs = maxBufferMs_;
    double errorMs = fillMs - targetMs; // positive => buffer too deep => play faster
    integralError_ += errorMs * dtSeconds;
    integralError_ = std::clamp(integralError_, -5000.0, 5000.0);
    float targetRatio = 1.0f + (float)(kKp * errorMs + kKi * integralError_);
    targetRatio = std::clamp(targetRatio, 1.0f - kMaxRatioDeviation, 1.0f + kMaxRatioDeviation);
    currentRatio_ = applySlew(targetRatio, dtSeconds);
    telemetry_.driftPpmBits.store(floatToBits((currentRatio_ - 1.0f) * 1000000.0f), std::memory_order_relaxed);
    telemetry_.playbackRatioBits.store(floatToBits(currentRatio_), std::memory_order_relaxed);
    telemetry_.queueDepthFrames.store(queuedFrames, std::memory_order_relaxed);
}

float OboePlayer::applySlew(float targetRatio, double dtSeconds) {
    float maxDelta = kMaxSlewPerSecond * (float)dtSeconds;
    float delta = targetRatio - currentRatio_;
    if (delta > maxDelta) delta = maxDelta;
    if (delta < -maxDelta) delta = -maxDelta;
    return currentRatio_ + delta;
}

oboe::DataCallbackResult OboePlayer::onAudioReady(oboe::AudioStream* /*audioStream*/, void* audioData, int32_t numFrames) {
    auto* out = reinterpret_cast<float*>(audioData);
    const int frames = std::max(0, (int)numFrames);
    const int ch = channels_;
    const int samples = frames * ch;
    std::fill(out, out + samples, 0.0f);

    const int queued = jitter_.availableFrames();
    telemetry_.queueDepthFrames.store(queued, std::memory_order_relaxed);

    // Control update (~every ~10ms worth of frames).
    framesSinceControlUpdate_ += frames;
    int controlIntervalFrames = std::max(1, sampleRate_ / 100);
    if (framesSinceControlUpdate_ >= controlIntervalFrames) {
        double dt = (double)framesSinceControlUpdate_ / (double)sampleRate_;
        updateDriftControl(queued, dt);
        framesSinceControlUpdate_ = 0;
    }

    // Resync until we have target depth.
    int targetFrames = (sampleRate_ * targetBufferMs_) / 1000;
    if (needsResync_) {
        if (queued < targetFrames / 2) {
            return oboe::DataCallbackResult::Continue; // output silence
        }
        // Center buffer if too deep.
        int excess = queued - targetFrames;
        if (excess > 0) jitter_.dropFrames(excess);
        sourcePosition_ = 0.0;
        hasLastFrame_ = false;
        currentRatio_ = 1.0f;
        integralError_ = 0.0;
        needsResync_ = false;
        fadeInFramesRemaining_ = std::min(frames, sampleRate_ / 100); // 10ms fade-in
    }

    int produced = 0;
    while (produced < frames) {
        double srcPos = sourcePosition_;
        int i0 = (int)std::floor(srcPos);
        double frac = srcPos - i0;
        int i1 = i0 + 1;
        int avail = jitter_.availableFrames();
        if (i1 >= avail) {
            // Underrun: fade out remainder and resync.
            int remaining = frames - produced;
            if (remaining > 0) {
                // fade out current tail (already zeros) - nothing to fade if zeros, but count underrun
                (void)remaining;
            }
            telemetry_.underruns.fetch_add(1, std::memory_order_relaxed);
            consecutiveUnderruns_++;
            if (consecutiveUnderruns_ > 2) {
                needsResync_ = true;
                consecutiveUnderruns_ = 0;
            }
            // Short fade-out on already produced audio if we had some.
            if (produced > 0) {
                int fadeFrames = std::min(produced, std::max(1, sampleRate_ / 200)); // 5ms
                applyFade(out + (size_t)(produced - fadeFrames) * ch, fadeFrames, ch, false);
            }
            break;
        }
        if (i0 < -1) { sourcePosition_ = -1.0; continue; }

        float* dst = out + (size_t)produced * ch;
        if (i0 < 0) {
            std::vector<float> f1((size_t)ch);
            jitter_.peekFrame(i1, f1.data());
            if (!hasLastFrame_) {
                std::copy_n(f1.data(), ch, dst);
            } else {
                float t = (float)frac;
                for (int c = 0; c < ch; ++c) dst[c] = lastFrame_[c] + (f1[c] - lastFrame_[c]) * t;
            }
        } else if (frac <= 1e-6) {
            jitter_.peekFrame(i0, dst);
        } else {
            std::vector<float> f0((size_t)ch), f1((size_t)ch);
            jitter_.peekFrame(i0, f0.data());
            jitter_.peekFrame(i1, f1.data());
            float t = (float)frac;
            for (int c = 0; c < ch; ++c) dst[c] = f0[c] + (f1[c] - f0[c]) * t;
        }

        produced++;
        sourcePosition_ += (double)currentRatio_;
    }

    // Consume frames from jitter buffer.
    int safeConsume = (int)std::floor(sourcePosition_) - 1;
    if (safeConsume < 0) safeConsume = 0;
    int availNow = jitter_.availableFrames();
    if (safeConsume > availNow) safeConsume = availNow;
    if (safeConsume > 0) {
        // Save last consumed frame for interpolation history.
        std::vector<float> last((size_t)ch);
        if (jitter_.peekFrame(safeConsume - 1, last.data())) {
            lastFrame_ = last;
            hasLastFrame_ = true;
        }
        jitter_.dropFrames(safeConsume);
        sourcePosition_ -= safeConsume;
    }

    // Fade-in after resync.
    if (fadeInFramesRemaining_ > 0 && produced > 0) {
        int fadeFrames = std::min(produced, fadeInFramesRemaining_);
        applyFade(out, fadeFrames, ch, true);
        fadeInFramesRemaining_ -= fadeFrames;
    }

    if (produced == frames) consecutiveUnderruns_ = 0;
    telemetry_.framesPopped.fetch_add(produced, std::memory_order_relaxed);
    telemetry_.queueDepthFrames.store(jitter_.availableFrames(), std::memory_order_relaxed);
    // Jitter estimate: abs distance from target in ms.
    int q = jitter_.availableFrames();
    float jitter = std::abs((q * 1000.0f / (float)sampleRate_) - (float)targetBufferMs_);
    telemetry_.jitterMsBits.store(floatToBits(jitter), std::memory_order_relaxed);

    return oboe::DataCallbackResult::Continue;
}

} // namespace dualaudio
