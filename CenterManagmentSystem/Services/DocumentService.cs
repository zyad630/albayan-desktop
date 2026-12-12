using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public class DocumentService : IDocumentService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IActivityLogService? _activityLogService;
    private readonly IConfigService? _configService;

    /// <summary>
    /// المسار الافتراضي الآمن: AppData\Roaming لا يُمسح عند تحديث البرنامج
    /// </summary>
    private static readonly string DefaultBaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AlBayanTrainingSystem",
        "StudentDocuments");

    public DocumentService(
        Func<AppDbContext> contextFactory,
        IActivityLogService? activityLogService = null,
        IConfigService? configService = null)
    {
        _contextFactory = contextFactory;
        _activityLogService = activityLogService;
        _configService = configService;
    }

    /// <summary>
    /// يحدد مجلد الحفظ الرئيسي:
    /// - إذا حدد المسؤول مسار مخصص (مثلاً شبكة مشتركة) → يستخدمه
    /// - وإلا → يستخدم AppData\Roaming الآمن
    /// </summary>
    private string GetBaseStorageDirectory()
    {
        var customPath = _configService?.Settings?.DocumentStoragePath;
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            return customPath.Trim();
        }
        return DefaultBaseDir;
    }

    private string GetStudentDirectory(int studentId)
    {
        string baseDir = Path.Combine(GetBaseStorageDirectory(), $"Student_{studentId}");
        if (!Directory.Exists(baseDir))
        {
            Directory.CreateDirectory(baseDir);
        }
        return baseDir;
    }

    public async Task<List<StudentDocument>> GetDocumentsByStudentIdAsync(int studentId)
    {
        using var context = _contextFactory();
        return await context.StudentDocuments
            .Where(sd => sd.StudentId == studentId && !sd.IsDeleted)
            .OrderByDescending(sd => sd.UploadDate)
            .ToListAsync();
    }

    public async Task<StudentDocument> SaveDocumentAsync(
        int studentId, string sourceFilePath, string documentType, string uploadedBy, int branchId)
    {
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("ملف المستند غير موجود على هذا المسار.", sourceFilePath);
        }

        string originalName    = Path.GetFileName(sourceFilePath);
        string sanitizedName   = string.Join("_", originalName.Split(Path.GetInvalidFileNameChars()));
        string targetDir       = GetStudentDirectory(studentId);
        string uniqueName      = $"{Guid.NewGuid():N}_{DateTime.Now:yyyyMMddHHmmss}_{sanitizedName}";
        string targetPath      = Path.Combine(targetDir, uniqueName);

        // نسخ الملف إلى المكان الدائم
        File.Copy(sourceFilePath, targetPath, overwrite: true);

        // التحقق من نجاح الحفظ الفعلي
        if (!File.Exists(targetPath))
        {
            throw new IOException($"فشل حفظ الملف في المسار: {targetPath}");
        }

        // حفظ البيانات الوصفية في قاعدة البيانات (نحفظ المسار الكامل لأن المسار قابل للتغيير)
        using var context = _contextFactory();
        var studentDocument = new StudentDocument
        {
            StudentId    = studentId,
            DocumentType = documentType,
            FileName     = originalName,
            RelativePath = targetPath, // نحفظ المسار الكامل ليعمل مع أي إعداد شبكة
            UploadDate   = DateTime.Now,
            UploadedBy   = uploadedBy,
            BranchId     = branchId,
            IsDeleted    = false
        };

        context.StudentDocuments.Add(studentDocument);
        await context.SaveChangesAsync();

        // تسجيل في سجل النشاط
        if (_activityLogService != null)
        {
            try
            {
                await _activityLogService.LogActionAsync(
                    "إضافة مستند",
                    "Student",
                    studentId.ToString(),
                    $"تم حفظ مستند ({documentType}) للمتدرب: {originalName} — المسار: {targetDir}");
            }
            catch { /* لا يجب أن يفشل الحفظ بسبب مشكلة في اللوج */ }
        }

        return studentDocument;
    }

    public async Task<bool> DeleteDocumentAsync(int documentId)
    {
        using var context = _contextFactory();
        var document = await context.StudentDocuments.FirstOrDefaultAsync(sd => sd.Id == documentId);
        if (document == null) return false;

        // حذف ناعم في قاعدة البيانات (للمراجعة والحماية)
        document.IsDeleted = true;
        await context.SaveChangesAsync();

        // محاولة حذف الملف الفعلي لتوفير المساحة
        try
        {
            string fullPath = GetDocumentFullPath(document);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "فشل حذف الملف الفعلي للمستند {Id} — البيانات محذوفة من قاعدة البيانات", documentId);
        }

        // تسجيل في سجل النشاط
        if (_activityLogService != null)
        {
            try
            {
                await _activityLogService.LogActionAsync(
                    "حذف مستند",
                    "Student",
                    document.StudentId.ToString(),
                    $"تم حذف مستند ({document.DocumentType}): {document.FileName}");
            }
            catch { }
        }

        return true;
    }

    public string GetDocumentFullPath(StudentDocument doc)
    {
        // إذا كان مسار كامل مخزَّن → استخدمه مباشرة
        if (Path.IsPathRooted(doc.RelativePath))
        {
            return doc.RelativePath;
        }

        // للتوافق مع البيانات القديمة المخزَّنة كمسار نسبي
        // نجرب أولاً مسار AppData، ثم مسار مجلد البرنامج القديم
        var appDataPath = Path.Combine(DefaultBaseDir, "..", doc.RelativePath.TrimStart('\\', '/'));
        var legacyPath  = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, doc.RelativePath);

        if (File.Exists(appDataPath)) return Path.GetFullPath(appDataPath);
        if (File.Exists(legacyPath))  return legacyPath;

        // إذا لم يوجد في أي منهما، أعِد المسار الافتراضي ليُظهر خطأ واضح
        return legacyPath;
    }

    /// <summary>
    /// التحقق من وجود الملف الفعلي للمستند
    /// </summary>
    public bool DocumentFileExists(StudentDocument doc)
    {
        try
        {
            return File.Exists(GetDocumentFullPath(doc));
        }
        catch
        {
            return false;
        }
    }
}
