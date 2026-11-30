# Release procedure

## Local validation

```powershell
dotnet restore TunnelDesk.sln
dotnet build TunnelDesk.sln -c Release --no-restore
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release --no-build
```

On Windows with Inno Setup installed:

```powershell
powershell -File scripts/Build-Release.ps1 -Version 1.0.2
powershell -File scripts/Test-WindowsArtifacts.ps1
```

`Build-Release.ps1` publishes the self-contained single-file exe, zips it, compiles `installer/TunnelDesk.iss`, and writes `artifacts/package/SHA256SUMS.txt`.

`Test-WindowsArtifacts.ps1` now also checks the UI tree: Dashboard must show `0.0.0.0:443`, the three navigation items must exist, and the Account tab's URL must end with `:443/#Local-SSH`. That guards the fixed-port NetMod flow in both portable and installed builds.

## Tagged release

1. Confirm GitHub Actions is enabled and the workflow has `contents: write`.
2. Push a validated tag such as `v1.0.2`.
3. Wait for restore, build, the twelve-scenario harness, publish, package, Windows smoke test, and checksum generation to pass.
4. Create the GitHub Release and upload `TunnelDesk.exe`, `TunnelDesk-portable-win-x64.zip`, `TunnelDesk-Setup-x64.exe`, and `SHA256SUMS.txt`.
5. Confirm every asset matches `SHA256SUMS.txt`.

Manual workflow runs validate artifacts only; they do not publish a release.
