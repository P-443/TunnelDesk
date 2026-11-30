# Architecture

TunnelDesk is split into three layers:

1. `TunnelDesk.Core` owns the native SSH2 server, credentials, persistent host key, loop detection, port forwarding, metrics, logs, the fixed `0.0.0.0:443` endpoint, LAN account hosts, and Windows port-owner resolution/release. The SSH engine is embedded managed C# (`Microsoft.DevTunnels.Ssh` + `.Tcp`); no external process is started at runtime.
2. `TunnelDesk.App` is the WPF shell. It renders a NetMod-inspired dark UI with Dashboard/Account/Logs navigation, copy buttons for every credential field, fixed-port start/stop, and the port-confirmation dialog. It writes startup/runtime logs under `%LOCALAPPDATA%\TunnelDesk\Logs`.
3. Packaging and release scripts consume the built app; they are never runtime dependencies.

The server opens a real `TcpListener` on `0.0.0.0:443`, loads an RSA host key from `HostKeyStore`, accepts only password auth, and attaches `GuardedPortForwardingService` for `direct-tcpip` and `tcpip-forward`. That service applies `LoopGuard` before opening outbound channels and wraps forwarded streams with byte counters.

Before starting, the app resolves a listener's owner through `GetExtendedTcpTable` (IPv4 and IPv6), shows the process name/PID/path, and only stops it after explicit confirmation. Critical Windows processes and the app itself are protected; no fallback port is used.

Forwarded streams preserve partial reads and clean EOF. A lease is released when the forwarded connection closes, so `ActiveTunnelCount` returns to zero. The library cancels the reverse direction when one side reaches EOF, so the harness uses newline-framed echo responses to verify partial reads and clean shutdown without relying on TCP half-close.

Stopping the server cancels the accept loop, closes all SSH sessions, disposes forwarders, and leaves routes and firewall rules untouched.
