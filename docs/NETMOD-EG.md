# تشغيل TunnelDesk مع NetMod على نفس جهاز ويندوز

الخطوات دي باللهجة المصرية عشان تستخدم TunnelDesk مع NetMod على نفس الكمبيوتر.

## الإعداد الآمن الافتراضي

1. افتح `TunnelDesk.exe`.
2. سيب bind address على `127.0.0.1` لو NetMod شغال على نفس الجهاز.
3. دوس **Start**.
4. انسخ `Host/IP` و `Port` و `Username` و `Password` من الأزرار اللي في الواجهة.
5. في NetMod، اختار إعداد SSH/SOCKS وحط البيانات اللي TunnelDesk عرضها.
6. SOCKS5 بيكون من ناحية العميل: NetMod هو اللي بياخد طلب SOCKS ويفتح قناة لكل وجهة.

## منع اللفات routing loops

لو نسخة NetMod عندك فيها اختيار exclusions، استبعد `TunnelDesk.exe` من التوجيه. ده مهم عشان NetMod ما يوجّهش اتصال TunnelDesk نفسه راجع لنفس السيرفر.

TunnelDesk كمان بيرفض أي محاولة توصل على بورت السيرفر نفسه أو listeners محلية متتبعة، وبيكتب log واضح بدل ما يحصل deadlock أو recursion.

## فتحه للشبكة أو Hotspot أو ICS

- لو هتستخدم جهاز تاني على Wi-Fi/Ethernet/Hotspot/ICS، اختار `0.0.0.0` أو IP كارت الشبكة بدل `127.0.0.1`.
- افتح بورت TunnelDesk في Windows Firewall يدويًا على جهاز الاختبار.
- TunnelDesk مش بيعمل firewall rule دايم ومش بيكسر سياسات ويندوز أو WFP أو ICS.

## اختيار outbound source

لو عندك أكتر من كارت شبكة، ممكن تكتب IP في خانة outbound source عشان الاتصالات الخارجة تطلع من واجهة معينة. لو العنوان مش موجود على الجهاز أو سياسة ويندوز رفضته، هتشوف خطأ bind/connect في logs.

## تشخيص المشاكل

- لو الاتصال من NetMod فشل فورًا: راجع الباسورد والبورت.
- لو LAN مش شايف السيرفر: راجع إنك مش رابط على `127.0.0.1` وراجع Firewall.
- لو فيه بطء أو loop: استبعد `TunnelDesk.exe` من NetMod وجرب توصل لهدف عادي مش بورت TunnelDesk.
- اختبر كل سيناريو لوحده: Wi-Fi، Ethernet، Mobile Hotspot، و ICS؛ أي block من ويندوز أو الشبكة اكتبه كبيئة اختبار، مش كفشل من TunnelDesk.
