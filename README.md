# TunnelDesk

TunnelDesk is a package-free .NET 8 desktop tunneling server. It exposes a deliberately narrow SSH-style surface for password-authenticated TCP forwarding and a WPF UI for starting, stopping, copying session credentials, viewing logs, and watching byte counters.

> Dynamic SOCKS remains client-side behavior. NetMod, OpenSSH, or another client opens one `direct-tcpip`-style channel per destination; TunnelDesk does not run a SOCKS listener.

## Build, test, and publish

```bash
dotnet build TunnelDesk.sln -c Release
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release
dotnet publish src/TunnelDesk.App/TunnelDesk.App.csproj -c Release -p:PublishProfile=win-x64
```

The publish profile targets `win-x64`, is self-contained, uses single-file publish, and does not bundle OpenSSH, PuTTY, Python, FxSsh, or any NuGet package dependency.

## Operation

1. Run `TunnelDesk.exe` from the publish output on Windows.
2. Keep the default `127.0.0.1` binding for same-machine clients.
3. Press **Start** and copy the displayed host, port, username, and generated password.
4. Configure your SSH-capable client with those values.
5. Press **Stop** to close the TCP listener, sessions, and remote-forward listeners.

To expose TunnelDesk to LAN, hotspot, or ICS clients, select `0.0.0.0` or a specific interface and manually permit the selected TCP port through Windows Firewall. The app intentionally does not create persistent firewall rules.

## Supported protocol surface

- Password authentication only.
- Direct TCP forwarding.
- Remote TCP forwarding with cancellation.
- Bounded frame sizes, channel counts, and connection accounting.
- Structured logs without password or private-key material.

Unsupported requests such as shell, exec, PTY, SFTP, agent forwarding, and arbitrary subsystem requests are rejected by design.
