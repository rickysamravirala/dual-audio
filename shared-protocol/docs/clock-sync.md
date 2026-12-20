# Clock Sync & Drift Correction

This document defines how the Android receiver aligns to the Windows sender clock.

## Problem

Windows capture/render and Android playback run on independent hardware clocks. Even small ppm differences cause buffer under/overruns over time. Wi‑Fi adds jitter; Bluetooth adds variable endpoint latency on the Android side.

## Clock domains

- **Sender media timestamp (`AudioPacket.header.sender_timestamp_us`)**: monotonic sender clock, microseconds, increments by frame samples.
- **Control timestamps**: unix ms for diagnostics; monotonic microseconds (`*_mono_us`) for RTT/offset math.
- **Receiver playback clock**: local monotonic clock / audio callback cadence.

## RTT / offset estimation (NTP-style four timestamps)

For each ping/pong exchange (`ClockPing`/`ClockPong`):

- `t1`: sender send (mono us)
- `t2`: receiver receive (mono us)
- `t3`: receiver send (mono us)
- `t4`: sender receive (mono us, recorded locally when pong arrives)

Compute:
- `rtt = (t4 - t1) - (t3 - t2)`
- `offset = ((t2 - t1) + (t3 - t4)) / 2`  (receiver_minus_sender)

Rules:
- Send probes every 1 s (or 5 s steady-state) and on stream start/resume.
- Keep a rolling window (last 8–16 samples). Discard outliers (top RTT quartile) before estimating offset.
- Use median offset and minimum RTT from the filtered window.
- Reset estimator after discontinuity, route change, or network change.

## Jitter buffer mapping

- Convert incoming `sender_timestamp_us` to receiver timeline using filtered offset.
- Maintain target buffer depth (default 120 ms; configurable per mode).
- Buffer depth error: `error_ms = actual_depth_ms - target_depth_ms`.

## Slew-limited playback-rate drift correction

The receiver MUST NOT hard-jump playback rate. It applies a small slew-limited ratio:

- Nominal ratio: `1.0`
- Correction range: `±0.5%` (clamp)
- Slew limit: `<= 0.1% per second` (max ratio delta)
- Controller: PI on buffer depth error (same shape as Windows engine)
  - positive error (buffer too deep) => ratio > 1.0 (consume faster)
  - negative error (buffer too shallow) => ratio < 1.0 (consume slower)

Suggested defaults:
- `Kp = 0.00004 ratio/ms`
- `Ki = 0.000002 ratio/(ms*s)`
- integral clamp = `5000 ms*s`

## Discontinuity policy

Trigger resync when:
- sequence gap > 3 frames, or
- timestamp jump > 200 ms, or
- buffer underrun/overrun beyond bounds.

Resync actions:
1. Fade out/in 5–20 ms.
2. Recenter buffer to target depth.
3. Reset ratio to 1.0 and clear controller integral.
4. Keep last good offset estimate unless RTT/outlier check fails.

## Calibration

`CALIBRATION_MODE_TONE_PULSE` / manual clap: sender emits a pulse marker; user/receiver reports perceived offset. Result is stored as static endpoint offset (does not replace continuous drift correction).
