# Latency Budget

Targets are end-to-end perceived latency/alignment budgets for DualAudio modes. Values are design targets for v1; actual values depend on endpoint drivers and network conditions.

## Definitions

- **Capture/engine buffer (Windows):** WASAPI capture + fan-out queueing.
- **Per-endpoint render buffer (Windows):** WASAPI shared-mode buffer + safety queue.
- **Network/bridge:** encode + packetize + Wi‑Fi jitter buffer + decode.
- **BT link:** A2DP/LE Audio controller + headset buffering (outside app control, variable).
- **Alignment offset:** manual/static delay applied to the faster path.

## Mode budgets

| Mode | Path | Target (typical) | Max acceptable | Notes |
|---|---|---:|---:|---|
| Windows + Windows (wired + wired) | Capture -> queue -> 2 local renders | 30–80 ms | 120 ms | Lowest latency; drift correction still required. |
| Windows + Windows (wired + Bluetooth) | Same, BT endpoint slower | 120–220 ms (aligned to BT) | 300 ms | Delay wired endpoint by measured BT offset. |
| Windows + Android (receiver on wired/speaker) | Capture -> Opus/QUIC -> Android jitter -> local output | 80–150 ms | 220 ms | LAN Wi‑Fi; 20 ms frames; 80–120 ms jitter target. |
| Windows + Android (receiver to Android BT) | Bridge + Android local BT | 180–320 ms | 450 ms | Android BT stack adds variable latency; user calibration recommended. |
| Windows + Windows (both Bluetooth) | 2 BT endpoints | 150–260 ms | 350 ms | Hardest to align; independent BT retransmit behavior. |

## Component budget (typical)

| Component | Wired/local | Windows BT | Android wired | Android BT |
|---|---:|---:|---:|---:|
| WASAPI capture buffer | 10–20 ms | 10–20 ms | 10–20 ms | 10–20 ms |
| Engine/fan-out queue | 5–15 ms | 5–15 ms | 5–15 ms | 5–15 ms |
| Opus encode + packetize | 0 ms (local only) | 0 ms | 5–25 ms | 5–25 ms |
| Network + jitter buffer | 0 ms | 0 ms | 40–120 ms | 40–120 ms |
| Decode/playout | 0–5 ms | 0–5 ms | 5–15 ms | 5–15 ms |
| Local endpoint buffer | 10–30 ms | 20–40 ms | 10–30 ms | 20–40 ms |
| BT link (external) | 0 ms | 80–180 ms | 0 ms | 100–220 ms |
| **Total (typical)** | **25–70 ms** | **115–260 ms** | **75–225 ms** | **185–455 ms** |

## Alignment rule

When mirroring to two outputs, align to the slowest path:
- `effective_delay_fast = max_latency_path - fast_path_latency + manual_trim`
- Manual trim range: `-500..+500 ms` (UI); default 0 on slow path.

## Measurement

- Report RTT, jitter depth, drift ppm, underruns/overruns per endpoint.
- Calibration pulse: emit short click every 1 s; user adjusts offset until clicks coincide.
- Acceptance test: no audible drift/desync after 30 minutes; queue depth stays within configured bounds.
