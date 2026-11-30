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

الباسوورد بيتولّد من جديد مع كل Start. انسخ الحساب من تبويب Account بعد Start، واستخدم Password auth (مش public key). اللوج هيوضّح محاولات الرفض.

## `echo:` من غير payload

ده معناه غالباً إن في forwarding بيقفل الاتجاهين بدري. الـ harness فيه سيناريوهات بتثبت partial reads و EOF نظيف عبر newline-framed echo.

## SOCKS مش شغال

TunnelDesk مش SOCKS server أصلاً. ما توصلش Browser أو NetMod على منفذ SSH كإنه SOCKS. استخدم رابط الحساب مع NetMod وخلّي NetMod يفتح `direct-tcpip` أو `tcpip-forward`.

## self-loop

لو NetMod وجّه الترافيك راجع لنفس listener بتاع TunnelDesk، البرنامج هيرفض القناة ويكتب `Rejected forwarding loop` في اللوج. غيّر الوجهة أو استخدم bind مختلف.

## إزالة التثبيت

من Apps & Features اختار TunnelDesk uninstall. المثبّت بيضيف uninstaller ويجب إنه ينضف ملفات البرنامج والاختصارات اللي عملها.
