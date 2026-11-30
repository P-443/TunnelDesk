# تثبيت TunnelDesk

## النسخة المحمولة

نزّل `TunnelDesk.exe` أو `TunnelDesk-portable-win-x64.zip` من GitHub Release بعد ما تتأكد إن الملف موجود في `SHA256SUMS.txt`. شغّل البرنامج مباشرة؛ مش محتاج .NET Runtime متثبت ولا OpenSSH ولا PuTTY.

## المثبّت

شغّل `TunnelDesk-Setup-x64.exe`. ممكن Windows SmartScreen يظهر تحذير لو الشهادة مش معروفة؛ اتأكد من الـ checksum الأول. المثبّت بيعمل Shortcut في Start Menu، وممكن تختار Desktop shortcut.

## التشغيل

1. افتح البرنامج. الواجهة دارك زي NetMod، والـ Dashboard هيوضّح `0.0.0.0:443`.
2. اضغط **Start SSH on 443**. هيتولّد حساب جديد بصيغة `ssh://uXXXX_XXXX:pXXXXXX@127.0.0.1:443/#Local-SSH`.
3. روّح تبويب **Account** واختار الـ Host: `127.0.0.1` لنفس الجهاز، أو أي IPv4 ظاهر للجهاز لاتصال من جهاز تاني. انسخ الرابط أو أي حقل بالزر جنبه.
4. لو البورت 443 مشغول، هيظهر تحذير فيه اسم العملية وPID والمسار. **Yes** يوقف العملية وياخد البورت، **No** يلغي التشغيل من غير ما يغير حاجة.
5. البرنامج مش SOCKS server. مفيش منفذ `1080` ولا أمر `ssh -D`.

اللوجات في `%LOCALAPPDATA%\TunnelDesk\Logs`. زر Stop بيقفل الـ listener والجلسات من غير تعديل الراوت أو Firewall.
