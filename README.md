# TunnelDesk

تطبيق WPF مستقل على Windows يشغّل SSH2 server أصلي (RFC 4253) من داخل عملية TunnelDesk. مفيش OpenSSH أو PuTTY أو Python wrapper، ومفيش تبعية وقت تشغيل خارجية: مكتبات `Microsoft.DevTunnels.Ssh` و`Microsoft.DevTunnels.Ssh.Tcp` مدمجة جوه الـ single-file publish.

البرنامج هيولّد حساب SSH قياسي يشتغل مع NetMod على نفس الجهاز:

```text
ssh://uXXXX_XXXX:pXXXXXX@<HOST>:<PORT>/#Local-SSH
```

الواجهة فيها Start/Stop، اختيار الربط (`127.0.0.1` / `0.0.0.0` / LAN IPv4)، أزرار نسخ للحساب واسم المستخدم والباسوورد، عدّادات للـ tunnels والبايتات، ولوج console مكتوب في `%LOCALAPPDATA%\TunnelDesk\Logs`.

## التشغيل السريع

```powershell
dotnet restore TunnelDesk.sln
dotnet build TunnelDesk.sln -c Release --no-restore
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release --no-build
dotnet publish src/TunnelDesk.App/TunnelDesk.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/portable
```

## القدرات

- Password auth بمقارنة ثابتة الزمن (fixed-time).
- `direct-tcpip` و`tcpip-forward` عبر `PortForwardingService`.
- LoopGuard يرفض أي forwarding يرجع لنفس listener بتاع TunnelDesk.
- Host key ثابت محفوظ بصلاحيات مستخدم Windows الحالي فقط.
- معالجة EOF، partial reads، وعدّ بايتات بعد نجاح الكتابة.

## الحدود

TunnelDesk سيرفر SSH وليس SOCKS server. مفيش منفذ SOCKS5 أو Proxy UI. NetMod لازم يتعامل مع الرابط بصيغة SSH، ويستخدم `direct-tcpip` أو `tcpip-forward`. ربط `0.0.0.0`/LAN بيفتح المنفذ على الشبكة، فافتح Windows Firewall للشبكات الموثوقة بس.

## الإصدار

الإصدار الحقيقي بيتعمل لما يتدفع tag `v<semver>` و workflow الخاص بـ Windows ينجح ويرفع الـ artifacts والـ checksums. الدليل الكامل في `docs/RELEASE.md`، ودليل NetMod في `docs/NETMOD-AR.md`.
