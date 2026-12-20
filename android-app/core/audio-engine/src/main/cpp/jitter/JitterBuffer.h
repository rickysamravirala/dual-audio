#pragma once
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <vector>
#include <algorithm>

namespace dualaudio {

struct TelemetryCounters {
    std::atomic<int64_t> underruns{0};
    std::atomic<int64_t> framesPushed{0};
    std::atomic<int64_t> framesPopped{0};
    std::atomic<int32_t> queueDepthFrames{0};
    std::atomic<uint32_t> driftPpmBits{0};     // float bits
    std::atomic<uint32_t> jitterMsBits{0};      // float bits
    std::atomic<uint32_t> playbackRatioBits{0}; // float bits
};

inline uint32_t floatToBits(float v) {
    static_assert(sizeof(float) == sizeof(uint32_t));
    uint32_t b; __builtin_memcpy(&b, &v, sizeof(b)); return b;
}
inline float bitsToFloat(uint32_t b) {
    float v; __builtin_memcpy(&v, &b, sizeof(v)); return v;
}

/**
 * Single-producer/single-consumer ring buffer for interleaved float PCM frames.
 * Lock-free; no allocations on RT path.
 */
class JitterBuffer {
public:
    JitterBuffer() = default;

    void configure(int channels, int capacityFrames) {
        channels_ = std::max(1, channels);
        capacityFrames_ = roundUpPow2(std::max(256, capacityFrames));
        mask_ = capacityFrames_ - 1;
        buffer_.assign((size_t)capacityFrames_ * (size_t)channels_, 0.0f);
        clear();
    }

    void clear() {
        writeIndex_.store(0, std::memory_order_relaxed);
        readIndex_.store(0, std::memory_order_relaxed);
        availableFrames_.store(0, std::memory_order_relaxed);
        std::fill(buffer_.begin(), buffer_.end(), 0.0f);
    }

    int capacityFrames() const { return capacityFrames_; }
    int availableFrames() const { return availableFrames_.load(std::memory_order_acquire); }
    int channels() const { return channels_; }

    // Producer: push frames. Drops oldest frames on overflow (keeps newest audio).
    int push(const float* interleaved, int frames) {
        if (frames <= 0 || buffer_.empty()) return 0;
        int avail = availableFrames_.load(std::memory_order_acquire);
        int freeFrames = capacityFrames_ - avail;
        if (frames > freeFrames) {
            int drop = frames - freeFrames;
            dropFrames(drop);
            avail = availableFrames_.load(std::memory_order_acquire);
            freeFrames = capacityFrames_ - avail;
        }
        int toWrite = std::min(frames, freeFrames);
        int64_t w = writeIndex_.load(std::memory_order_relaxed);
        for (int i = 0; i < toWrite; ++i) {
            int dstFrame = (int)((w + i) & mask_);
            std::copy_n(interleaved + (size_t)i * channels_, channels_, buffer_.data() + (size_t)dstFrame * channels_);
        }
        writeIndex_.store(w + toWrite, std::memory_order_release);
        availableFrames_.fetch_add(toWrite, std::memory_order_release);
        return toWrite;
    }

    // Consumer: pop frames. Returns frames read; pads remainder with silence.
    int pop(float* interleaved, int frames) {
        if (frames <= 0 || buffer_.empty()) return 0;
        int avail = availableFrames_.load(std::memory_order_acquire);
        int toRead = std::min(frames, avail);
        int64_t r = readIndex_.load(std::memory_order_relaxed);
        for (int i = 0; i < toRead; ++i) {
            int srcFrame = (int)((r + i) & mask_);
            std::copy_n(buffer_.data() + (size_t)srcFrame * channels_, channels_, interleaved + (size_t)i * channels_);
        }
        if (toRead > 0) {
            readIndex_.store(r + toRead, std::memory_order_release);
            availableFrames_.fetch_sub(toRead, std::memory_order_release);
        }
        if (toRead < frames) {
            std::fill(interleaved + (size_t)toRead * channels_, interleaved + (size_t)frames * channels_, 0.0f);
        }
        return toRead;
    }

    // Consumer: read frame at offset without consuming.
    bool peekFrame(int offsetFrames, float* outFrame) const {
        int avail = availableFrames_.load(std::memory_order_acquire);
        if (offsetFrames < 0 || offsetFrames >= avail) return false;
        int64_t r = readIndex_.load(std::memory_order_acquire);
        int srcFrame = (int)((r + offsetFrames) & mask_);
        std::copy_n(buffer_.data() + (size_t)srcFrame * channels_, channels_, outFrame);
        return true;
    }

    void dropFrames(int frames) {
        if (frames <= 0) return;
        int avail = availableFrames_.load(std::memory_order_acquire);
        int toDrop = std::min(frames, avail);
        if (toDrop <= 0) return;
        int64_t r = readIndex_.load(std::memory_order_relaxed);
        readIndex_.store(r + toDrop, std::memory_order_release);
        availableFrames_.fetch_sub(toDrop, std::memory_order_release);
    }

private:
    static int roundUpPow2(int v) {
        unsigned x = (unsigned)std::max(1, v - 1);
        x |= x >> 1; x |= x >> 2; x |= x >> 4; x |= x >> 8; x |= x >> 16; x++;
        return (int)std::max(2u, x);
    }

    std::vector<float> buffer_;
    int channels_ = 2;
    int capacityFrames_ = 0;
    int mask_ = 0;
    std::atomic<int64_t> writeIndex_{0};
    std::atomic<int64_t> readIndex_{0};
    std::atomic<int> availableFrames_{0};
};

} // namespace dualaudio
