# 📦 **دليل النشر عند العميل (Client Deployment Guide)**

**آخر تحديث**: 2026-02-01

---

## 🎯 **الهدف**
نشر النظام على جهاز العميل بنجاح مع إعداد WhatsApp وضمان عمل النسخ الاحتياطي بدون مشاكل.

---

## 📋 **المتطلبات قبل الذهاب للعميل**

### ✅ **على جهازك (قبل السفر):**

1. **اعمل Build للبرنامج**:
   ```
   dotnet publish -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true
   ```

2. **اعمل Backup كامل**:
   - من البرنامج → الإعدادات → **نسخ احتياطي**
   - احفظ الملف `.bak` على فلاشة

3. **حضّر Evolution API (خيار 1 - الأفضل)**:
   - نزّل Evolution API على فلاشة: https://github.com/EvolutionAPI/evolution-api
   - أو حضّر ملف `evolution-api` مع الـ Dependencies

4. **حضّر SQL Server Express (إذا مش موجود عند العميل)**:
   - نزّل: SQL Server 2019/2022 Express
   - حط الـ installer على فلاشة

---

## 🚀 **خطوات النشر عند العميل**

### **المرحلة 1: تثبيت SQL Server (إذا لزم)**

1. شغّل `SQLServer2022-SSEI-Expr.exe`
2. اختر **Basic**  
3. انتظر التثبيت (حوالي 10-20 دقيقة)
4. **هام**: سجّل **اسم السيرفر** (عادة: `.\SQLEXPRESS` أو `localhost\SQLEXPRESS`)

---

### **المرحلة 2: نسخ البرنامج**

1. انسخ مجلد البرنامج لـ: `C:\Program Files\CenterManagementSystem`
2. شغّل البرنامج أول مرة (هيعمل Create للـ Database تلقائياً)
3. سجّل دخول بـ:
   - **Username**: `admin`
   - **Password**: `admin123` (أو كلمة المرور اللي حطيتها)

---

### **المرحلة 3: استعادة البيانات**

#### **🟢 الطريقة الصحيحة:**

1. افتح البرنامج → **الإعدادات** → **استعادة البيانات**
2. اختر ملف الـ `.bak` من الفلاشة
3. **⚠️ هام جداً**: البرنامج **هيعيد التشغيل تلقائياً**
4. انتظر حتى يفتح من جديد (حوالي 10 ثوان)
5. سجّل دخول مرة تانية

#### **❌ لو حصلت مشكلة:**

**الخطأ**: "فشل الاستعادة - Access Denied"
```
الحل:
1. انسخ ملف الـ .bak لـ: C:\Users\Public\
2. جرب تاني من البرنامج واختار الملف من المكان الجديد
```

**الخطأ**: "البرنامج غير متصل بالسيرفر" بعد Restore
```
الحل:
✅ هذا الخطأ تم حله! البرنامج الآن يعيد التشغيل إجبارياً
✅ لو ما رجعش تلقائي، شغّله يدوياً
```

---

### **المرحلة 4: إعداد WhatsApp (3 خيارات)**

#### **🥇 الخيار 1: Evolution API على نفس الجهاز (الأفضل)**

##### **الخطوة 1: تثبيت Node.js**
1. نزّل Node.js من: https://nodejs.org
2. ثبّت النسخة LTS (أحدث إصدار مستقر)
3. افتح CMD واكتب: `node --version` (للتأكد)

##### **الخطوة 2: تثبيت Evolution API**
```bash
# في CMD (كـ Administrator):
cd C:\
git clone https://github.com/EvolutionAPI/evolution-api
cd evolution-api
npm install
```

##### **الخطوة 3: تشغيل Evolution**
```bash
npm start
```
- هيفتح على: `http://localhost:8080`
- افتح المتصفح واكتب الرابط للتأكد

##### **الخطوة 4: إنشاء Instance**
1. في المتصفح: `http://localhost:8080`
2. اضغط **Create Instance**
3. سمّيها: `albayn`
4. اسكان QR Code بواتساب العميل

##### **الخطوة 5: ربطها بالبرنامج**
في البرنامج → **الإعدادات** → **إعدادات الواتساب**:
```
Evolution API URL: http://localhost:8080
Evolution API Key: [شوفه من Dashboard]
Instance Name: albayn
```

اضغط **Diagnose WhatsApp** للتأكد

---

#### **🥈 الخيار 2: Evolution API على سيرفر خارجي**

إذا عندك VPS أو Cloud Server:
1. ثبّت Evolution API على السيرفر
2. استخدم Domain أو IP:
   ```
   Evolution API URL: https://wa.example.com
   Evolution API Key: [من السيرفر]
   Instance Name: client_branch_name
   ```

**ميزة**: مش محتاج تشغيل حاجة على جهاز العميل  
**عيب**: محتاج سيرفر دايم شغال

---

#### **🥉 الخيار 3: بدون واتساب (مؤقت)**

إذا مش عايز تشغّل WhatsApp دلوقتي:
- سيب الإعدادات فاضية
- البرنامج هيشتغل عادي بدون WhatsApp
- ممكن تفعّله بعدين

---

## 🛠️ **Troubleshooting (حل المشاكل الشائعة)**

### **مشكلة 1: البرنامج مش بيفتح**

**الأعراض**: Double-click على البرنامج → ما حصلش حاجة

**الحلول**:
```
1. تأكد إن SQL Server شغال:
   - افتح Services (services.msc)
   - ابحث عن "SQL Server (SQLEXPRESS)"
   - اضغط Start إذا كان متوقف

2. تأكد من الـ Connection String:
   - افتح ملف Settings.json
   - تأكد من السطر:
     "ConnectionString": "Server=.\\SQLEXPRESS;Database=CenterDB;..."
```

---

### **مشكلة 2: "لا توجد صلاحيات للكتابة"**

**الأعراض**: خطأ عند الحفظ أو Backup

**الحل**:
```
1. شغّل البرنامج كـ Administrator:
   - Right-click على EXE
   - اختار "Run as Administrator"

2. أو غيّر صلاحيات المجلد:
   - Right-click على المجلد
   - Properties → Security
   - أضف Full Control للـ Users
```

---

### **مشكلة 3: Evolution API مش بيفتح**

**الأعراض**: `http://localhost:8080` مش بيفتح في Chrome

**الحلول**:
```
1. تأكد إن Node.js مثبّت:
   node --version

2. تأكد إن Evolution شغال:
   - افتح Task Manager
   - ابحث عن "node.exe"

3. شغّل Evolution من جديد:
   cd C:\evolution-api
   npm start
```

---

### **مشكلة 4: WhatsApp بيقول "Instance Not Found"**

**الحل**:
```
1. افتح Evolution Dashboard: http://localhost:8080
2. شوف اسم الـ Instance اللي مسجل
3. اكتب نفس الاسم بالظبط في البرنامج
   (Case-sensitive يعني حرف كبير/صغير مهم)
```

---

## 🔐 **إعدادات الأمان (بعد النشر)**

### **1. تغيير كلمة مرور Admin**
```
Settings → Change Admin Password
كلمة مرور قوية: 8+ حروف + أرقام + رموز
```

### **2. إنشاء مستخدمين للموظفين**
```
Settings → Users → Add User
أعطيهم الصلاحيات المطلوبة فقط
```

### **3. تفعيل Backup تلقائي**
```
⚠️ هام جداً: علّم العميل يعمل Backup يومي
أفضل وقت: قبل إغلاق الشغل يومياً
```

---

## 📋 **Checklist قبل المغادرة**

□ ✅ SQL Server شغال  
□ ✅ البرنامج بيفتح عادي  
□ ✅ تم استعادة البيانات بنجاح  
□ ✅ تم اختبار إضافة طالب/دورة/دفعة  
□ ✅ WhatsApp شغال (أو متفق إنه اختياري)  
□ ✅ تم عمل Backup تجريبي + Restore  
□ ✅ تم تدريب المستخدم على:
  - إضافة طالب
  - تسجيل دفعة
  - طباعة إيصال
  - عمل Backup
□ ✅ تم تسليم:
  - كلمات مرور المستخدمين
  - رقم الدعم الفني
  - دليل الاستخدام (PDF)

---

## 📞 **دعم ما بعد البيع**

### **المشاكل الطارئة فقط:**
- اتصال مباشر
- Remote Desktop (TeamViewer / AnyDesk)

### **الاستفسارات العادية:**
- WhatsApp Business
- Email Support

---

## 💡 **نصائح ذهبية**

1. **اعمل Backup قبل ما تسافر**:
   - الباكاب احتياطي لو حصلت مشكلة عند العميل

2. **اختبر على Laptop قبل الذهاب**:
   - ثبّت البرنامج على لابتوب
   - جرّب Restore
   - تأكد كل حاجة شغالة

3. **حضّر الأدوات على فلاشة**:
   - SQL Server Express Installer
   - Node.js Installer
   - Evolution API (ZIP)
   - البرنامج (EXE + DLLs)
   - النسخة الاحتياطية (.bak)

4. **سيب وقت كافي**:
   - النشر الأول: 2-3 ساعات
   - التدريب: 1-2 ساعة
   - المجموع: نص يوم على الأقل

---

## 🎓 **ملخص سريع (Quick Reference)**

```
جهاز العميل جديد؟
└─> ثبّت SQL Server Express
    └─> انسخ البرنامج
        └─> شغّله أول مرة (يعمل DB)
            └─> استعادة Backup
                └─> Restart تلقائي
                    └─> تسجيل دخول
                        └─> إعداد WhatsApp (اختياري)
                            └─> ✅ جاهز!
```

---

**تم بواسطة**: Senior Deployment Engineer  
**التاريخ**: 2026-02-01  
**الإصدار**: 1.0
