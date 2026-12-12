# إصلاح مشكلة الأعمدة المفقودة في قاعدة البيانات

## المشكلة
عند تشغيل البرنامج، تظهر أخطاء:
- `Invalid column name 'Type'` - العمود Type غير موجود في جدول Courses
- `Invalid column name 'UserId'` - العمود UserId غير موجود في جدول Payments

## الحل
تم إضافة SQL scripts في `SeederService` و `ConnectionSettingsViewModel` لإضافة الأعمدة المفقودة تلقائياً.

### الأعمدة المضافة:
1. **Courses.Type** - INT NOT NULL DEFAULT 0 (لـ CourseType enum)
2. **Payments.UserId** - INT NULL (لربط الدفعة بالموظف المستلم)
3. **PrintingConfigs.Template** - NVARCHAR(50) NULL (لنموذج الإيصال)

## كيفية التطبيق

### الطريقة 1: تلقائي (عند بدء التطبيق)
- `SeederService.SeedAsync()` يتم استدعاؤه تلقائياً عند بدء التطبيق
- يضيف الأعمدة المفقودة تلقائياً

### الطريقة 2: يدوي (من إعدادات الاتصال)
1. افتح "إعدادات الاتصال"
2. اضغط "Initialize Database"
3. سيتم إضافة الأعمدة المفقودة تلقائياً

### الطريقة 3: يدوي (SQL Server Management Studio)
```sql
-- إضافة عمود Type إلى Courses
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[dbo].[Courses]') AND name = 'Type')
BEGIN
    ALTER TABLE [Courses] ADD [Type] INT NOT NULL DEFAULT 0;
END

-- إضافة عمود UserId إلى Payments
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[dbo].[Payments]') AND name = 'UserId')
BEGIN
    ALTER TABLE [Payments] ADD [UserId] INT NULL;
    ALTER TABLE [Payments] ADD CONSTRAINT [FK_Payments_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]);
END

-- إضافة عمود Template إلى PrintingConfigs
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[dbo].[PrintingConfigs]') AND name = 'Template')
BEGIN
    ALTER TABLE [PrintingConfigs] ADD [Template] NVARCHAR(50) NULL;
    UPDATE [PrintingConfigs] SET [Template] = 'Standard' WHERE [Template] IS NULL;
END
```

## ملاحظات
- الأعمدة تُضاف فقط إذا لم تكن موجودة (IF NOT EXISTS)
- لا يتم حذف البيانات الموجودة
- يمكن تشغيل SQL scripts عدة مرات بأمان
