using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace CenterManagmentSystem.ViewModels;

public partial class ImportViewModel : ObservableObject, IDisposable
{
    private readonly IImportService _importService;
    private readonly IStudentService _studentService;
    private readonly ICourseContext _courseContext;
    private readonly IGlobalState _globalState;
    private readonly IDialogService _dialogService;
    private readonly IPaymentService _paymentService;
    private readonly ISecurityService _securityService;
    private readonly Func<AppDbContext> _contextFactory;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BrowseCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private string _filePath = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BrowseCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private ObservableCollection<ImportResultItem> _logs = new();
    
    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public ImportViewModel(IImportService importService, IStudentService studentService, ICourseContext courseContext, IGlobalState globalState, IDialogService dialogService, IPaymentService paymentService, ISecurityService securityService, Func<AppDbContext> contextFactory)
    {
        _importService = importService;
        _studentService = studentService;
        _courseContext = courseContext;
        _globalState = globalState;
        _dialogService = dialogService;
        _paymentService = paymentService;
        _securityService = securityService;
        _contextFactory = contextFactory;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(CanManageStudents));

                BrowseCommand.NotifyCanExecuteChanged();
                ImportCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        _courseContext.CourseChanged += (s, e) =>
        {
            ImportCommand.NotifyCanExecuteChanged();
        };
    }

    public bool IsConnected => _globalState.IsConnected;
    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents == true;

    public void Dispose()
    {
        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }
    }

    private bool CanBrowse()
    {
        return !IsBusy && CanManageStudents;
    }

    private bool CanImport()
    {
        return !IsBusy &&
               CanManageStudents &&
               !string.IsNullOrWhiteSpace(FilePath) &&
               _courseContext.CurrentCourse != null;
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    public void Browse()
    {
        var dialog = new OpenFileDialog { Filter = "Excel Files|*.xlsx;*.xls" };
        if (dialog.ShowDialog() == true)
        {
            FilePath = dialog.FileName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    public async Task Import()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath))
        {
            _dialogService.ShowError("يرجى اختيار ملف صحيح.");
            return;
        }

        if (_courseContext.CurrentCourse == null)
        {
            _dialogService.ShowError("يجب اختيار دورة تدريبية أولاً.");
            return;
        }

        IsBusy = true;
        Logs.Clear();
        Logs.Add(new ImportResultItem { Message = "بدء عملية الاستيراد...", Status = "Info" });

        try
        {
            var students = await _importService.ParseStudentsFromExcelAsync(FilePath);
            if (students.Count == 0) return;
            
            Logs.Add(new ImportResultItem { Message = $"تم قراءة {students.Count} صف. جاري فحص البيانات...", Status = "Info" });

            HashSet<string> existingNormalizedPhones;
            HashSet<string> alreadyEnrolledNormalizedPhones;
            long lastCode = 0;

            using (var context = _contextFactory())
            {
                var branchId = _globalState.CurrentBranchId;
                var courseId = _courseContext.CurrentCourse.Id;

                // Get DB baseline
                var branchStudents = await context.Students
                    .AsNoTracking()
                    .Where(s => s.BranchId == branchId)
                    .Select(s => new { s.NormalizedPhone, s.Code, IsEnrolled = s.Enrollments.Any(e => e.CourseId == courseId && !e.IsArchived) })
                    .ToListAsync();

                existingNormalizedPhones = new HashSet<string>(branchStudents.Select(s => s.NormalizedPhone), StringComparer.OrdinalIgnoreCase);
                alreadyEnrolledNormalizedPhones = new HashSet<string>(branchStudents.Where(x => x.IsEnrolled).Select(x => x.NormalizedPhone), StringComparer.OrdinalIgnoreCase);
                
                // Get the physical max code to start from
                var maxGlobalCode = await context.Students
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Select(s => s.Code)
                    .ToListAsync();

                if (maxGlobalCode.Any())
                {
                    var maxKnown = maxGlobalCode.Max(c => long.TryParse(c, out long val) ? val : 0);
                    lastCode = maxKnown;
                }
            }

            await Task.Run(async () =>
            {
                int added = 0;
                int skipped = 0;
                int warnings = 0;
                var currentCourse = _courseContext.CurrentCourse;
                var branchId = _globalState.CurrentBranchId ?? 0;

                using var context = _contextFactory();
                
                foreach (var dto in students)
                {
                    try 
                    {
                        // 1. Precise Normalization for matching
                        var phone = (dto.Phone ?? string.Empty).Trim();
                        var parentPhone = (dto.ParentPhone ?? string.Empty).Trim();
                        var normPhone = _securityService.Normalize(!string.IsNullOrWhiteSpace(phone) ? phone : parentPhone);

                        if (alreadyEnrolledNormalizedPhones.Contains(normPhone))
                        {
                            await App.Current.Dispatcher.InvokeAsync(() => Logs.Add(new ImportResultItem { Message = $"تخطي: {dto.Name} مسجل بالفعل في هذه الدورة.", Status = "Skipped" }));
                            skipped++;
                            continue;
                        }

                        if (existingNormalizedPhones.Contains(normPhone))
                        {
                            await App.Current.Dispatcher.InvokeAsync(() => Logs.Add(new ImportResultItem { Message = $"تنبيه: {dto.Name} موجود بالفعل في المركز كمتدرب سابق. (تم التخطي للأمان)", Status = "Warning" }));
                            warnings++;
                            continue;
                        }

                        // 2. National ID (Plain text as per user request)
                        var finalNid = dto.NationalId?.Trim() ?? string.Empty;

                        // 3. New Student with Safe Code
                        var newStudent = new Student
                        {
                            Name = dto.Name.Trim(),
                            Phone = phone,
                            ParentPhone = parentPhone,
                            Code = string.IsNullOrWhiteSpace(dto.Code) ? (++lastCode).ToString() : dto.Code.Trim(),
                            NationalId = finalNid,
                            Notes = dto.Notes,
                            BranchId = branchId,
                            RegistrationDate = dto.RegistrationDate ?? DateTime.Now,
                            NormalizedName = _securityService.Normalize(dto.Name),
                            NormalizedPhone = normPhone
                        };

                        var excelTotal = (dto.TotalAgreedPrice ?? 0m);
                        var excelRemaining = (dto.RemainingAmount ?? 0m);
                        var computedTotal = (excelTotal > 0 && excelRemaining > 0)
                            ? (excelTotal + excelRemaining)
                            : (excelTotal > 0 ? excelTotal : 0m);

                        var enrollment = new Enrollment
                        {
                            CourseId = currentCourse.Id,
                            BranchId = branchId,
                            StartDate = newStudent.RegistrationDate,
                            TotalAgreedPrice = computedTotal > 0 ? computedTotal : currentCourse.DefaultPrice
                        };

                        var dueBase = enrollment.StartDate.Date;
                        decimal plannedTotal = 0m;

                        if ((dto.DownPaymentAmount ?? 0m) > 0)
                        {
                            var dp = dto.DownPaymentAmount!.Value;
                            plannedTotal += dp;
                            enrollment.Installments.Add(new Installment
                            {
                                Amount = dp,
                                OriginalPlannedAmount = dp,
                                DueDate = dueBase,
                                IsDownPayment = true,
                                BranchId = branchId
                            });
                        }

                        if (dto.InstallmentAmounts?.Any() == true)
                        {
                            for (var idx = 0; idx < dto.InstallmentAmounts.Count; idx++)
                            {
                                var amt = dto.InstallmentAmounts[idx];
                                plannedTotal += amt;
                                enrollment.Installments.Add(new Installment
                                {
                                    Amount = amt,
                                    OriginalPlannedAmount = amt,
                                    DueDate = dueBase.AddMonths(idx + 1),
                                    BranchId = branchId
                                });
                            }
                        }
                        else
                        {
                            plannedTotal += enrollment.TotalAgreedPrice;
                            enrollment.Installments.Add(new Installment
                            {
                                Amount = enrollment.TotalAgreedPrice,
                                OriginalPlannedAmount = enrollment.TotalAgreedPrice,
                                DueDate = dueBase.AddMonths(1),
                                BranchId = branchId
                            });
                        }

                        var remainingPlan = Math.Round(enrollment.TotalAgreedPrice - plannedTotal, 2);
                        if (remainingPlan > 0)
                        {
                            var monthsCount = Math.Max(1, enrollment.Installments.Count(i => !i.IsDownPayment));
                            enrollment.Installments.Add(new Installment
                            {
                                Amount = remainingPlan,
                                OriginalPlannedAmount = remainingPlan,
                                DueDate = dueBase.AddMonths(monthsCount + 1),
                                BranchId = branchId
                            });
                        }

                        newStudent.Enrollments.Add(enrollment);
                        context.Students.Add(newStudent);

                        // Save first to get IDs (StudentId / EnrollmentId / InstallmentId)
                        await context.SaveChangesAsync();

                        // Payments (AFTER SAVE) to avoid FK_Payments_Enrollments_EnrollmentId
                        var derivedPaid = plannedTotal;
                        decimal totalPaidToAllocate = dto.TotalPaidAmount ?? derivedPaid;
                        decimal remainingPaid = totalPaidToAllocate;
                        if (remainingPaid > 0)
                        {
                            foreach (var inst in enrollment.Installments.OrderByDescending(i => i.IsDownPayment))
                            {
                                if (remainingPaid <= 0) break;

                                var instCap = Math.Max(0, inst.Amount);
                                var pay = Math.Min(remainingPaid, instCap);
                                if (pay <= 0) continue;

                                remainingPaid -= pay;

                                var payment = new Payment
                                {
                                    InstallmentId = inst.Id,
                                    EnrollmentId = enrollment.Id,
                                    Amount = pay,
                                    PaymentDate = enrollment.StartDate,
                                    ReceiptNumber = $"IMP-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}",
                                    Note = "استيراد - بدون تاريخ دفع (يحتاج ضبط)",
                                    BranchId = branchId,
                                    UserId = _globalState.CurrentUser?.Id
                                };

                                context.Payments.Add(payment);
                                inst.Payments.Add(payment);
                            }
                            await context.SaveChangesAsync();
                        }

                        // CRITICAL FIX: Run authoritative sequential allocation logic on imported installments
                        // to ensure IsPaid and AllocatedAmount are correctly persisted in the database!
                        var sortedInsts = enrollment.Installments
                            .OrderBy(i => i.DueDate)
                            .ThenBy(i => i.Id)
                            .ToList();

                        decimal remainingToAllocate = Math.Max(0, Math.Round(totalPaidToAllocate, 2));
                        int instCount = 1;

                        for (int i = 0; i < sortedInsts.Count; i++)
                        {
                            var inst = sortedInsts[i];
                            decimal baseline = Math.Max(0, Math.Round(inst.Amount, 2));
                            inst.Amount = baseline;

                            if (inst.IsDownPayment) inst.DisplayNumber = 0;
                            else inst.DisplayNumber = instCount++;

                            var allocatedToThis = Math.Min(remainingToAllocate, baseline);
                            inst.AllocatedAmount = allocatedToThis;
                            inst.IsPaid = allocatedToThis >= (baseline - 0.05m);

                            remainingToAllocate = Math.Round(remainingToAllocate - allocatedToThis, 2);
                        }

                        if (remainingToAllocate > 0 && sortedInsts.Count > 0)
                        {
                            var lastInst = sortedInsts.Last();
                            lastInst.AllocatedAmount += remainingToAllocate;
                            lastInst.IsPaid = true;
                        }

                        await context.SaveChangesAsync();
                        
                        // Save in small batches to balance speed and UI updates
                        if (added % 10 == 0) await context.SaveChangesAsync();

                        App.Current.Dispatcher.Invoke(() => Logs.Add(new ImportResultItem { Message = $"نجاح: تم إضافة {dto.Name} ماليًا.", Status = "Success" }));
                        added++;
                        existingNormalizedPhones.Add(normPhone);
                    }
                    catch (DbUpdateException ex)
                    {
                        var sb = new StringBuilder();
                        sb.Append(ex.Message);
                        if (ex.InnerException != null)
                        {
                            sb.Append(" | Inner: ");
                            sb.Append(ex.InnerException.Message);
                        }
                        await App.Current.Dispatcher.InvokeAsync(() => Logs.Add(new ImportResultItem { Message = $"خطأ في {dto.Name}: {sb}", Status = "Error" }));
                    }
                    catch (Exception ex)
                    {
                        await App.Current.Dispatcher.InvokeAsync(() => Logs.Add(new ImportResultItem { Message = $"خطأ في {dto.Name}: {ex.Message}", Status = "Error" }));
                    }
                }
                
                await context.SaveChangesAsync();
                await App.Current.Dispatcher.InvokeAsync(() => Logs.Add(new ImportResultItem { Message = $"النتيجة: استيراد {added}، تخطي {skipped}، تنبيهات {warnings}.", Status = "Success" }));
            });
        }
        catch (Exception ex)
        {
             Logs.Add(new ImportResultItem { Message = $"خطأ فادح: {ex.Message}", Status = "Error" });
             _dialogService.ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public class ImportResultItem
{
    public string Message { get; set; } = string.Empty;
    public string Status { get; set; } = "Info"; // Success, Error, Warning, Skipped
}
