# ربط NetMod بـ TunnelDesk (v1.0.7)

TunnelDesk شغّال على نفس الجهاز اللي عليه NetMod، أو على جهاز في نفس الشبكة. البرنامج مش درايفر، مش Transparent Proxy، ومفيش WFP. كمان مفيش OpenSSH أو PuTTY أو SOCKS port.

الجديد في v1.0.7: تقدر تختار **Primary NIC / Outbound Interface**. الوضع الافتراضي Auto بيختار كارت الإنترنت الحقيقي (اللي عليه Default Gateway) وبيتجاهل كروت NetMod/TAP/Wintun/VPN. لو الاتصال المثبّت على الكارت فشل، القناة تقفل والترافيك **ما يروحش** للمسار التلقائي بتاع NetMod — عشان كده مش هتلاقي connects طالعة من `10.4.2.1` مثلًا.

## 1) شغّل السيرفر

1. افتح `TunnelDesk.exe` واضغط **Start SSH on 443**.
2. Status هيقول `Running on 0.0.0.0:443`، واللوج هيكتب:
   - `Outbound interface: <name> (<IPv4>); DNS <server>; sockets use Any:0.`
   - `UDP gateway listening on 127.0.0.1:7300; DNS <server>; outbound interface automatic.`
   - `Active account (stable): ssh://...`
3. الحساب **ثابت طول الجلسة**. انسخه بعد Start. ما تستخدمش حساب قديم من لوج أو من نسخة قبل Start.

## 2) ضبط NetMod — الحالة المطلوبة (نفس الجهاز)

في تبويب **Account** انسخ **TLS/SNI profile** أو اضبط يدوياً:

| الحقل | القيمة |
|---|---|
| Protocol | `SSH` |
| Auth | `Password` |
| Host | `127.0.0.1` |
| Port | `443` |
| TLS / SNI | `ON` |
| SNI | اسم النطاق التعليمي اللي الموقع بيسمح بيه (مثال `edu.example.ir`) |
| Allow insecure / Trust all certificates | `ON` (الشهادة self-signed ومولّدة باسم الـ SNI نفسه) |
| UDPGW / UDP port | `7300` |
| UDPGW host | `127.0.0.1` |
| Username / Password | من الواجهة (أو من الرابط) |

الرابط المباشر للـ Raw SSH (من غير TLS):

```text
ssh://uXXXX_XXXX:pXXXXXX@127.0.0.1:443/#Local-SSH
```

السيرفر بيكتشف أول بايت: `0x16` يعني TLS ClientHello فيعمل handshake ويولّد شهادة باسم الـ SNI اللي NetMod بعته، وبعدها يمرّر SSH فوق الـ TLS. لو أول بايت `SSH-` يشتغل Raw SSH مباشرة. **مفيش بورت تاني ومفيش حقل بورت في الواجهة.**

## 3) ليه النت هيشتغل دلوقتي

- NetMod بيفتح `direct-tcpip` على `127.0.0.1:7300`. قبل كده مكنش فيه listener فكان بيطلع `No connection could be made because the target machine actively refused it`، فالـ DNS والـ QUIC/A كانوا بيفشلوا ومفيش نت.
- دلوقتي بوابة UDP مدمجة بترفع كل حزمة UDP جوّه قناة SSH، وترسّلها من socket على `Any:0` → Windows يختار الـ Wi-Fi / Ethernet / Hotspot الفعّال تلقائياً.
- استعلامات DNS لعناوين اللي مش قابلة للتوجيه (زي `192.168.1.1` بتاع الراوتر في شبكة الموبايل) بتتوجّه لـ DNS السيرفر تلقائياً، والرد بيرجع بنفس العنوان الأصلي اللي العميل طلبه.
- أي محاولة `direct-tcpip` ترجع لنفس listener على `443` أو للبوابة على `7300` بترفض وتُسجّل في اللوج، فمفيش Loop لما NetMod يكون على نفس الجهاز.

## 4) مراقبة

- Dashboard: UDP gateway state، عدّادات الحزم، عدد جلسات TLS، الـ tunnels النشطة والبايتات.
- Logs: `TLS/SNI negotiated for '<host>'`، `direct-tcpip to 127.0.0.1:7300 routed to the embedded UDP gateway`، `UDP gateway connection opened.` (فيها العنوان المطلوب والعنوان الفعلي)، وأي refused/loop.
- ملف اللوج الدائم: `%LOCALAPPDATA%\TunnelDesk\Logs\runtime.log`.

## ملاحظات مهمة

- لو `7300` مشغول، السيرفر يكتب warning ويكمل شغال؛ SSH هيشتغل بس UDP/AUDP هيكون غير متاح. البرنامج **ما يقتلش** أي عملية على 7300.
- الاتصال من جهاز تاني محتاج السماح بالمنفذ 443 في Windows Firewall للشبكة الموثوقة فقط. TunnelDesk نفسه مش بيضيف قاعدة فايروول.
- مفيش حاجة لأمر `ssh -D` ولا منفذ SOCKS5 زي `1080`. ما توجّهش Browser أو NetMod على منفذ TunnelDesk كإنه SOCKS.
- Stop بيقفل الـ listener والجلسات والـ UDP gateway من غير تعديل الراوت أو جدول Firewall.
