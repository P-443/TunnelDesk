# حل المشاكل

## البرنامج فتح بس مفيش نافذة

TunnelDesk بيكتب Startup errors في:

`%LOCALAPPDATA%\TunnelDesk\Logs\startup.log`

لو حصل خطأ في WPF startup المفروض يظهر MessageBox فيه نفس المسار.

## Firewall

Loopback mode آمن لنفس الجهاز. All interfaces mode بيفتح SSH port للشبكة، فاسمح بيه في Windows Firewall بس على شبكات موثوقة.

## `echo:` من غير payload

ده معناه غالباً إن في forwarding بيقفل الاتجاهين بدري. الـ core harness فيه سيناريوهات بتثبت إن `echo:hello` و `echo:bye` بيرجعوا بعد half-close.

## SOCKS مش شغال

اتأكد إنك مش موصل Browser أو NetMod على Port بتاع TunnelDesk مباشرة. لازم SSH client يعمل SOCKS5 بـ `ssh -D` وبعدين التطبيق يستخدم SOCKS port المحلي.

## إزالة التثبيت

من Apps & Features اختار TunnelDesk uninstall. المثبّت بيضيف uninstaller ويجب إنه ينضف ملفات البرنامج والاختصارات اللي عملها.
