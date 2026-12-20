# Transport (LAN Companion Bridge)

This document defines the Windows-to-Android companion-bridge transport for DualAudio v1.

## Goals

- Low, stable latency on a local network (Wi‑Fi/Ethernet).
- Tolerate jitter and packet loss without blocking the Windows render pipeline.
- Keep control reliable and auditable; keep audio real-time.

## Ports (default)

| Purpose | Protocol | Default | Notes |
|---|---:|---:|---|
| Discovery (mDNS) | UDP multicast | 5353 | Standard mDNS. Service type: `_dualaudio._udp.local.` |
| Control | TCP + TLS 1.3 | 59110 | Length-prefixed protobuf `ControlEnvelope` / `ClockSyncEnvelope` |
| Audio data | QUIC datagrams (preferred) | 59111/UDP | One `AudioPacket` per datagram |
| Audio data fallback | UDP | 59111/UDP | Same `AudioPacket` framing when QUIC datagrams unavailable |
| Clock probe (optional) | UDP | 59112/UDP | Optional lightweight ping/pong if control channel is busy |

Ports are configurable; discovered values in `DiscoveryAnnounce` take precedence.

## Transport choice

### Preferred: QUIC (datagrams) for data + TLS/TCP for control
- **Control (TCP+TLS):** reliable, ordered, easy to inspect/debug. Used for pairing, capability exchange, start/stop, calibration, heartbeats, stats.
- **Data (QUIC datagrams):** carries `AudioPacket` datagrams with encryption and congestion-aware connection management. Preferred when both peers support `FEATURE_FLAG_QUIC_DATA`.

### Fallback: UDP + Opus for data
- Use when QUIC datagrams are not supported on the Android/runtime path.
- Payload is encrypted at the session layer (see `security.md`) or sent inside DTLS record layer (implementation choice); packet header remains protobuf.

### Why not TCP for audio
TCP head-of-line blocking causes audible stalls under Wi‑Fi loss. Audio uses datagrams with bounded jitter buffering.

## MTU / packetization

- Assume IPv4 LAN MTU 1500 bytes unless path MTU is known.
- Target max UDP/QUIC datagram payload: **1200 bytes** (safe across common LAN/Wi‑Fi/VPN overhead).
- Audio frame sizing:
  - 48 kHz, stereo, 20 ms = 960 samples/channel = 1920 samples/frame.
  - PCM16 stereo payload: 3840 bytes (too large) -> **do not use raw PCM16 over UDP** except local debug with fragmentation avoided by smaller frames.
  - PCM float32 stereo payload: 7680 bytes (too large for datagram).
  - **Recommended default:** Opus, 48 kHz stereo, 20 ms frames, 64–128 kbps target (typical 160–320 bytes payload), sequence/timestamp in header.
- For PCM modes on LAN, use smaller frames (e.g. 5 ms / 240 samples) or stream over reliable QUIC streams only for debugging.

## Packet-loss policy

- **No retransmit** for audio datagrams (real-time).
- Receiver uses a jitter buffer (default target 80–120 ms Android wired, 120–200 ms Android BT/Wi‑Fi variance).
- Loss handling:
  - 1 missing packet: Opus PLC (decoder concealment) / fade previous frame for PCM.
  - >2 consecutive missing packets: fade to silence over 10–20 ms, mark discontinuity, resync to target buffer.
  - Late packets (arrive after playout deadline): drop and count as loss.
  - Duplicate/reordered packets: discard by `sequence`.
- Sender pacing: constant frame cadence from capture clock (20 ms). Do not burst on recovery.
- Congestion signal: if sustained loss/RTT inflation is detected, sender may reduce Opus bitrate or increase frame size (e.g. 20 ms -> 40 ms) only after control negotiation.

## QoS / LAN notes

- Prefer 5 GHz Wi‑Fi / Ethernet. Mark sockets DSCP CS4/46 where permitted (best effort).
- Disable Nagle on control TCP (small messages). Keep-alive every 2 s.
- Discovery is informational; pairing/control endpoint from QR/manual entry is authoritative.
