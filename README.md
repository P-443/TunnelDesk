# TunnelDesk

تطبيق WPF مستقل على Windows يشغّل SSH2 server أصلي (RFC 4253) من داخل عملية TunnelDesk. مفيش OpenSSH أو PuTTY أو Python wrapper، ومفيش تبعية وقت تشغيل خارجية: مكتبات `Microsoft.DevTunnels.Ssh` و`Microsoft.DevTunnels.Ssh.Tcp` مدمجة جوه الـ single-file publish.

السيرفر ثابت على `0.0.0.0:443` عشان NetMod يقدر يتصل من نفس الجهاز عبر `127.0.0.1` ومن جهاز تاني عبر أي IPv4 للجهاز. الواجهة دارك مود أسود قوي، وفيها Start/Stop، اختيار الـ host في رابط الحساب، أزرار نسخ لكل البيانات، ودليل ربط NetMod، ولوج في `%LOCALAPPDATA%\TunnelDesk\Logs`.

```text
ssh://uXXXX_XXXX:pXXXXXX@<HOST>:443/#Local-SSH
```

لو البورت 443 مشغول، البرنامج يعرض تحذير فيه اسم العملية وPID والمسار. لو وافقت يوقف العملية وياخد البورت؛ لو رفضت أو العملية نظامية محمية، هيظهر سبب واضح ومفيش بورت بديل.

## التشغيل السريع

```powershell
dotnet restore TunnelDesk.sln
dotnet build TunnelDesk.sln -c Release --no-restore
dotnet run --project tests/TunnelDesk.Core.Tests/TunnelDesk.Core.Tests.csproj -c Release --no-build
dotnet publish src/TunnelDesk.App/TunnelDesk.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/portable
```

## القدرات

- Password auth بمقارنة ثابتة الزمن (fixed-time)، والحساب ثابت طول الجلسة (ما يتغيّرش فجأة عند Start).
- `direct-tcpip` و`tcpip-forward` عبر `GuardedPortForwardingService`.
- `443` بيقبل Raw SSH وTLS/SNI بالكشف التلقائي، بشهادة self-signed مولّدة باسم الـ SNI المطلوب.
- UDP gateway مدمج على `127.0.0.1:7300` ببروتوكول badvpn PacketProto، مع DNS override وتوجيه صادر مثبّت على **Primary NIC / Outbound Interface**. الوضع التلقائي يختار كارت الإنترنت الحقيقي ويتجاهل NetMod/TAP/Wintun/VPN.
- DNS client داخلي للسيرفر، فحل أسماء المواقع ما بيعتمدش على resolver الـ VPN المحلي.
- تثبيت TCP وUDP على الواجهة الفعلية بـ `IP_UNICAST_IF` + source address، عشان ترافيك السيرفر ما يرجعش لنفسه.
- LoopGuard يرفض أي forwarding يرجع لنفس listener بتاع TunnelDesk أو للـ UDP gateway.
- Host key ثابت محفوظ بصلاحيات مستخدم Windows الحالي فقط.
- معالجة EOF وpartial reads، وعدّ بايتات داخلي للّوج بدون widgets في الواجهة.
- كشف صاحب البورت 443 وإيقافه بعد تأكيد المستخدم، مع حماية عمليات Windows الحرجة.

## الحدود

TunnelDesk سيرفر SSH وليس SOCKS server. مفيش منفذ SOCKS5 أو Proxy UI. NetMod لازم يتعامل مع الرابط بصيغة SSH، ويستخدم `direct-tcpip` أو `tcpip-forward`. الاستماع على `0.0.0.0` بيفتح المنفذ على الشبكة، فاسمح بـ Windows Firewall للشبكات الموثوقة بس. البرنامج مش بيعدّل الراوت أو قواعد الفايروول.

## الإصدار

الإصدار الحقيقي بيتعمل لما يتدفع tag `v<semver>` و workflow الخاص بـ Windows ينجح ويرفع الـ artifacts والـ checksums. الدليل الكامل في `docs/RELEASE.md`، ودليل NetMod في `docs/NETMOD-AR.md`.
