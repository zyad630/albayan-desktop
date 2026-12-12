namespace CenterManagmentSystem.Models;

/// <summary>
/// يمثل عنصر في طابور المزامنة - يسجل كل العمليات التي تمت أثناء انقطاع الاتصال
/// لإعادة ترحيلها للسيرفر المركزي بمجرد عودة الشبكة.
/// </summary>
public class SyncQueueItem
{
    public int Id { get; set; }

    /// <summary>نوع الكيان: Student, Enrollment, Payment, Expense, Course</summary>
    public string EntityType { get; set; } = string.Empty;

    /// <summary>نوع العملية: Create, Update, Delete</summary>
    public string ActionType { get; set; } = string.Empty;

    /// <summary>المعرف المؤقت المحلي (مثل "Student_-1")</summary>
    public string TempEntityId { get; set; } = string.Empty;

    /// <summary>البيانات كاملة بصيغة JSON</summary>
    public string PayloadJson { get; set; } = string.Empty;

    /// <summary>وقت إنشاء العملية</summary>
    public DateTime Timestamp { get; set; } = DateTime.Now;

    /// <summary>هل تمت معالجة هذا العنصر؟</summary>
    public bool IsProcessed { get; set; }

    /// <summary>عدد محاولات الإرسال</summary>
    public int RetryCount { get; set; }

    /// <summary>رسالة الخطأ الأخيرة (إن وجدت)</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>اسم المستخدم الذي أجرى العملية</summary>
    public string? Username { get; set; }

    /// <summary>معرف الفرع</summary>
    public int BranchId { get; set; }
}
