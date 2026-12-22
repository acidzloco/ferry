# LAN discovery (mDNS `_ferry._tcp`) — design (v0.13)

Status: PC side implemented (v0.13): `Ferry.Core/Discovery` + `LanDiscovery` in AppServices + "Found on your network"
strip on the Sites page. Phone side (Ferry.Mobile) pending. · 2026-12-22 · scope: IPv4 first, no external packages

## What it is for

Owner has Ferry on the PC and on the phone. Typing `192.168.x.y` is the one step that breaks when
DHCP moves the address. This adds a small mDNS/DNS-SD responder + browser so the phone (and a second
PC) can find hosts on the same LAN. **PS5 stays manual** — it has no Ferry agent.

## What it is not

- Not an authorization: a discovered entry only pre-fills Name/host/port in the site editor. The
  first connect still pins the host certificate (and the screen fingerprint) and fails on mismatch.
  Discovery never skips login, trusted-network rules or `AllowedDevices`.
- No external dependency (no `Makaretu.Dns` etc.): a small DNS wire codec in `Ferry.Core/Discovery`.

## Service definition

| Record | Value |
|---|---|
| Service type | `_ferry._tcp.local` |
| Instance | `<host name>._ferry._tcp.local` (host name from the app settings, DNS labels sanitized: ≤ 63 bytes, spaces → `-`, duplicates get `-2`) |
| SRV target | `<hostname>.local` (e.g. `desktop-lsb2p2g.local`), port = FTP port (default 2121) |
| TXT | `v=1`, `id=<DeviceId canonical form>` (ADR 0001), `ftp=<port>`, `screen=<port>` (`0` when the host does not share), `name=<display name>` (UTF-8, ≤ 64 bytes) |
| A | the host's IPv4 address(es) on the interface the announcement goes out |
| TTL | 120 s PTR/SRV/TXT, 120 s A; announce at start, repeat at half TTL, goodbye (TTL 0) on stop |

## Wire codec (`Ferry.Core/Discovery`)

- `MdnsMessage` (header + questions + answers/authorities/additionals), `DnsName` (label list,
  case-insensitive compare, compression pointers on read, no compression on write first cut).
- `MdnsRecord` kinds: PTR (12), TXT (16), A (1), SRV (33); AA on responses, cache-flush bit on
  unique records (SRV/TXT/A). Queries with QTYPE PTR + QCLASS IN and the QU bit (unicast reply OK).
- Bounds-checked parsing: a packet that doesn't parse is dropped, never throws out of the socket
  loop (fuzz-style tests with truncated packets).

## Transport seam

`IMdnsTransport` (`Send(ReadOnlyMemory<byte>)`, `event Action<ReceivedPacket> Received`) with two
implementations: `UdpMdnsTransport` (multicast 224.0.0.251:5353, join on every up IPv4 interface
with a default route or LAN address, TTL 255 on send, loopback echo accepted) and an in-memory fake
for tests. Responder + browser logic live above the seam so tests need no sockets.

## Browse + UI

- `MdnsBrowser` answers questions from a responder once, then refreshes: sends PTR query at start,
  every 30 s, and on demand; collects PTR → SRV → TXT → A and publishes `IReadOnlyList<DiscoveredHost>`
  (`Name`, `Host`, `FtpPort`, `ScreenPort`, `DeviceId`, `Addresses`, `LastSeen`); entries expire when
  `LastSeen` is older than 3× TTL.
- PC: Sites page gets a "Found on your network" strip (only when entries exist) → tapping one opens
  the site editor pre-filled (Name, host, FTP port; kind PC). No site is created without the OK.
- Phone: same list on the Sites page of `Ferry.Mobile`; adding makes a normal site.
- Both: own host excluded (compare DeviceId with the local `DeviceIdentity` id).

## Out of scope

IPv6, DNS-SD wide-area/DNS push, TXT `path=`, advertising the phone as a host, SRV port switch for
SFTP (TXT `ftp` says which port; the site editor still picks the protocol), wake-on-LAN.

## Tests

Codec round-trip + compressed-name parse + truncated-packet rejection; responder answers PTR query
with PTR/SRV/TXT/A and includes the TXT ids; goodbye has TTL 0; browser assembles one host from a
packet set and expires it after TTL; own id filtered; instance-name sanitizing and `-2` suffix.
