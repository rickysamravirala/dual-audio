# DualAudio Protocol Versioning

This folder (`shared-protocol/`) is the source of truth for the Windows-to-Android companion bridge contract.

## Semantic version

The wire contract uses semantic versioning: **MAJOR.MINOR.PATCH** (`ProtocolVersion` in schemas).

- **MAJOR**: breaking wire/behavior change. Endpoints MUST reject incompatible majors unless an explicit compatibility shim exists.
- **MINOR**: backward-compatible capability/field addition. Older endpoints may ignore unknown fields/flags.
- **PATCH**: clarifications, docs, test vectors, or non-wire fixes.

Current version: **1.2.3** (schema package `dualaudio.protocol.v1`).

## Compatibility rules

1. **Field numbers are immutable.** Never reuse or repurpose a field number.
2. **Additive only in v1.x.** New fields must be optional with safe defaults; unknown fields must be ignored.
3. **No enum renumbering.** Existing enum numeric values are stable. New values may be appended.
4. **Feature flags gate behavior.** New capabilities must be advertised in `CapabilitySet.feature_flags` and negotiated before use.
5. **Unknown codecs/flags:** receivers must fail gracefully (reject via control `ErrorNotice` / `StartStream` rejection), not crash.
6. **Control-plane messages** are protobuf envelopes (`ControlEnvelope`, `ClockSyncEnvelope`) and may be length-prefixed when sent over stream transports.
7. **Audio data-plane packets** are one `AudioPacket` per QUIC datagram/UDP datagram. Receivers must tolerate loss, duplication, and reordering by `sequence`.
8. **Golden vectors:** changes to schema field meaning require updated test vectors and a version bump (PATCH for docs/fixtures only; MINOR for additive field; MAJOR for breaking).

## Schema evolution checklist

- [ ] Update `.proto` files under `shared-protocol/schemas/`.
- [ ] Bump `ProtocolVersion` defaults/constants in docs/examples as needed.
- [ ] Update/add fixtures under `shared-protocol/test-vectors/`.
- [ ] Run `scripts/protocol/verify.ps1` (schema compile + drift check).
- [ ] Regenerate bindings with `scripts/protocol/generate.ps1`.
- [ ] Update docs (`transport.md`, `clock-sync.md`, `latency-budget.md`, `security.md`) when behavior changes.
