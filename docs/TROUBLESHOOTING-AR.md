# حل المشاكل

## البرنامج فتح بس مفيش نافذة

TunnelDesk بيكتب Startup errors في:

`%LOCALAPPDATA%\TunnelDesk\Logs\startup.log`

لو حصل خطأ في WPF startup المفروض يظهر MessageBox فيه نفس المسار.

## البورت 443 مشغول

الواجهة تعرض تحذير فيه اسم العملية وPID والمسار قبل أي تعديل.

- اضغط **Yes** لو انت متأكد إن العملية دي ممكن تتوقف؛ البرنامج هيوقفها وياخد البورت.
- اضغط **No** لو مش عايز توقف حاجة؛ التشغيل هيترفض من غير بورت بديل.
- لو العملية ظهرت كـ `svchost` أو `System` أو أي عملية نظامية محمية، البرنامج هيقول إنها محمية ولن يوقفها. ده مقصود عشان ما يتكسرش اتصال RDP أو شبكة Windows.
- لو البورت لسه مشغول بعد الإيقاف، اللوج هيكتب `Port 443 is still busy`.

## Connection refused

اتأكد إنك ضغطت **Start SSH on 443** وإن Status بيقول `Running on 0.0.0.0:443`. استخدم `127.0.0.1` من نفس الجهاز، أو IPv4 للجهاز من جهاز تاني. للاتصال من جهاز تاني اسمح بالمنفذ 443 في Windows Firewall للشبكة الموثوقة فقط؛ TunnelDesk مش بيعدّل الفايروول.

## فشل المصادقة

الحساب ثابت طول الجلسة وما بيتولّدش من جديد عند Start. انسخ الحساب من تبويب Account بعد Start، واستخدم Password auth (مش public key). لو وصلtek `Rejected SSH ClientPassword attempt` مع username قديم، معناها إنك بتستخدم حساب من لوج قديم أو نسخته قبل Start. اللوج هيوضّح محاولات الرفض.

## `echo:` من غير payload

ده معناه غالباً إن في forwarding بيقفل الاتجاهين بدري. الـ harness فيه سيناريوهات بتثبت partial reads و EOF نظيف عبر newline-framed echo.

## SOCKS مش شغال

TunnelDesk مش SOCKS server أصلاً. ما توصلش Browser أو NetMod على منفذ SSH كإنه SOCKS. استخدم رابط الحساب مع NetMod وخلّي NetMod يفتح `direct-tcpip` أو `tcpip-forward`.

## self-loop

لو NetMod وجّه الترافيك راجع لنفس listener بتاع TunnelDesk، البرنامج هيرفض القناة ويكتب `Rejected forwarding loop` في اللوج. غيّر الوجهة أو استخدم bind مختلف.

## مفيش نت رغم إن SSH شغال

من v1.0.7 السيرفر بيحل أسماء المواقع بنفسه (DNS client داخلي) وبيثبّت كل اتصال خارجي على **Primary NIC / Outbound Interface** باستخدام `IP_UNICAST_IF` + source address. لو الاتصال المثبّت فشل، القناة تقفل والترافيك ما يروحش للمسار التلقائي بتاع NetMod (مفيش `from 10.4.2.1` مثلًا).

افتح تبويب **Profile** واختار من `PRIMARY NIC / OUTBOUND INTERFACE`:
- سيبها `Automatic (primary internet NIC)` عشان البرنامج يختار كارت الإنترنت الحقيقي اللي عليه Default Gateway، ويتجاهل كروت `NetMod/TAP/Wintun/VPN/Virtual`.
- أو اختار كارت Ethernet/Wi-Fi يدويًا لو عندك أكتر من كارت. **ما تختارش كرت NetMod/VPN** إلا لو انت عارف اللي بتعمله.
- التغيير بيسري بعد ما تضغط **Start** تاني. اللوج هيكتب `Selected primary outbound interface: <name> (<ip>)` وهيوضّحOutbound NIC في ملخص الجلسة.

راجع اللوج:

- `Selected primary outbound interface: Ethernet (192.168.1.2)`: ده الكارت اللي كل القنوات هتطلع منه.
- `DNS <host> -> <ip> via <server>`: الحل نجح من السيرفر مباشرة.
- `Bound outbound connect ... failed; using the automatic route`: الكارت المختار مش قادر يفتح الاتصال؛ راجع كابل/واي فاي أو الـ DNS.
- `direct-tcpip <host>:<port> connected as <ip:port> from <local>`: القناة اتفتحت فعلًا على الإنترنت.
- `direct-tcpip <host>:<port> failed on <nic>`: الوجهة رفضت أو الاتصال المثبّت فشل؛ القناة دي بس تقفل والجلسة تفضل شغالة، والترافيك ما بيروحش لكرت NetMod.
- `direct-tcpip <host>:<port> closed; up=0 down=0; first close: client/remote`: القناة افتتحت بس مفيش بيانات اتبادلت. `client` يعني NetMod قفلها قبل ما يبعت payload؛ `remote` يعني الوجهة قفلت.

لو ظهر `10054` أو `ConnectionLost` بعد ما NetMod يبدأ VPN، تأكد إن الكارت المختار مش كرت NetMod، وجرّب Automatic تاني. التحذير في الواجهة بيوضّح إن اختبار SNI/zero-rated على نفس الـ ISP والجهاز قراره لشبكة الـ ISP مش TunnelDesk.

لو NetMod بيطلب `direct-tcpip` على `127.0.0.1:7300` ومفيش UDP gateway: راجع `UDP gateway listening on 127.0.0.1:7300`. لو لقيت `UDP gateway could not bind` فالبورت 7300 مشغول؛ اوقف البرنامج التاني واعمل Restart. لو لقيت `direct-tcpip to 127.0.0.1:7300 routed to the embedded UDP gateway` و`UDP gateway connection opened.` يبقى التوجيه والبروتوكول تمام والمشكلة في إعداد NetMod: فعّل UDPGW وخلي الـ host `127.0.0.1`. فصل NetMod المفاجئ بيتسجّل كـ Debug مش كخطأ؛ لو لقيت `UDP gateway session error.` يبقى فيه مشكلة بروتوكول حقيقية محتاج مراجعتها.

## TLS/SNI مش متصل

السيرفر بيقبل Raw SSH وTLS على نفس البورت. لو NetMod متضبط TLS/SNI، فعّل **Allow insecure certificates** (الشهادة self-signed). اللوج هيكتب `TLS/SNI negotiated for '<host>'` بعدنجاح الـ handshake. لو ظهر `Authentication failed because the platform does not support ephemeral keys`، حدّث لـ v1.0.3 أو أحدث (الشهادة بقت بتترجّح من PFX بمفتاح قابل للتخزين).

## إزالة التثبيت

من Apps & Features اختار TunnelDesk uninstall. المثبّت بيضيف uninstaller ويجب إنه ينضف ملفات البرنامج والاختصارات اللي عملها.
