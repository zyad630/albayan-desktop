using System.Collections.ObjectModel;
using System.Windows;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using CenterManagmentSystem.Data;
using System.ComponentModel;

namespace CenterManagmentSystem.ViewModels;

public partial class StudentDetailViewModel : ObservableObject, IDisposable
{
    private readonly IStudentService _studentService;
    private readonly IPaymentService _paymentService;
    private readonly IEnrollmentService _enrollmentService;
    private readonly IReceiptService _receiptService;

    [ObservableProperty]
    private Student _student;

    [ObservableProperty]
    private ObservableObject? _parentViewModel;

    private readonly IDialogService _dialogService;
    private readonly IRefreshService _refreshService;
    private readonly IConfigService _config;
    private readonly IGlobalState _globalState;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly Func<Action, ConfirmAdminPasswordViewModel> _confirmAdminPasswordFactory;
    private readonly Func<Enrollment, GradeManagementViewModel> _gradeManagementFactory;
    private readonly IFinancialCalculator _financialCalculator;

    private PropertyChangedEventHandler? _globalStatePropertyChangedHandler;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkPaidCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenEditInstallmentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddNewEnrollmentCommand))]
    [NotifyCanExecuteChangedFor(nameof(EditGradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnenrollEnrollmentCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteStudentCommand))]
    private bool _isLoading;

    public bool IsConnected => _globalState?.IsConnected ?? false;
    public bool IsAdmin => _globalState?.CurrentUser?.Role == UserRole.Admin;
    public bool CanManageStudents => _globalState?.CurrentUser?.CanManageStudents ?? false;
    public bool CanManageEnrollments => _globalState?.CurrentUser?.CanManageEnrollments ?? false;
    public bool CanManagePayments => _globalState?.CurrentUser?.CanManagePayments ?? false;

    public StudentDetailViewModel(Student student, IStudentService studentService, IPaymentService paymentService, IEnrollmentService enrollmentService, IReceiptService receiptService, ObservableObject? parentViewModel, IDialogService dialogService, IGlobalState globalState, IRefreshService refreshService, IConfigService config, Func<Action, ConfirmAdminPasswordViewModel> confirmAdminPasswordFactory, Func<AppDbContext> contextFactory, Func<Enrollment, GradeManagementViewModel> gradeManagementFactory, IFinancialCalculator financialCalculator)
    {
        _student = student;
        _studentService = studentService;
        _paymentService = paymentService;
        _enrollmentService = enrollmentService;
        _receiptService = receiptService;
        _parentViewModel = parentViewModel;
        _dialogService = dialogService;
        _globalState = globalState;
        _refreshService = refreshService;
        _config = config;
        _confirmAdminPasswordFactory = confirmAdminPasswordFactory;
        _contextFactory = contextFactory;
        _gradeManagementFactory = gradeManagementFactory;
        _financialCalculator = financialCalculator;

        _ = LoadDetails();

        _refreshService.StartAutoRefresh(LoadDetails, _config.Settings.AutoRefreshIntervalSeconds);

        // AUTO REFRESH MESSAGING
        WeakReferenceMessenger.Default.Register<StudentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDetails);
        });

        WeakReferenceMessenger.Default.Register<PaymentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDetails);
        });

        WeakReferenceMessenger.Default.Register<EnrollmentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDetails);
        });
        // Subscribe to IsConnected changes to update UI state
        if (_globalState is INotifyPropertyChanged npc)
        {
            _globalStatePropertyChangedHandler = (s, e) => 
            {
                if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
                {
                    OnPropertyChanged(nameof(IsConnected));
                    OnPropertyChanged(nameof(IsAdmin));
                    OnPropertyChanged(nameof(CanManageStudents));
                    OnPropertyChanged(nameof(CanManageEnrollments));
                    OnPropertyChanged(nameof(CanManagePayments));

                    MarkPaidCommand.NotifyCanExecuteChanged();
                    OpenEditInstallmentsCommand.NotifyCanExecuteChanged();
                    AddNewEnrollmentCommand.NotifyCanExecuteChanged();
                    EditGradeCommand.NotifyCanExecuteChanged();
                    UnenrollEnrollmentCommand.NotifyCanExecuteChanged();
                    DeleteStudentCommand.NotifyCanExecuteChanged();
                }
            };
            npc.PropertyChanged += _globalStatePropertyChangedHandler;
        }
    }

    public void Dispose()
    {
        try
        {
            _refreshService.StopAutoRefresh();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentDetailViewModel: Failed to stop auto refresh during disposal"); }

        try
        {
            if (_globalState is INotifyPropertyChanged npc && _globalStatePropertyChangedHandler != null)
            {
                npc.PropertyChanged -= _globalStatePropertyChangedHandler;
                _globalStatePropertyChangedHandler = null;
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentDetailViewModel: Failed to unsubscribe from GlobalState during disposal"); }
    }

    [RelayCommand]
    public void Refresh()
    {
        _ = LoadDetails();
    }

    private async Task LoadDetails()
    {
        if (Student == null || IsLoading) return;

        IsLoading = true;
        try 
        {
            var updatedStudent = await _studentService.GetByIdWithDetailsAsync(Student.Id);
            if (updatedStudent != null)
            {
                // Sync financial calculator logic so it matches the InstallmentPaymentViewModel perfectly
                foreach (var enrollment in updatedStudent.Enrollments)
                {
                    var summary = _financialCalculator.CalculateEnrollment(enrollment);
                    var byId = summary.Lines.ToDictionary(l => l.InstallmentId);
                    foreach (var inst in enrollment.Installments)
                    {
                        if (byId.TryGetValue(inst.Id, out var line))
                        {
                            inst.IsPaid = line.IsPaid;
                            inst.AllocatedAmount = line.PaidAmount;
                            inst.DisplayNumber = line.DisplayNumber;
                        }
                    }
                }
                
                Student = updatedStudent;
                OnPropertyChanged(nameof(Student)); // Force UI refresh
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to refresh student details");
            // Only show error if NOT an auto-refresh? 
            // Or just log it. Automated refresh should be silent.
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void GoBack()
    {
        if (ParentViewModel != null)
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(ParentViewModel));
            return;
        }

        var fallback = App.Current?.Services?.GetService(typeof(StudentListViewModel)) as StudentListViewModel;
        if (fallback != null)
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(fallback));
            return;
        }

        _dialogService.ShowWarning("لا يمكن الرجوع للشاشة السابقة حالياً.");
    }

    private bool CanMarkPaid(Installment? installment)
    {
        return !IsLoading &&
               CanManagePayments &&
               installment != null &&
               !installment.IsPaid;
    }

    [RelayCommand(CanExecute = nameof(CanMarkPaid))]
    public async Task MarkPaid(Installment installment)
    {
        if (IsLoading) return;

        if (installment == null || installment.IsPaid) return;

        // Ask for Payment Method
        var options = new Dictionary<string, PaymentMethod>
        {
            { "نقدي (الخزنة اليومية)", PaymentMethod.Cash },
            { "كاش / محفظة (خارج الخزنة)", PaymentMethod.VodafoneCash },
            { "فيزا / بنك", PaymentMethod.Visa }
        };
        
        // Wait, AskForSelection<T> returns T? (Nullable<T>). 
        // If T is PaymentMethod (Result is ValueType), it is Nullable<PaymentMethod>.
        // Check for null.
        
        PaymentMethod? selectedMethod = _dialogService.AskForSelection<PaymentMethod>(
             "اختر طريقة الدفع (نقدي في الخزنة أو محفظة إلكترونية):", 
             "تسجيل دفع", 
             options);

        if (selectedMethod == null) return; // Cancelled

        try
        {
            // Explicitly define tuple
            (bool success, string message, var transactionId) = await _paymentService.ProcessPaymentAsync(
                installmentId: installment.Id, 
                amount: installment.Amount, 
                method: selectedMethod.Value, 
                note: "Quick Payment",
                expectedRowVersion: installment.RowVersion 
            );

            if (success)
            {
                _dialogService.ShowInfo("تم تسجيل الدفع بنجاح.");
                await LoadDetails(); // Refresh
            }
            else
            {
                _dialogService.ShowError(message);
            }
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            _dialogService.ShowWarning("تم تعديل البيانات بواسطة مستخدم آخر. جاري التحديث...");
            await LoadDetails(); // Force Refresh
        }
        catch (Exception ex)
        {
             _dialogService.ShowError($"خطأ: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task PrintReceipt(Installment installment)
    {
        if (installment == null || !installment.IsPaid) return;

        var payment = installment.Payments?.OrderByDescending(p => p.Id).FirstOrDefault();
        
        // If payment is not in local collection (lazy loading or newly added), fetch it.
        if (payment == null)
        {
             // Try to find ANY payment for this installment in the DB
             using var context = _contextFactory();
             payment = context.Payments.Where(p => p.InstallmentId == installment.Id).OrderByDescending(p => p.Id).FirstOrDefault();
        }

        if (payment == null)
            payment = new Payment { Amount = installment.Amount, PaymentDate = DateTime.Now, ReceiptNumber = "لم يتم الإصدار" };

        var enrollment = Student.Enrollments.FirstOrDefault(e => e.Installments.Any(i => i.Id == installment.Id));
        if (enrollment == null) return;
        var course = enrollment.Course;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            // Bypass options window per user request
            _receiptService.PrintReceipt(payment, Student, course, installment);
        });
    }

    [RelayCommand(CanExecute = nameof(CanOpenEditInstallments))]
    public void OpenEditInstallments(Enrollment enrollment)
    {
        if (enrollment == null) return;

        var confirm = _dialogService.Confirm($"هل أنت متأكد من تغيير خطة أقساط الطالب {Student.Name}؟\nسيتم مسح الأقساط غير المدفوعة وإعادة جدولتها بناءً على العدد الجديد.", "تعديل خطة الأقساط");
        if (!confirm) return;

        var vm = new EditInstallmentPlanViewModel(enrollment, _enrollmentService, _dialogService);
        var dialog = new Views.EditInstallmentPlanDialog { DataContext = vm };
        vm.CloseAction = async () => {
            dialog.Close();
            await LoadDetails(); 
        };
        dialog.ShowDialog();
    }

    private bool CanOpenEditInstallments(Enrollment? enrollment)
    {
        return !IsLoading && CanManageEnrollments && enrollment != null;
    }

    [RelayCommand(CanExecute = nameof(CanAddNewEnrollment))]
    public void AddNewEnrollment()
    {
        // Use DI instead of new ViewModel()
        var services = App.Current.Services;
        var enrollmentVm = services.GetRequiredService<EnrollmentViewModel>();
        
        enrollmentVm.PreSelectStudent(Student);
        enrollmentVm.ReturnToDetailsForStudentId = Student.Id; // Ensure we come back here
        WeakReferenceMessenger.Default.Send(new NavigationMessage(enrollmentVm));
    }

    private bool CanAddNewEnrollment()
    {
        return !IsLoading && CanManageEnrollments;
    }

    private bool CanEditGrade(Enrollment? enrollment)
    {
        return !IsLoading && CanManageEnrollments && enrollment != null;
    }

    [RelayCommand(CanExecute = nameof(CanEditGrade))]
    public void EditGrade(Enrollment enrollment)
    {
        if (enrollment == null) return;

        var gradeVm = _gradeManagementFactory(enrollment);
        var gradeDialog = new Views.GradeManagementDialog { DataContext = gradeVm };
        gradeVm.CloseAction = () => {
             gradeDialog.Close();
             _ = LoadDetails(); // Reload to see new grade summary
        };
        gradeDialog.ShowDialog();
    }

    [RelayCommand(CanExecute = nameof(CanUnenrollEnrollment))]
    public async Task UnenrollEnrollment(Enrollment enrollment)
    {
        if (enrollment == null || IsLoading) return;

        var options = new Dictionary<string, string>
        {
            { "أرشفة / سحب متدرب (إيقاف الحضور مع حفظ التاريخ)", "archive" }
        };

        var choice = _dialogService.AskForSelection<string>(
            $"كيف ترغب في معالجة خروج الطالب {Student.Name} من دورة {enrollment.Course.Name}؟",
            "إدارة خروج متدرب",
            options);

        if (choice == null) return;

        if (choice == "archive")
        {
            var reason = _dialogService.AskForInput("يرجى إدخال سبب الأرشفة/الإيقاف:", "سبب الأرشفة", "ترك الدورة");
            if (reason == null) return;

            IsLoading = true;
            try
            {
                await _enrollmentService.ArchiveEnrollmentAsync(enrollment.Id, reason);
                _dialogService.ShowInfo("تم أرشفة الاشتراك بنجاح.");
                await LoadDetails();
            }
            catch (Exception ex)
            {
                _dialogService.ShowError(ex.Message);
            }
            finally
            {
                IsLoading = false;
            }
        }
    }

    private bool CanUnenrollEnrollment(Enrollment? enrollment)
    {
        return !IsLoading && CanManageEnrollments && enrollment != null;
    }

    [RelayCommand(CanExecute = nameof(CanDeleteStudent))]
    public void DeleteStudent()
    {
        if (Student == null || IsLoading) return;

        // Security: Require Admin Password for full deletion
        Action onConfirmed = async () =>
        {
            var confirm = _dialogService.Confirm($"تحذير: هل أنت متأكد من نقل الطالب {Student.Name} (كود: {Student.Code}) إلى سلة المحذوفات؟\n\nيمكنك استعادته لاحقاً من شاشة سلة المحذوفات.", "تأكيد النقل لسلة المحذوفات");
            if (confirm)
            {
                try
                {
                    IsLoading = true;
                    await _studentService.DeleteAsync(Student.Id);
                    _dialogService.ShowInfo("تم نقل الطالب إلى سلة المحذوفات بنجاح.");
                    GoBack(); // Exit to list
                }
                catch (Exception ex)
                {
                    _dialogService.ShowError(ex.Message);
                }
                finally
                {
                    IsLoading = false;
                }
            }
        };

        var confirmVm = _confirmAdminPasswordFactory(onConfirmed);
        var confirmDialog = new Views.ConfirmAdminPasswordDialog { DataContext = confirmVm };
        confirmVm.CloseAction = () => confirmDialog.Close();
        confirmDialog.ShowDialog();
    }

    private bool CanDeleteStudent()
    {
        return !IsLoading && CanManageStudents;
    }
}
