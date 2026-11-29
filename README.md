# TunnelDesk

TunnelDesk is a Windows desktop SSH forwarding boundary for direct `direct-tcpip` and remote `tcpip-forward` style tunnels. The reusable core is independent of WPF; the WPF shell owns startup visibility, credential display, logs, and operator instructions.

## Quick start

```powershell
dotnet restore TunnelDesk.sln
dotnet build TunnelDesk.sln -c Release -p:EnableWindowsTargeting=true --no-restore
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release --no-build
```

Publish a portable Windows executable:

```powershell
dotnet publish src/TunnelDesk.App/TunnelDesk.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableWindowsTargeting=true --no-restore -o artifacts/portable
```

## SOCKS5 boundary

TunnelDesk listens as an SSH server boundary. It does **not** run a SOCKS5 server. Create SOCKS5 on the client side with OpenSSH, for example:

```powershell
ssh -N -D 127.0.0.1:1080 tunneldesk@127.0.0.1 -p 2222
```

Then point browsers or NetMod-style tools at `127.0.0.1:1080`.

## Release status

A GitHub Release is only real after a maintainer pushes a validated `v<semver>` tag and the Windows workflow succeeds with uploaded checksums. If Actions or `contents: write` is disabled, that is a release blocker rather than a published release.
