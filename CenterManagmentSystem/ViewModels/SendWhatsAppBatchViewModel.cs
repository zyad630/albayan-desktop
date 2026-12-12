using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.ViewModels;

public partial class SendWhatsAppBatchViewModel : ObservableObject, IDisposable
{
    private readonly List<Student> _students;
    private readonly IWhatsAppService _whatsAppService;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IActivityLogService _activityLog;
    private readonly IGlobalState _globalState;
    private readonly IDialogService _dialogService;
    private readonly ICourseContext _courseContext;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    private ObservableCollection<MessageTemplate> templates = new();

    [ObservableProperty]
    private MessageTemplate? selectedTemplate;

    [ObservableProperty]
    private string previewText = string.Empty;

    [ObservableProperty]
    private bool isBusy;
    
    [ObservableProperty]
    private string statusMessage = string.Empty;

    public Action? CloseAction { get; set; }

    public int RecipientCount => _students.Count;

    public SendWhatsAppBatchViewModel(
        List<Student> students,
        IWhatsAppService whatsAppService,
        Func<AppDbContext> contextFactory,
        IActivityLogService activityLog,
        IGlobalState globalState,
        IDialogService dialogService,
        ICourseContext courseContext,
        string? defaultTemplateName = null)
    {
        _students = students;
        _whatsAppService = whatsAppService;
        _contextFactory = contextFactory;
        _activityLog = activityLog;
        _globalState = globalState;
        _dialogService = dialogService;
        _courseContext = courseContext;

        StatusMessage = $"سيتم الإرسال لـ {RecipientCount} متدرب";
        LoadTemplates();

        if (!string.IsNullOrEmpty(defaultTemplateName))
        {
            var target = Templates.FirstOrDefault(t => t.Name == defaultTemplateName);
            if (target != null)
            {
                SelectedTemplate = target;
            }
        }
    }

    private void LoadTemplates()
    {
        // Add Smart Template Option
        Templates.Add(new MessageTemplate 
        { 
            Name = "smart_auto_detect", 
            Category = "Smart", 
            Content = "🤖 تحديد تلقائي (غرامة / قطع خدمة / فصل) حسب التأخير", 
            LanguageCode = "ar" 
        });

        using var context = _contextFactory();
        var dbTemplates = context.MessageTemplates
            .AsNoTracking()
            .ToList();
        foreach (var t in dbTemplates) Templates.Add(t);
        SelectedTemplate = Templates.FirstOrDefault();
    }

    partial void OnSelectedTemplateChanged(MessageTemplate? value)
    {
        // Safe Fire-and-Forget wrapper
        _ = UpdatePreviewAsync();
    }

    private async Task UpdatePreviewAsync()
    {
        try
        {
            if (SelectedTemplate == null) 
            {
                PreviewText = string.Empty;
                return;
            }

            // Professional Preview: Use Real Data from first student
            var exampleStudent = _students.FirstOrDefault();
            if (exampleStudent == null) 
            {
                PreviewText = "لا يوجد متدربين للمعاينة.";
                return;
            }

            var courseName = _courseContext.CurrentCourse?.Name ?? "دورة تجريبية";
            
            // Logic to fetch REAL financial sample if relevant
            string amountStr = "0.00";
            string dateStr = DateTime.Now.ToString("yyyy-MM-dd");

            if (SelectedTemplate.Category == "Payment" || SelectedTemplate.Category == "Overdue" || SelectedTemplate.Category == "Upcoming" || SelectedTemplate.Category == "Smart")
            {
                var courseId = _courseContext.CurrentCourse?.Id;
                if (courseId.HasValue)
                {
                    using var context = _contextFactory();
                    var enrollment = await context.Enrollments
                        .Include(e => e.Installments)
                        .AsNoTracking()
                        .FirstOrDefaultAsync(e => e.StudentId == exampleStudent.Id && e.CourseId == courseId);
                    
                    if (enrollment != null)
                    {
                        var installment = enrollment.Installments.FirstOrDefault(i => !i.IsPaid) ?? enrollment.Installments.LastOrDefault();
                        if (installment != null)
                        {
                            amountStr = installment.Amount.ToString("N2");
                            dateStr = installment.DueDate.ToString("yyyy-MM-dd");
                        }
                    }
                }
            }

            var text = SelectedTemplate.Content
                .Replace("{0}", exampleStudent.Name)
                .Replace("{1}", courseName)
                .Replace("{2}", amountStr) 
                .Replace("{3}", dateStr);
            
            PreviewText = text + $"\n\n[معاينة حقيقية لبيانات المتدرب: {exampleStudent.Name}]";
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error updating WhatsApp preview");
            PreviewText = "خطأ في تحميل المعاينة";
        }
    }

    [RelayCommand]
    private async Task Send()
    {
        if (SelectedTemplate == null) return;
        
        IsBusy = true;
        StatusMessage = "جاري الإرسال...";
        int successCount = 0;
        int failCount = 0;
        var failedStudentsList = new List<string>();
        
        _cts = new CancellationTokenSource();

        try
        {
            // Fetch Enrollments for ALL students in one go if possible to optimize, 
            // but for safety/simplicity loop and fetch is okay for <100 students.
            // Actually, querying inside loop is bad for DB, but 'SendWhatsApp' rate limit is the bottleneck anyway.
            // We have a 5 msg/min limit in the single VM check. We should probably BYPASS or be aware of it.
            // The Evolution API handles queues usually, but if we spam it, it might block.
            // Let's go slow? Or just fire away.
            
            // Note: The previous rate limit check was per USER.
            // For batch send, we might trigger it. Let's ignore it for Admin or assume bulk permission?
            // Or just warn user.

            var courseId = _courseContext.CurrentCourse?.Id;
            var courseName = _courseContext.CurrentCourse?.Name ?? "N/A";

            // PERFORMANCE FIX: Batch fetch all enrollments and installments for students in one query
            var studentIds = _students.Select(s => s.Id).ToList();
            using var context = _contextFactory();
            var allEnrollments = await context.Enrollments
                .Include(e => e.Installments)
                .AsNoTracking()
                .Where(e => studentIds.Contains(e.StudentId) && e.CourseId == courseId)
                .ToDictionaryAsync(e => e.StudentId);

            int total = _students.Count;
            int current = 0;

            foreach (var student in _students)
            {
                current++;
                StatusMessage = $"جاري الإرسال ({current} من {total})...";

                if (string.IsNullOrWhiteSpace(student.Phone)) 
                {
                    failCount++;
                    failedStudentsList.Add($"{student.Name} (رقم هاتف مفقود)");
                    continue;
                }

                // Default to selected, but allow Smart Logic to override
                string currentTemplateName = SelectedTemplate.Name; 

                // 1. Prepare Params
                var paramsList = new List<string> { student.Name }; // {0}
                paramsList.Add(courseName); // {1}

                string amount = "0.00";
                string date = DateTime.Now.ToString("yyyy-MM-dd");

                // Logic for Amount {2} and Date {3}
                if (SelectedTemplate.Category == "Payment" || SelectedTemplate.Category == "Overdue" || SelectedTemplate.Category == "Upcoming" || SelectedTemplate.Category == "Smart")
                {
                    if (courseId != null)
                    {
                        allEnrollments.TryGetValue(student.Id, out var enrollment);

                        Installment? targetInstallment = null;

                        if (enrollment != null)
                        {
                            // === SMART AUTO-DETECT LOGIC (Local calculations, zero DB hits) ===
                            if (SelectedTemplate.Name == "smart_auto_detect")
                            {
                                // Find the most relevant unpaid installment
                                var unpaid = enrollment.Installments.Where(i => !i.IsPaid).OrderBy(i => i.DueDate).ToList();
                                targetInstallment = unpaid.FirstOrDefault();

                                if (targetInstallment != null)
                                {
                                    var daysDiff = (DateTime.Now.Date - targetInstallment.DueDate.Date).TotalDays;
                                    
                                    if (daysDiff <= 0 && daysDiff >= -3) currentTemplateName = "payment_upcoming"; 
                                    else if (daysDiff > 0 && daysDiff <= 14) currentTemplateName = "payment_overdue";
                                    else if (daysDiff > 14) currentTemplateName = "payment_severe";
                                    else currentTemplateName = "payment_upcoming"; 
                                }
                            }
                            // === STANDARD LOGIC ===
                            else if (SelectedTemplate.Name == "payment_overdue")
                            {
                                targetInstallment = enrollment.Installments
                                    .Where(i => !i.IsPaid && i.DueDate.Date < DateTime.Now.Date)
                                    .OrderBy(i => i.DueDate)
                                    .FirstOrDefault();
                            }
                            else if (SelectedTemplate.Name == "payment_due")
                            {
                                targetInstallment = enrollment.Installments
                                    .Where(i => !i.IsPaid && i.DueDate.Date == DateTime.Now.Date)
                                    .FirstOrDefault();
                            }
                            else if (SelectedTemplate.Name == "payment_upcoming")
                            {
                                targetInstallment = enrollment.Installments
                                    .Where(i => !i.IsPaid && i.DueDate.Date > DateTime.Now.Date)
                                    .OrderBy(i => i.DueDate)
                                    .FirstOrDefault();
                            }
                            // Fallback
                            if (targetInstallment == null)
                            {
                                targetInstallment = enrollment.Installments.FirstOrDefault(i => !i.IsPaid);
                            }

                            if (targetInstallment != null)
                            {
                                amount = targetInstallment.Amount.ToString("N2");
                                date = targetInstallment.DueDate.ToString("yyyy-MM-dd");
                            }
                        }
                    }
                }
                else if (SelectedTemplate.Name == "registration_confirmed")
                {
                     if (courseId != null && allEnrollments.TryGetValue(student.Id, out var enrollment))
                     {
                          date = enrollment.StartDate.ToString("yyyy-MM-dd");
                     }
                }

                paramsList.Add(amount); // {2}
                paramsList.Add(date);   // {3}

                // Send
                var (success, msg) = await _whatsAppService.SendTemplateMessageAsync(
                    student.Phone,
                    currentTemplateName, // Use dynamic name
                    SelectedTemplate.LanguageCode,
                    paramsList);

                if (success) successCount++;
                else 
                {
                    failCount++;
                    failedStudentsList.Add($"{student.Name} ({msg})");
                }

                // Log
                // Batch log or individual? Individual is safer for audit.
                // To save performance, maybe log in batch, but let's do simple.
                
                // Check for cancellation
                if (_cts.Token.IsCancellationRequested)
                {
                    StatusMessage = "تم إلغاء العملية.";
                    break;
                }

                // Professional Rate Limiting: 1.5 seconds between messages
                // This prevents "Flood" detection by WhatsApp API
                try 
                {
                    await Task.Delay(1500, _cts.Token);
                }
                catch (TaskCanceledException) { break; }
            }
            
            // Bulk Log
            var log = new ActivityLog
            {
                UserId = _globalState.CurrentUser?.Id ?? 0,
                Action = "WhatsApp Batch Send",
                EntityType = "Batch",
                EntityId = "0",
                CourseId = courseId ?? 0,
                Details = $"Sent Template '{SelectedTemplate.Name}' to {RecipientCount} students. Success: {successCount}, Failed: {failCount}.",
                Timestamp = DateTime.Now,
                BranchId = _globalState.CurrentBranchId ?? 0
            };
            using (var logContext = _contextFactory())
            {
                logContext.ActivityLogs.Add(log);
                await logContext.SaveChangesAsync();
            }

            string summary = $"اكتمل الإرسال.\nتم بنجاح: {successCount}\nفشل: {failCount}";
            if (failedStudentsList.Any())
            {
                summary += "\n\nالأسماء التي فشل الإرسال إليها:\n" + string.Join("\n", failedStudentsList.Take(10));
                if (failedStudentsList.Count > 10)
                {
                    summary += $"\n... و {failedStudentsList.Count - 10} آخرين";
                }
            }
            _dialogService.ShowInfo(summary);
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء الإرسال الجماعي: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
         if (IsBusy)
         {
             _cts?.Cancel();
             StatusMessage = "جاري الإلغاء...";
         }
         else
         {
             CloseAction?.Invoke();
         }
    }

    public void Dispose()
    {
        _cts?.Dispose();
    }
}
