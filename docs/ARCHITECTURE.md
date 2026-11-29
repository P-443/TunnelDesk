# TunnelDesk architecture

TunnelDesk has a one-way dependency from the Windows WPF application to a framework-only core library.

- `TunnelDesk.Core` owns settings contracts, generated session credentials, listener lifecycle, forwarding policy, socket pumping, metrics, logs, and the narrow SSH-style transport.
- `TunnelDesk.App` owns WPF, clipboard commands, dispatcher marshaling, non-secret JSON settings, and Windows host-key storage.
- `TunnelDesk.Core.Tests` is an executable console harness with no test-framework package. It drives the core over loopback TCP sockets and exits non-zero on failure.

The server accepts a client, sends an SSH identification string, authenticates one username/password pair, then dispatches direct and remote forwarding commands. Channel payloads are length-bounded and accounted in `TunnelMetrics`. `ConnectionPolicy` rejects recursive routes to the server endpoint or active forwarded listeners to avoid same-machine routing loops.

The core does not reference WPF, DPAPI, registry APIs, OpenSSH, PuTTY, Python, or any external package.
