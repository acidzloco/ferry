# ADR 0001 — Device ID = SHA-256 of the device's public key (SPKI DER, Base32)

- Status: accepted (documentation only; no code in v0.13)
- Date: 2026-12-22
- Owner: acidz

## Context

Every Ferry install that talks to the remote screen already has an ECDSA P-256 device key:
`DeviceIdentity` (`src/Ferry.Screen/Auth/DeviceIdentity.cs`) keeps the private key in the platform
secret store (DPAPI on Windows, Android Keystore on the phone) and exposes the public key as
SubjectPublicKeyInfo (SPKI) DER; `AllowedDevices` stores that key as Base64.

A name is not an identity (names repeat and can be renamed), and an IP address is not one either
(DHCP, VPNs, Tailscale). Something has to name a device across those changes — LAN discovery,
pairing records and logs all want a stable id that anyone holding only the public key can derive.

## Decision

**DeviceId = BASE32( SHA-256( SPKI DER ) )**

- **Bytes hashed**: exactly the DER `SubjectPublicKeyInfo` of the P-256 public key — the bytes
  `ECDsa.ExportSubjectPublicKeyInfo()` returns on .NET and the bytes the Android Keystore signer
  already sends (`KeystoreDeviceSigner`). Not the PEM/BASE64 text, not a re-encoded structure, and
  not the raw uncompressed EC point (`0x04 || X || Y`).
- **Hash**: SHA-256 (32 bytes).
- **Encoding**: RFC 4648 Base32, upper case, alphabet `A–Z 2–7`, no padding → 52 characters (the
  last character carries only the low 4 bits of the hash).
- **Canonical form**: the 52-character string. **Short form** for UI and logs: the first 8
  characters (display only; never compared, never stored as the key).
- **Comparison**: exact, case-sensitive equality on the canonical form. Input with other casing, or
  with padding, is not a valid DeviceId — normalize before it is ever compared.
- **Key type**: P-256 only (the existing code already refuses other key sizes).
- **Not an authenticator**: the proof of possession stays the existing P-256 signature over
  `nonce ‖ host fingerprint` (`ChannelBinding.SignedData`). A DeviceId identifies; it never grants.

## Test vector

Every platform's test must assert this vector (reproducible, secret-free: private key `d = 1`, so the
public point is the P-256 generator):

| What | Value |
|---|---|
| SPKI DER (91 bytes, hex) | `3059301306072a8648ce3d020106082a8648ce3d030107034200046b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c2964fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5` |
| SHA-256 (hex) | `5cd252fb0ce8932436faf8ccd1040981b89ee4ad6b9fe9e2a2b7e71aacb27cd3` |
| DeviceId (canonical) | `LTJFF6YM5CJSINX27DGNCBAJQG4J5ZFNNOP6TYVCW7TRVLFSPTJQ` |
| DeviceId (short form) | `LTJFF6YM` |

The DER above is a valid `id-ecPublicKey` / `prime256v1` SubjectPublicKeyInfo (verified with
`openssl pkey -pubin -inform DER`).

## Consequences

- When the code needs a DeviceId (LAN discovery identity, QR pairing record, MCP scoping logs), it
  computes it from `DeviceIdentity.PublicKey` / `AllowedDevices`' stored key — no new storage and
  no migration: nothing persisted today is keyed by a DeviceId.
- Rotating the device key yields a new DeviceId. That is intended — a new key is a new device.
- A display name remains separate: `AllowedDevices` keeps the stored name the host knows, and the
  approval dialog already shows it instead of the self-reported name.
