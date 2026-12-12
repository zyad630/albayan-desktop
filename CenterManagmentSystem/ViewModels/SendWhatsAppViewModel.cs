using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.ViewModels;

public partial class SendWhatsAppViewModel : ObservableObject
{
    private readonly Student _student;
    private readonly IWhatsAppService _whatsAppService;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IActivityLogService _activityLog;
    private readonly IGlobalState _globalState;
    private readonly IDialogService _dialogService;
    private readonly ICourseContext _courseContext;

    [ObservableProperty]
    private ObservableCollection<RecipientOption> recipientOptions = new();

    [ObservableProperty]
    private RecipientOption? selectedRecipient;

    [ObservableProperty]
    private ObservableCollection<MessageTemplate> templates = new();

    [ObservableProperty]
    private MessageTemplate? selectedTemplate;

    [ObservableProperty]
    private string previewText = string.Empty;

    [ObservableProperty]
    private bool isModified;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string connectionStatus = "جاري التحقق من الاتصال...";

    [ObservableProperty]
    private bool isConnectedToWhatsapp;

    public Action? CloseAction { get; set; }

    public SendWhatsAppViewModel(
        Student student,
        IWhatsAppService whatsAppService,
        Func<AppDbContext> contextFactory,
        IActivityLogService activityLog,
        IGlobalState globalState,
        IDialogService dialogService,
        ICourseContext courseContext)
    {
        _student = student;
        _whatsAppService = whatsAppService;
        _contextFactory = contextFactory;
        _activityLog = activityLog;
        _globalState = globalState;
        _dialogService = dialogService;
        _courseContext = courseContext;

        LoadRecipients();
        LoadTemplates();
        _ = CheckConnectionAsync();
    }

    [RelayCommand]
    public async Task CheckConnectionAsync()
    {
        ConnectionStatus = "جاري الفحص...";
        var result = await _whatsAppService.TestConnectionAsync();
        IsConnectedToWhatsapp = result.IsSuccess;
        ConnectionStatus = result.IsSuccess ? "✅ متصل" : "❌ غير متصل (تحقق من الإعدادات)";
    }

    private void LoadRecipients()
    {
        RecipientOptions.Add(new RecipientOption { Name = "المتدرب", PhoneNumber = _student.Phone, Type = "Trainee" });
        
        if (!string.IsNullOrWhiteSpace(_student.ParentPhone))
        {
            RecipientOptions.Add(new RecipientOption { Name = "ولي الأمر", PhoneNumber = _student.ParentPhone, Type = "Guardian" });
        }

        SelectedRecipient = RecipientOptions.FirstOrDefault();
    }

    private void LoadTemplates()
    {
        // Load from DB
        using var context = _contextFactory();
        var dbTemplates = context.MessageTemplates
            .AsNoTracking()
            .ToList();
        
        if (!dbTemplates.Any())
        {
            // Fallback / Seed in memory if DB empty for MVP
            dbTemplates.Add(new MessageTemplate { Id = 0, Name = "hello_world", Alias = "Welcome (Test)", Content = "Hello World", Category = "General" });
            dbTemplates.Add(new MessageTemplate { Id = 0, Name = "payment_reminder", Alias = "تذكير قسط", Content = "مرحباً {0}، نود تذكيركم بموعد القسط.", Category = "Upcoming" });
            dbTemplates.Add(new MessageTemplate { Id = 0, Name = "payment_overdue", Alias = "تنبيه تأخير", Content = "مرحباً {0}، لديكم قسط متأخر بقيمة {1}.", Category = "Overdue" });
        }

        foreach (var t in dbTemplates) Templates.Add(t);
        SelectedTemplate = Templates.FirstOrDefault();
    }

    partial void OnSelectedTemplateChanged(MessageTemplate? value)
    {
        _ = UpdatePreviewAsync();
    }

    private bool _isSettingTemplate;

    private async Task UpdatePreviewAsync()
    {
        if (SelectedTemplate == null) 
        {
            PreviewText = string.Empty;
            IsModified = false;
            return;
        }

        try 
        {
            _isSettingTemplate = true;
            var courseName = _courseContext.CurrentCourse?.Name ?? "دورة تجريبية";
            
            string amountStr = "0.00";
            string dateStr = DateTime.Now.ToString("yyyy-MM-dd");

            // Fetch Real Data if it's a financial template
            if (SelectedTemplate.Category == "Payment" || SelectedTemplate.Category == "Overdue" || SelectedTemplate.Category == "Upcoming")
            {
                var courseId = _courseContext.CurrentCourse?.Id;
                if (courseId.HasValue)
                {
                    using var context = _contextFactory();
                    var enrollment = await context.Enrollments
                        .Include(e => e.Installments)
                        .AsNoTracking()
                        .FirstOrDefaultAsync(e => e.StudentId == _student.Id && e.CourseId == courseId);
                    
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

            var text = SelectedTemplate.Content;
            
            // New Named Placeholders
            text = text.Replace("[اسم_الطالب]", _student.Name)
                       .Replace("[اسم_الدورة]", courseName)
                       .Replace("[التاريخ]", DateTime.Now.ToString("yyyy-MM-dd"))
                       .Replace("[المبلغ]", amountStr)
                       .Replace("[تاريخ_الاستحقاق]", dateStr);

            // Legacy {0} style support
            text = text.Replace("{0}", _student.Name)
                       .Replace("{1}", courseName)
                       .Replace("{2}", amountStr)
                       .Replace("{3}", dateStr);

            PreviewText = text;
            IsModified = false;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error updating WhatsApp preview");
            PreviewText = SelectedTemplate.Content;
            IsModified = false;
        }
        finally
        {
            _isSettingTemplate = false;
        }
    }

    partial void OnPreviewTextChanged(string value)
    {
        if (!_isSettingTemplate)
        {
            IsModified = true;
        }
    }

    [RelayCommand]
    public void InsertPlaceholder(string placeholder)
    {
        PreviewText += " " + placeholder;
        IsModified = true;
    }

    [RelayCommand]
    private async Task Send()
    {
        if (SelectedRecipient == null || SelectedTemplate == null) return;
        if (string.IsNullOrWhiteSpace(SelectedRecipient.PhoneNumber)) 
        {
            _dialogService.ShowError("رقم الهاتف غير موجود");
            return;
        }

        IsBusy = true;
        try
        {
            using var context = _contextFactory();

            // Rate Limiting (5 messages per minute)
            var userId = _globalState.CurrentUser?.Id ?? 0;
            var cutOff = DateTime.Now.AddMinutes(-1);
            var recentCount = await context.ActivityLogs
                .CountAsync(l => l.UserId == userId 
                                 && l.Action == "WhatsApp Send" 
                                 && l.Timestamp > cutOff);

            if (recentCount >= 5)
            {
                _dialogService.ShowError("تم تجاوز حد الإرسال المسموح (5 رسائل في الدقيقة). الرجاء الانتظار.");
                return;
            }

            // 1. Prepare Parameters
            // Convention: {0}=Name, {1}=Course, {2}=Amount, {3}=Date
            var paramsList = new List<string> { _student.Name };
            
            var courseName = _courseContext.CurrentCourse?.Name ?? "N/A";
            paramsList.Add(courseName); // {1}

            // Logic for Amount {2} and Date {3}
            string amount = "0.00";
            string date = DateTime.Now.ToString("yyyy-MM-dd");

            if (SelectedTemplate.Category == "Payment" || SelectedTemplate.Category == "Overdue" || SelectedTemplate.Category == "Upcoming")
            {
                 var courseId = _courseContext.CurrentCourse?.Id;
                 if (courseId != null)
                 {
                    var enrollment = await context.Enrollments
                        .Include(e => e.Installments)
                        .FirstOrDefaultAsync(e => e.StudentId == _student.Id && e.CourseId == courseId);

                    if (enrollment != null)
                    {
                        Installment? targetInstallment = null;

                        if (SelectedTemplate.Name == "payment_overdue")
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
                        // Default Fallback to any unpaid if not specific?
                        // For now sticking to specific logic to avoid confusion.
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
                 // For registration, maybe date is StartDate?
                 var courseId = _courseContext.CurrentCourse?.Id;
                 if (courseId != null)
                 {
                      var enrollment = await context.Enrollments
                        .FirstOrDefaultAsync(e => e.StudentId == _student.Id && e.CourseId == courseId);
                      if (enrollment != null) date = enrollment.StartDate.ToString("yyyy-MM-dd");
                 }
            }

            paramsList.Add(amount); // {2}
            paramsList.Add(date);   // {3}

            // Advanced replacement for Final Text
            var finalText = PreviewText;
            if (!string.IsNullOrWhiteSpace(finalText))
            {
                finalText = finalText.Replace("[اسم_الطالب]", _student.Name)
                                     .Replace("[اسم_الدورة]", courseName)
                                     .Replace("[المبلغ]", amount)
                                     .Replace("[التاريخ]", DateTime.Now.ToString("yyyy-MM-dd"))
                                     .Replace("[تاريخ_الاستحقاق]", date);
            }

            // 2. Send
            bool success;
            string msg;

            // If it's a legacy Cloud API template send (no manual edit or specific name)
            // Or if we want to use the new SendTextMessageAsync (recommended for Evolution)
            if (_whatsAppService is WhatsAppService wa && (wa.IsEvolutionApiConfigured || wa.IsMiddlewareConfigured))
            {
                // ALWAYS use custom text for Evolution/Middleware to allow full user control
                (success, msg) = await _whatsAppService.SendTextMessageAsync(SelectedRecipient.PhoneNumber, finalText);
            }
            else
            {
                // Fallback for Cloud API which REQUIRES registered templates
                (success, msg) = await _whatsAppService.SendTemplateMessageAsync(
                    SelectedRecipient.PhoneNumber,
                    SelectedTemplate.Name,
                    SelectedTemplate.LanguageCode,
                    paramsList);
            }

            // 3. Log
            var log = new ActivityLog
            {
                UserId = _globalState.CurrentUser?.Id ?? 0,
                Action = "WhatsApp Send",
                EntityType = "Student",
                EntityId = _student.Id.ToString(),
                CourseId = _courseContext.CurrentCourse?.Id ?? 0, // Using context
                Details = $"To: {SelectedRecipient.Name} ({SelectedRecipient.PhoneNumber}) | Template: {SelectedTemplate.Name} | Status: {(success ? "Success" : "Failed")}: {msg}",
                Timestamp = DateTime.Now,
                BranchId = _globalState.CurrentBranchId ?? 0
            };
            context.ActivityLogs.Add(log);
            await context.SaveChangesAsync();

            if (success)
            {
                _dialogService.ShowInfo("تم الإرسال بنجاح!");
                CloseAction?.Invoke();
            }
            else
            {
                _dialogService.ShowError($"فشل الإرسال: {msg}");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseAction?.Invoke();
    }

}

public class RecipientOption
{
    public string Name { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string Type { get; set; } = "Student"; // Student or Guardian
}
