# حل المشاكل

## البرنامج فتح بس مفيش نافذة

TunnelDesk بيكتب Startup errors في:

`%LOCALAPPDATA%\TunnelDesk\Logs\startup.log`

لو حصل خطأ في WPF startup المفروض يظهر MessageBox فيه نفس المسار.

## Connection refused

اتأكد إنك ضغطت **Start** وإن Status بيقول `Running`. لو اخترت `127.0.0.1`، استخدم `127.0.0.1` في الرابط مش IP بعيد. لو اخترت `0.0.0.0` أو LAN IPv4، اسمح بالمنفذ في Windows Firewall للشبكة الموثوقة فقط.

## فشل المصادقة

الباسوورد بيتولّد من جديد مع كل Start. انسخ الحساب من الواجهة بعد Start، واستخدم Password auth (مش public key). اللوج هيوضّح محاولات الرفض.

## `echo:` من غير payload

ده معناه غالباً إن في forwarding بيقفل الاتجاهين بدري. الـ harness فيه سيناريوهات بتثبت partial reads و EOF نظيف عبر newline-framed echo.

## SOCKS مش شغال

TunnelDesk مش SOCKS server أصلاً. ما توصلش Browser أو NetMod على منفذ SSH كإنه SOCKS. استخدم رابط الحساب مع NetMod وخلّي NetMod يفتح `direct-tcpip` أو `tcpip-forward`.

## self-loop

لو NetMod وجّه الترافيك راجع لنفس listener بتاع TunnelDesk، البرنامج هيرفض القناة ويكتب `Rejected forwarding loop` في اللوج. غيّر الوجهة أو استخدم bind مختلف.

## إزالة التثبيت

من Apps & Features اختار TunnelDesk uninstall. المثبّت بيضيف uninstaller ويجب إنه ينضف ملفات البرنامج والاختصارات اللي عملها.
