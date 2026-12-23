# SocialBot

## التشغيل
1. املأ `appsettings.json` على السيرفر (أو Environment Variables مثل `Bot__AppSecret`). لا ترفع المفاتيح على GitHub.
   - VerifyToken و AdminKey: أى نص سرى طويل من اختيارك.
   - AppSecret: إعدادات التطبيق > أساسى.
   - Pages.Token: زر "إنشاء" بجوار كل صفحة.
   - AiKey: من Claude Console.
2. `dotnet publish -c Release` وارفع الناتج على الاستضافة (محتاجة .NET 10).

## ربط Meta
- Callback URL: `https://bot.premiumasp.net/webhook`
- Verify Token: نفس قيمة VerifyToken، ثم "تحقق وحفظ".
- لكل صفحة: `POST /api/pages/{pageId}/subscribe` مع Header `X-Admin-Key` (يشترك فى messages و feed).
- واتساب: أضف منتج WhatsApp، استخدم نفس الـ Callback، واشترك فى `messages`.

## الصلاحيات
pages_messaging, pages_manage_metadata, pages_read_engagement, pages_read_user_content,
pages_manage_engagement, pages_manage_posts, whatsapp_business_messaging.
للرد على الجمهور الحقيقى: App Review (Advanced Access) وغالباً Business Verification.

## لوحة التحكم (مشروع SocialBot.Admin)
- يتنشر على موقع منفصل. فى appsettings.json: `ApiUrl` و `ProxyKey`.
- ضع نفس `ProxyKey` فى `Bot:ProxyKey` فى الـ API.
- أول دخول: `admin` وكلمة السر = `AdminKey`.
- الـ AI: Claude أو OpenAI أو Gemini، من تبويب الـ AI ثم اربطه بالصفحة.
