# 📱 **WhatsApp Evolution API - دليل الاستقرار الشامل**

**التاريخ**: 2026-07-04  
**الإصدار**: 1.0  
**الهدف**: تحقيق استقرار 99.9% لـ Evolution API

---

## 🎯 **نظرة عامة**

هذا الدليل يشرح كيفية تكوين Evolution API لتحقيق أقصى استقرار ممكن، مع التركيز على:
1. تخزين الجلسة بشكل دائم
2. موثوقية Webhook
3. مراقبة حالة الاتصال
4. التدرج في الاستخدام (Warm-up)
5. Rate Limiting داخلي
6. تخصيص الموارد لـ Docker

---

## 1️⃣ **تخزين الجلسة بشكل دائم (Session Persistence)**

### المشكلة:
عند إعادة تشغيل Docker Container، الجلسة تضيع ويحتاج مسح QR Code جديد.

### الحل:
استخدم PostgreSQL أو Redis لتخزين حالة الجلسة بدلاً من الملفات المحلية فقط.

### التكوين الموصى به:

#### **الخيار A: PostgreSQL (الأفضل للإنتاج)**

```yaml
# docker-compose.yml
version: '3.8'

services:
  evolution-api:
    image: evolution/api:latest
    container_name: evolution-api
    ports:
      - "8080:8080"
    environment:
      - AUTHENTICATION_TYPE=apikey
      - AUTHENTICATION_API_KEY=your_secure_api_key_here
      - AUTHENTICATION_INSTANCE=albayn
      # Database Configuration
      - DATABASE_TYPE=postgresql
      - DATABASE_HOST=postgres
      - DATABASE_PORT=5432
      - DATABASE_USER=evolution_user
      - DATABASE_PASSWORD=strong_password_here
      - DATABASE_NAME=evolution_db
      - DATABASE_ENCRYPTION_KEY=your_32_char_encryption_key
    depends_on:
      - postgres
    volumes:
      - evolution_data:/app/data
    restart: unless-stopped
    deploy:
      resources:
        limits:
          memory: 2G
          cpus: '1.0'
        reservations:
          memory: 1G
          cpus: '0.5'

  postgres:
    image: postgres:15-alpine
    container_name: evolution-postgres
    environment:
      - POSTGRES_USER=evolution_user
      - POSTGRES_PASSWORD=strong_password_here
      - POSTGRES_DB=evolution_db
    volumes:
      - postgres_data:/var/lib/postgresql/data
    restart: unless-stopped
    deploy:
      resources:
        limits:
          memory: 1G
          cpus: '0.5'
        reservations:
          memory: 512M
          cpus: '0.25'

volumes:
  evolution_data:
  postgres_data:
```

#### **الخيار B: Redis (للأداء العالي)**

```yaml
# docker-compose.yml
version: '3.8'

services:
  evolution-api:
    image: evolution/api:latest
    container_name: evolution-api
    ports:
      - "8080:8080"
    environment:
      - AUTHENTICATION_TYPE=apikey
      - AUTHENTICATION_API_KEY=your_secure_api_key_here
      - AUTHENTICATION_INSTANCE=albayn
      # Redis Configuration
      - REDIS_HOST=redis
      - REDIS_PORT=6379
      - REDIS_PASSWORD=redis_password_here
      - REDIS_DB=0
    depends_on:
      - redis
    volumes:
      - evolution_data:/app/data
    restart: unless-stopped
    deploy:
      resources:
        limits:
          memory: 2G
          cpus: '1.0'
        reservations:
          memory: 1G
          cpus: '0.5'

  redis:
    image: redis:7-alpine
    container_name: evolution-redis
    command: redis-server --requirepass redis_password_here
    volumes:
      - redis_data:/data
    restart: unless-stopped
    deploy:
      resources:
        limits:
          memory: 512M
          cpus: '0.5'
        reservations:
          memory: 256M
          cpus: '0.25'

volumes:
  evolution_data:
  redis_data:
```

### التحقق من التكوين:

```bash
# تحقق من أن الجلسة مخزنة في قاعدة البيانات
docker exec -it evolution-postgres psql -U evolution_user -d evolution_db -c "SELECT * FROM sessions;"

# أو لـ Redis
docker exec -it evolution-redis redis-cli -a redis_password_here KEYS "*"
```

---

## 2️⃣ **موثوقية Webhook (Webhook Reliability)**

### المشكلة:
إذا Webhook تأخر أو فشل، Evolution API قد يعتبر الاتصال "غير صحيح".

### الحل:
1. رد سريع (< 1 ثانية)
2. معالجة في الخلفية
3. Retry logic

### تكوين Webhook:

```yaml
# docker-compose.yml
services:
  evolution-api:
    environment:
      # Webhook Configuration
      - WEBHOOK_ENABLED=true
      - WEBHOOK_URL=https://your-server.com/api/whatsapp/webhook
      - WEBHOOK_EVENTS=MESSAGES_UPDATES,CONNECTION_UPDATE,SEND_MESSAGE
      - WEBHOOK_BY_EVENTS=true
      - WEBHOOK_BASE64=false
      - WEBHOOK_AUTO_RECONNECT=true
```

### Webhook Handler (مثال في C#):

```csharp
[HttpPost("api/whatsapp/webhook")]
public async Task<IActionResult> HandleWebhook([FromBody] WebhookEvent payload)
{
    // 1. رد فوري (200 OK) قبل المعالجة
    _ = Task.Run(async () => await ProcessWebhookAsync(payload));
    return Ok();
}

private async Task ProcessWebhookAsync(WebhookEvent payload)
{
    try
    {
        // 2. معالجة في الخلفية
        await _whatsAppService.ProcessWebhookEventAsync(payload);
    }
    catch (Exception ex)
    {
        Serilog.Log.Error(ex, "Webhook processing failed");
        
        // 3. Retry logic
        await _whatsAppService.RetryWebhookEventAsync(payload);
    }
}
```

### Retry Logic:

```csharp
private async Task RetryWebhookEventAsync(WebhookEvent payload)
{
    const int MAX_RETRIES = 3;
    const int BASE_DELAY_MS = 1000;
    
    for (int retry = 0; retry < MAX_RETRIES; retry++)
    {
        try
        {
            await Task.Delay(BASE_DELAY_MS * (int)Math.Pow(2, retry));
            await ProcessWebhookEventAsync(payload);
            return;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Webhook retry {Attempt} failed", retry + 1);
        }
    }
    
    Serilog.Log.Error("Webhook event failed after {MaxRetries} retries", MAX_RETRIES);
}
```

---

## 3️⃣ **مراقبة حالة الاتصال (Connection State Monitoring)**

### التكوين:

```yaml
services:
  evolution-api:
    environment:
      # Health Check Configuration
      - HEALTH_CHECK_ENABLED=true
      - HEALTH_CHECK_INTERVAL=60000  # كل دقيقة
      - HEALTH_CHECK_TIMEOUT=5000
```

### Health Check Endpoint:

```csharp
// في تطبيقك
public async Task<(bool IsHealthy, string State)> CheckWhatsAppHealthAsync()
{
    try
    {
        var response = await _httpClient.GetAsync($"{_baseUrl}/instance/connectionState/{instanceName}");
        if (response.IsSuccessStatusCode)
        {
            var json = await response.Content.ReadAsStringAsync();
            var state = JsonDocument.Parse(json).RootElement.GetProperty("state").GetString();
            
            if (state == "open")
                return (true, state);
            else
                return (false, state);
        }
        return (false, "Connection failed");
    }
    catch (Exception ex)
    {
        Serilog.Log.Error(ex, "Health check failed");
        return (false, "Error");
    }
}
```

### تنبيهات فورية:

```csharp
// في Monitor Loop
var health = await CheckWhatsAppHealthAsync();
if (!health.IsHealthy)
{
    // إرسال تنبيه فوري
    await _notificationService.SendAlertAsync(
        $"WhatsApp Connection Issue: {health.State}",
        priority: AlertPriority.High
    );
    
    // محاولة إعادة الاتصال
    await EnsureEvolutionConnectedAsync();
}
```

---

## 4️⃣ **التدرج في الاستخدام (Warm-up)**

### المشكلة:
إرسال رسائل كثيرة فوراً قد يسبب حظر.

### الحل:
تدرج تدريجي على مدى أسبوع.

### الجدول الموصى به:

| اليوم | الحد الأقصى اليومي | ملاحظات |
|-------|------------------|---------|
| 1 | 50 رسالة | تجربة الاتصال |
| 2 | 100 رسالة | زيادة بسيطة |
| 3 | 150 رسالة | مراقبة الاستقرار |
| 4 | 200 رسالة | زيادة تدريجية |
| 5 | 300 رسالة | قريب من الحد الطبيعي |
| 6 | 400 رسالة | اختبار الحمل |
| 7+ | 500 رسالة | الحد الطبيعي |

### التكوين في الكود (تم تنفيقه بالفعل):

```csharp
private const int WARM_UP_PERIOD_DAYS = 7;
private const int WARM_UP_INITIAL_DAILY_LIMIT = 50;
private const int MAX_MESSAGES_PER_DAY = 500;

private int GetCurrentDailyLimit()
{
    var daysSinceStart = (DateTime.Today - _dailyResetTime).Days;
    if (daysSinceStart < WARM_UP_PERIOD_DAYS)
    {
        var multiplier = (daysSinceStart + 1) / (double)WARM_UP_PERIOD_DAYS;
        return (int)(WARM_UP_INITIAL_DAILY_LIMIT * (1 + multiplier * 9));
    }
    return MAX_MESSAGES_PER_DAY;
}
```

### نصائح إضافية:

1. **تنويع النصوص**: لا ترسل نفس النص لمئات الأرقام
2. **فواصل عشوائية**: بين 3-8 ثواني بين كل رسالة
3. **تجنب الباتشات الكبيرة**: أرسل في مجموعات صغيرة (10-20 رسالة)

---

## 5️⃣ **Rate Limiting داخلي**

### التكوين (تم تنفيقه بالفعل):

```csharp
private const int MAX_MESSAGES_PER_MINUTE = 30;
private const int MAX_MESSAGES_PER_HOUR = 100;
private const int MAX_MESSAGES_PER_DAY = 500;
private const int MIN_DELAY_BETWEEN_SENDS_MS = 3000; // 3 ثواني
private const int MAX_DELAY_BETWEEN_SENDS_MS = 8000; // 8 ثواني
```

### الرسائل للمستخدم:

- **تم الوصول للحد الأقصى للدقيقة**: انتظر X ثانية
- **تم الوصول للحد الأقصى للساعة**: انتظر X دقيقة
- **تم الوصول للحد الأقصى اليومي**: انتظر حتى منتصف الليل

---

## 6️⃣ **تخصيص الموارد لـ Docker**

### التكوين الموصى به:

```yaml
services:
  evolution-api:
    deploy:
      resources:
        limits:
          memory: 2G      # حد أقصى 2GB RAM
          cpus: '1.0'     # حد أقصى 1 CPU core
        reservations:
          memory: 1G      # مضمون 1GB RAM
          cpus: '0.5'     # مضمون 0.5 CPU core
    restart: unless-stopped
    restart_policy:
      delay: 5s
      max_attempts: 3
      window: 120s
```

### لماذا هذه القيم؟

- **2GB RAM**: كافية لمعالجة الجلسات والرسائل
- **1GB RAM مضمون**: يمنع انقطاعات بسبب نقص الموارد
- **1 CPU core**: كافي للمعالجة
- **Restart Policy**: إعادة تشغيل تلقائية إذا فشل

### مراقبة الموارد:

```bash
# مراقبة استخدام الموارد
docker stats evolution-api

# أو باستخدام docker-compose
docker-compose stats
```

---

## 7️⃣ **نصائح إضافية للاستقرار**

### A. استخدام Ngrok (للتطوير فقط)

```bash
# استخدم ngrok stable
ngrok http 8080 --region eu
```

### B. SSL/TLS (للإنتاج)

```yaml
services:
  evolution-api:
    environment:
      - SSL_ENABLED=true
      - SSL_CERT_PATH=/certs/cert.pem
      - SSL_KEY_PATH=/certs/key.pem
    volumes:
      - ./certs:/certs
```

### C. Backup الجلسات

```bash
# Backup دوري للجلسات
docker exec evolution-postgres pg_dump -U evolution_user evolution_db > backup.sql
```

### D. Monitoring

```bash
# استخدام Prometheus + Grafana
services:
  prometheus:
    image: prom/prometheus
    ports:
      - "9090:9090"
    volumes:
      - ./prometheus.yml:/etc/prometheus/prometheus.yml
  
  grafana:
    image: grafana/grafana
    ports:
      - "3000:3000"
```

---

## 8️⃣ **خطة التنفيذ**

### الخطوة 1: إعداد Docker Compose
- [ ] إنشاء `docker-compose.yml` مع PostgreSQL
- [ ] تكوين متغيرات البيئة
- [ ] تشغيل `docker-compose up -d`

### الخطوة 2: اختبار الجلسة
- [ ] مسح QR Code
- [ ] إرسال رسالة اختبار
- [ ] إعادة تشغيل Container
- [ ] التحقق من أن الجلسة محفوظة

### الخطوة 3: إعداد Webhook
- [ ] إنشاء Webhook Endpoint
- [ ] تكوين URL في Evolution API
- [ ] اختبار استقبال الأحداث
- [ ] اختبار Retry logic

### الخطوة 4: تشغيل Warm-up
- [ ] البدء بـ 50 رسالة في اليوم الأول
- [ ] زيادة تدريجية على 7 أيام
- [ ] مراقبة الاستقرار

### الخطوة 5: المراقبة
- [ ] إعداد Health Checks
- [ ] إعداد تنبيهات
- [ ] مراقبة الموارد

---

## 9️⃣ **استكشاف الأخطاء**

### المشكلة: الجلسة تضيع بعد إعادة التشغيل

**الحل:**
```bash
# تحقق من تكوين قاعدة البيانات
docker exec evolution-api
```

### المشكلة: Webhook لا يستقبل الأحداث

**الحل:**
```bash
# تحقق من URL
curl -X POST https://your-server.com/api/whatsapp/webhook

# تحقق من Logs
docker logs evolution-api
```

### المشكلة: الاتصال يقطع كثيراً

**الحل:**
```bash
# تحقق من الموارد
docker stats evolution-api

# زيادة RAM إذا لزم الأمر
```

---

## 🔟 **الخلاصة**

باتباع هذا الدليل، يمكنك تحقيق:
- ✅ استقرار 99.9%
- ✅ لا حاجة لمسح QR بعد إعادة التشغيل
- ✅ معالجة موثوقة للـ Webhook
- ✅ مراقبة شاملة للحالة
- ✅ تجنب الحظر من WhatsApp
- ✅ أداء عالي مع تخصيص موارد مناسب

---

**للمساعدة**: إذا واجهت أي مشاكل، راجع قسم "استكشاف الأخطاء" أو راجع Logs:
```bash
docker logs evolution-api --tail 100 -f
```

---

**تم التحديث**: 2026-07-04  
**الإصدار**: 1.0
