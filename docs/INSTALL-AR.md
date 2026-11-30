# تثبيت TunnelDesk

## النسخة المحمولة

نزّل `TunnelDesk.exe` أو `TunnelDesk-portable-win-x64.zip` من GitHub Release بعد ما تتأكد إن الملف موجود في `SHA256SUMS.txt`. شغّل البرنامج مباشرة؛ مش محتاج .NET Runtime متثبت ولا OpenSSH ولا PuTTY.

## المثبّت

شغّل `TunnelDesk-Setup-x64.exe`. ممكن Windows SmartScreen يظهر تحذير لو الشهادة مش معروفة؛ اتأكد من الـ checksum الأول. المثبّت بيعمل Shortcut في Start Menu، وممكن تختار Desktop shortcut.

## التشغيل

1. افتح البرنامج واختار **Loopback — 127.0.0.1** لو الاستخدام على نفس الجهاز.
2. اضغط **Start**. هитولّد حساب جديد بصيغة `ssh://uXXXX_XXXX:pXXXXXX@127.0.0.1:2222/#Local-SSH`.
3. اضغط **Copy account** ou انسخ Host/Port/Username/Password، واستخدمهم في NetMod كـ SSH مع password auth.
4. البرنامج مش SOCKS server. مفيش منفذ `1080` ولا أمر `ssh -D`.

اللوجات في `%LOCALAPPDATA%\TunnelDesk\Logs`. أزرار Stop بتقفل الـ listener والجلسات من غير تعديل الراوت أو Firewall.
