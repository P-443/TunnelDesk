# Changelog

## [1.0.8] - 2026-12-01

### Fixed
- Forwarded channels now dispose their SSH stream asynchronously so a peer disconnect cannot raise unobserved `AggregateException`s from fire-and-forget channel closes.
- Transport write failures wrapping `ObjectDisposedException` or nested aggregates are treated as per-channel closes instead of tearing down the SSH session.

### Added
- Opt-in live-app check that connects with the account printed by the running app and fetches a real HTTP response through `direct-tcpip`.

## [1.0.7] - 2026-12-01

### Fixed
- An explicit or auto-detected physical NIC no longer falls back to the system route when a pinned connect fails; the channel fails instead of leaking into a local VPN adapter such as NetMod (`10.4.2.1`).
- Bound connect attempts use a longer timeout and one retry on the selected NIC.
- Cancellation stack traces during client shutdown are logged as concise debug summaries.
- Zero-byte channel close logs now show which side closed first (`client` or `remote`).

## [1.0.6] - 2026-12-01

### Fixed
- A failed or reset outbound `direct-tcpip` target no longer tears down the parent SSH session; channel failures are isolated and logged as concise summaries.
- Peer disconnect noise (`10054`, `ConnectionLost`) is downgraded to debug summaries instead of noisy stack traces.
- Half-close/`0`-byte/read-write stream errors are handled per forwarded channel.

### Added
- Primary outbound NIC selection with auto-detection that prefers the active physical IPv4 gateway interface and excludes virtual/TAP/Wintun/NetMod/VPN adapters by default.
- UI selector for Primary NIC / Outbound Interface and a same-PC SNI/ISP warning.

## [1.0.5] - 2026-11-30

### Fixed
- `direct-tcpip` targets are resolved by TunnelDesk's own DNS client instead of the Windows resolver, so a same-machine VPN client can no longer hijack or loop hostname lookups.
- Outbound TCP and UDP sockets are pinned to the detected physical adapter with `IP_UNICAST_IF` and a bound source address, so tunneled traffic cannot be routed back into the SSH listener.
- Forwarded channels keep pumping after the channel-open call returns; a slow destination no longer stalls other channel opens.

### Changed
- New strong black UI: pure-black canvas, compact rail with active-state navigation, hero profile card, quick-copy actions and a NetMod connect guide.
- Removed the telemetry timer and packet/session counters from the interface; every displayed value stays copyable.

## [1.0.4] - 2026-11-30

### Added
- UDP gateway logs an `UDP gateway connection opened` line with the requested and effective endpoints, so NetMod UDP probes can be traced end to end.

### Fixed
- Forced client disconnects no longer appear as `Connection lost`, `SocketException (10054)` or `ObjectDisposedException: SshChannel` errors; they are recorded as debug-level disconnects.
- Stopping the UDP gateway while a client is connected no longer counts the listener socket reset as an error.

## [1.0.3] - 2026-11-30

### Added
- TLS/SNI auto-detection on port `443`: a TLS ClientHello gets a self-signed certificate matching the exact requested SNI, then SSH runs over TLS. Raw SSH banners keep working on the same port.
- Embedded badvpn-compatible UDP gateway on `127.0.0.1:7300` for DNS, UDP and games, started and stopped with the SSH server.
- Automatic outbound interface and DNS detection; UDP sockets use `Any:0` and TCP keeps using the Windows route table.
- Dashboard/Account controls for the UDP gateway state, packet counters, TLS session count and a copyable NetMod TLS/SNI profile.

### Changed
- The account is now fixed for the whole session instead of being regenerated on every Start.
- NetMod guide, release procedure and troubleshooting now cover TLS/SNI, UDPGW `7300` and loopback protection.

### Fixed
- NetMod no longer gets `connection refused` on `127.0.0.1:7300`, so DNS/UDP traffic has a working path.
- Loop targets back to `443` or `7300` are rejected and logged instead of creating a self-loop.

## [1.0.2] - 2026-11-30

### Added
- Native embedded SSH2 server on fixed `0.0.0.0:443`, guarded port takeover, dark NetMod-style UI, persistent host key and Windows release artifacts.
