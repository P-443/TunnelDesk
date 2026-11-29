# NetMod و WFP

TunnelDesk مش Driver ومش Transparent Proxy للنظام كله. مفيش Windows Filtering Platform (WFP) driver هنا، ومفيش تحويل تلقائي لكل ترافيك Windows.

الاستخدام العملي مع NetMod يكون كده:

1. شغّل TunnelDesk على Loopback لو الاستخدام على نفس الجهاز.
2. شغّل SSH client بالأمر `ssh -D` عشان يعمل SOCKS5 local.
3. وجّه NetMod أو التطبيق لـ SOCKS5 المحلي، مثال `127.0.0.1:1080`.

لو NetMod وجه الترافيك تاني على SSH port بتاع TunnelDesk، ده ممكن يعمل loop. TunnelDesk بيرفض الوجهات اللي بترجع لنفس listener وبيكتب السبب في اللوج.
