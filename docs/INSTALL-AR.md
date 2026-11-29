# تثبيت TunnelDesk

## النسخة المحمولة

نزّل `TunnelDesk.exe` أو `TunnelDesk-portable-win-x64.zip` من GitHub Release بعد ما تتأكد إن الملف موجود في `SHA256SUMS.txt`. شغّل البرنامج مباشرة؛ مش محتاج .NET Runtime متثبت.

## المثبّت

شغّل `TunnelDesk-Setup-x64.exe`. ممكن Windows SmartScreen يظهر تحذير لو الشهادة مش معروفة؛ اتأكد من الـ checksum الأول. المثبّت بيعمل Shortcut في Start Menu، وممكن تختار Desktop shortcut.

## التشغيل

اضغط Start. البرنامج هيعرض Host/IP و Port و Username و Password. افتح SSH client واستخدم أمر زي:

```powershell
ssh -N -D 127.0.0.1:1080 tunneldesk@127.0.0.1 -p 2222
```

خلي التطبيقات تستخدم SOCKS5 على `127.0.0.1:1080`. ما توصلش SOCKS مباشرة على Port بتاع TunnelDesk، لأنه SSH port مش SOCKS server.
