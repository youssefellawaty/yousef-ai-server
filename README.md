# YOUSEF AI — السيرفر (المرحلة ١)

سيرفر ASP.NET Core 8 + EF Core + PostgreSQL. ده الجزء اللي بيشيل المساعد بدل سيرفر Vercel
الوسيط، بنفس عقد `/api/chat` بالحرف، عشان التطبيق يبدّل العنوان من الإعدادات من غير نسخة جديدة.

## إيه اللي موجود

| Endpoint | وظيفته |
| --- | --- |
| `GET /api/health` | حالة السيرفر وقاعدة البيانات |
| `GET /api/config` | قيم يقراها التطبيق (عنوان الشات، هل المساعد شغال، الموديل، أقل نسخة) |
| `POST /api/devices/register` | يسجّل جهاز ويطلع توكن خاص بيه (متخزّن مشفّر/هاش بس) |
| `POST /api/chat` | نفس عقد النسخة الحالية: `messages`, `system`, `temperature`, `tools`, `functionResults` → `text`, `functionCalls`, `finishReason` |
| `GET /api/usage/today` | استهلاك الجهاز في آخر ٢٤ ساعة |

المصادقة: توكن الجهاز `Authorization: Bearer <token>`، أو توكن التطبيق القديم `x-app-token`
(مفعّل بالفلاج `Auth:AllowLegacyToken` عشان النسخة الحالية تشتغل على السيرفر الجديد من أول يوم).
الحد اليومي لكل جهاز: `Auth:DailyRequestLimit` (افتراضي ٢٠٠).

المفاتيح مش في الكود: `Ai__GeminiKey` و`Auth__LegacyAppToken` بيتظبطوا كمتغيرات بيئة على السيرفر.

## تشغيل محلي

```bash
# قاعدة بيانات محلية (أي Postgres 14+)
createdb yousefai
export ConnectionStrings__Default="Host=127.0.0.1;Port=5432;Database=yousefai;Username=yousef"
export Ai__Provider=fake           # مفيش مفتاح مطلوب في الوضع ده
export Auth__LegacyAppToken=dev-token
dotnet run --project src/YousefAi.Server
```

بعد كده:

```bash
curl -s localhost:5199/api/health
curl -s -X POST localhost:5199/api/chat -H 'Content-Type: application/json' \
  -H 'x-app-token: dev-token' -d '{"messages":[{"role":"user","content":"إزيك"}]}'
```

## الاختبارات

```bash
dotnet test
```

١٣ اختبار: العقد، المصادقة (توكن صح/غلط/مفيش)، تسجيل الجهاز والتوكن بتاعه، الحد اليومي (429)،
شكل الطلب اللي بيتبعت لـ Gemini (system + tools + functionResults)، قراءة function call،
والفشل المتحوّل لخطأ مفهوم. الاختبارات بتشتغل على SQLite والمزوّد الوهمي، فمش محتاجة نت ولا مفتاح.

## النشر

`Dockerfile` + `render.yaml` جاهزين. القيم السرية بتتحط في لوحة الاستضافة، مش في الريبو.
ملاحظة مهمة: Postgres المجاني على Render بيتشال بعد ٣٠ يوم؛ البديل المجاني اللي مبيخلصش هو Neon
وتوجّه عليه `ConnectionStrings__Default`.
