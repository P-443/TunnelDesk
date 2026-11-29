# Architecture

TunnelDesk is split into three layers:

1. `TunnelDesk.Core` contains contracts, credential and host-key storage, session ownership, loop detection, listeners, and duplex stream pumping.
2. `TunnelDesk.App` is a WPF shell. It starts the server, displays credentials, explains client-side SOCKS5, and writes startup/runtime logs under `%LOCALAPPDATA%\TunnelDesk\Logs`.
3. Packaging and release scripts consume the built app; they are never runtime dependencies.

Forwarding code treats SSH EOF and TCP half-close separately. Each pump direction awaits read/write/flush, records bytes only after successful writes, and half-closes only the destination write side so pending reverse data can still return.

Sessions own remote-forward listeners. Stopping a session disposes those listeners before session shutdown completes, preventing leaked `forwarded-tcpip` paths.
