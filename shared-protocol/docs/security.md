# Security (LAN Pairing & Trust)

DualAudio companion bridge is designed for local-network use. It prioritizes simple, explicit pairing and encrypted transport while assuming the LAN may be untrusted (guest Wi‑Fi, shared apartment).

## Threat model (v1 scope)

Protect against:
- Passive eavesdropping on LAN.
- Accidental connection to wrong device.
- Unauthorized stream/control injection from other LAN clients.

Out of scope for v1:
- Internet-exposed relay.
- Strong multi-user authorization/roles beyond pairing.
- DRM/content protection.

## Pairing

### mDNS discovery (bootstrap only)
- Windows source advertises `_dualaudio._udp.local.` with instance name, ports, device ID/name, protocol version, and feature flags.
- mDNS is unauthenticated and spoofable; discovery data is never trusted for security decisions.

### QR pairing (preferred)
- Windows displays a QR containing: `protocol version`, `host`, `control port`, `pairing_id`, `session nonce`, and `key fingerprint`.
- Android scans QR and connects to control port.
- User confirms device name/fingerprint match on both sides.

### PIN fallback
- If QR unavailable, show 6-digit one-time PIN on source; receiver enters PIN.
- PIN is used only for pairing confirmation, not as long-term secret.

## Key exchange / encryption

- **Control channel:** TCP + TLS 1.3.
  - Preferred: ephemeral key exchange (X25519/ECDHE) with a locally generated pairing certificate/key pair pinned after first successful pairing (TOFU + explicit user confirmation).
  - Certificate fingerprint is shown in UI/QR and stored in local trusted-peer record.
- **Audio data channel (QUIC):** QUIC TLS 1.3 encryption using the same trusted-peer identity/pinning model.
- **Audio data channel (UDP fallback):** DTLS 1.2+ or an application-layer session key derived during TLS control handshake (implementation must document choice); no plaintext audio on LAN.

## Session/auth rules

- `session_token` is issued after successful pairing and required in control envelopes.
- Tokens expire on stop/disconnect and are rotated per session.
- Reject mismatched `ProtocolVersion.major` and missing required feature flags.
- Rate-limit pairing attempts and PIN guesses.

## LAN trust boundaries

- Bind listeners to LAN interfaces only; never expose to WAN by default.
- Do not auto-pair based solely on mDNS.
- Store only minimal trusted-peer metadata (device ID, name, key fingerprint, last seen).
- Provide "Forget device" to revoke trust.
- Log pairing/security events locally (no audio payloads, no secrets).

## Privacy

- Audio is streamed only after explicit user action (Start).
- Discovery announces device metadata only (name/model/capabilities), not media content.
- Diagnostics/stats may include counters/timing but must not include raw audio.
