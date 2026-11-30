# ربط NetMod بـ TunnelDesk

TunnelDesk شغّال على نفس الجهاز اللي عليه NetMod. البرنامج مش درايفر، مش Transparent Proxy، ومفيش Windows Filtering Platform (WFP). كمان مفيش OpenSSH أو PuTTY أو SOCKS port.

## الخطوات

1. شغّل `TunnelDesk.exe` واختار **Loopback — 127.0.0.1** لو NetMod على نفس الجهاز. لو هتتصل من جهاز تاني، اختار LAN IPv4 أو `0.0.0.0` وافتح Firewall للشبكة الموثوقة بس.
2. اضغط **Start**. البرنامج هيولّد اسم مستخدم وpassword جديدين هيشترطوا على كل تشغيل.
3. اضغط **Copy account** و الصق الرابط في NetMod. الصيغة:

```text
ssh://uXXXX_XXXX:pXXXXXX@127.0.0.1:2222/#Local-SSH
```

4. في NetMod اضبط Protocol = `SSH` و Auth = `Password`. استخدم Host و Port و Username و Password الموجودين في الواجهة لو الرابط مش مقبول كـ URL كامل.
5. NetMod يفتح قنوات `direct-tcpip` للوجهات اللي تخرج من الجهاز، أو يطلب `tcpip-forward` لاستقبال اتصالات على منفذ محلي. TunnelDesk بيرفض أي وجهة ترجع لنفس الـ SSH listener وبيكتب السبب في اللوج.
6. راقب من الواجهة: Active tunnels، Bytes sent/received، واللوج. لو حصل فشل مصادقة أو إغلاق غير متوقع هتلاقيه في اللوج وفي `%LOCALAPPDATA%\TunnelDesk\Logs`.

## ملاحظات مهمة

- مفيش حاجة لأمر `ssh -D` ولا منفذ SOCKS5 زي `1080`. الكلام ده قديم ومش جزء من TunnelDesk.
- ما توجّهش NetMod أو Browser على منفذ TunnelDesk كإنه SOCKS؛ المنفذ ده SSH بس.
- الـ Host في الرابط لازم يساوي الـ Bind address اللي اخترته. لو اخترت `127.0.0.1` استخدم `127.0.0.1` في الرابط.
- Stop بيقفل الـ listener والجلسات النشطة من غير تعديل الراوت أو جدول Firewall.
