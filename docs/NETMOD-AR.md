# ربط NetMod بـ TunnelDesk

TunnelDesk شغّال على نفس الجهاز اللي عليه NetMod، أو على جهاز في نفس الشبكة. البرنامج مش درايفر، مش Transparent Proxy، ومفيش Windows Filtering Platform (WFP). كمان مفيش OpenSSH أو PuTTY أو SOCKS port.

## الخطوات

1. شغّل `TunnelDesk.exe` واضغط **Start SSH on 443**. السيرفر دايماً بيسمع على `0.0.0.0:443`، فبيقبل اتصال من نفس الجهاز ومن أي جهاز يقدر يوصل لـ IP الجهاز.
2. في تبويب **Account** اختار الـ Host اللي يناسبك:
   - `127.0.0.1` لو NetMod على نفس الجهاز.
   - أي IPv4 للجهاز (ظاهر في القائمة) لو NetMod على جهاز تاني.
3. انسخ **Account URL** أو انسخ Host/Port/Username/Password من أزرار النسخ. الصيغة:

```text
ssh://uXXXX_XXXX:pXXXXXX@127.0.0.1:443/#Local-SSH
```

4. في NetMod اضبط Protocol = `SSH` و Auth = `Password`. استخدم Host و Port و Username و Password الموجودين في الواجهة لو الرابط مش مقبول كـ URL كامل.
5. NetMod يفتح قنوات `direct-tcpip` للوجهات اللي تخرج من الجهاز، أو يطلب `tcpip-forward` لاستقبال اتصالات على منفذ محلي. TunnelDesk بيرفض أي وجهة ترجع لنفس الـ SSH listener وبيكتب السبب في اللوج.
6. راقب من الواجهة: Active tunnels، Bytes sent/received، واللوج. لو حصل فشل مصادقة أو إغلاق غير متوقع هتلاقيه في اللوج وفي `%LOCALAPPDATA%\TunnelDesk\Logs`.

## ملاحظات مهمة

- البورت 443 ثابت ومفيش حقل لتغييره. لو مشغول، البرنامج بيحذّر ويوقف العملية اللي شغالة عليه بعد موافقتك؛ لو العملية نظامية محمية هيظهر سبب واضح.
- الاتصال من جهاز تاني محتاج السماح بالمنفذ 443 في Windows Firewall للشبكة الموثوقة فقط. TunnelDesk نفسه مش بيضيف قاعدة فايروول.
- مفيش حاجة لأمر `ssh -D` ولا منفذ SOCKS5 زي `1080`. الكلام ده قديم ومش جزء من TunnelDesk.
- ما توجّهش NetMod أو Browser على منفذ TunnelDesk كإنه SOCKS؛ المنفذ ده SSH بس.
- Stop بيقفل الـ listener والجلسات النشطة من غير تعديل الراوت أو جدول Firewall.
