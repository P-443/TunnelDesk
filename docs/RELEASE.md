# Release procedure

## Local validation

```powershell
dotnet restore TunnelDesk.sln
dotnet build TunnelDesk.sln -c Release -p:EnableWindowsTargeting=true --no-restore
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release --no-build
dotnet publish src/TunnelDesk.App/TunnelDesk.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableWindowsTargeting=true --no-restore -o artifacts/portable
```

On Windows with Inno Setup on PATH:

```powershell
pwsh -File scripts/Build-Release.ps1 -Version 1.0.0
pwsh -File scripts/Test-WindowsArtifacts.ps1
```

## Tagged release

1. Confirm GitHub Actions is enabled.
2. Confirm the release workflow can use `contents: write`.
3. Push a validated tag such as `v1.0.0`.
4. Wait for restore, build, eight-scenario harness, publish, package, Windows smoke test, and checksum generation to pass.
5. Confirm the GitHub Release is visible and every asset matches `SHA256SUMS.txt`.

Manual workflow runs validate artifacts only; they do not publish a release.
