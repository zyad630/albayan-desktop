using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;

namespace CenterManagmentSystem.ViewModels;

public partial class StudentFormViewModel : ObservableObject
{
    private readonly IStudentService _studentService;
    private readonly ICourseService _courseService;
    private readonly IEnrollmentService _enrollmentService;
    private readonly ICourseContext _courseContext;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly ISecurityService _securityService; 
    private readonly Func<Task> _onSaved;
    public Action? CloseAction { get; set; }

    [ObservableProperty]
    private Student _student;

    [ObservableProperty]
    private string _title = "إضافة متدرب جديد";

    // Field only (not ObservableProperty to avoid binding)
    // We only use this to update the original list item IF save is successful (optional)
    // OR simply for reference ID.
    private readonly Student? _originalStudentSource;

    [ObservableProperty]
    private ObservableCollection<Course> _availableCourses = new();

    [ObservableProperty]
    private Course? _selectedCourse;

    [ObservableProperty]
    private decimal _totalAgreedPrice;

    [ObservableProperty]
    private int _numberOfInstallments = 1;

    [ObservableProperty]
    private decimal _downPayment;

    [ObservableProperty]
    private DateTime _downPaymentDueDate = DateTime.Now.Date;

    [ObservableProperty]
    private DateTime _firstInstallmentDate = DateTime.Now.Date.AddMonths(1);

    [ObservableProperty]
    private PaymentMethod _downPaymentMethod = PaymentMethod.Cash;

    public List<KeyValuePair<PaymentMethod, string>> PaymentMethodOptions { get; } = new()
    {
        new(PaymentMethod.Cash, "نقدي"),
        new(PaymentMethod.VodafoneCash, "فودافون كاش"),
        new(PaymentMethod.Visa, "فيزا"),
        new(PaymentMethod.Other, "أخرى")
    };

    public StudentFormViewModel(IStudentService studentService, ICourseService courseService, IEnrollmentService enrollmentService, IDialogService dialogService, IGlobalState globalState, ICourseContext courseContext, ISecurityService securityService, Func<Task> onSaved, Student? studentToEdit = null)
    {
        _studentService = studentService;
        _courseService = courseService;
        _enrollmentService = enrollmentService;
        _dialogService = dialogService;
        _globalState = globalState;
        _courseContext = courseContext;
        _securityService = securityService;
        _onSaved = onSaved;

        _firstInstallmentDate = DateTime.Now.Date.AddMonths(1); // Default to 1 month from now

        if (studentToEdit != null)
        {
            _originalStudentSource = studentToEdit;
            // Professional Clone: Manual Copy to ensure we don't edit the list item by reference
            // This prevents "Cancel" from leaving dirty data in the UI
            var s = new Student
            {
                Id = studentToEdit.Id,
                Name = studentToEdit.Name,
                Code = studentToEdit.Code,
                Phone = studentToEdit.Phone,
                ParentPhone = studentToEdit.ParentPhone,
                NationalId = GetDecryptedOrEmpty(studentToEdit.NationalId),
                CallCenter = studentToEdit.CallCenter,
                Receptionist = studentToEdit.Receptionist, // Added Receptionist
                Address = studentToEdit.Address, // ADDED ADDRESS
                Details = studentToEdit.Details, // ADDED THIS
                Notes = studentToEdit.Notes,
                BranchId = studentToEdit.BranchId,
                RegistrationDate = studentToEdit.RegistrationDate,
                // RowVersion is critical for Concurrency
                RowVersion = studentToEdit.RowVersion 
            };
            
            // IMPORTANT: Assign to property so OnStudentChanged hook fires!
            Student = s;
            Title = "تعديل بيانات متدرب";
        }
        else
        {
            var s = new Student();
            s.RegistrationDate = DateTime.Now.Date;
            // IMPORTANT: Assign to property so OnStudentChanged hook fires!
            Student = s;
            
            _ = LoadNextCode();
        }

        // CRITICAL FIX: Run LoadCoursesAsync after Student is fully initialized to avoid NullReferenceException
        _ = LoadCoursesAsync();
    }

    private string GetDecryptedOrEmpty(string? encryptedOrPlain)
    {
        if (string.IsNullOrWhiteSpace(encryptedOrPlain)) return string.Empty;
        
        var trimmed = encryptedOrPlain.Trim();
        
        // If it doesn't look encrypted (plain 14-digit number or short text), return as-is
        if (trimmed.Length <= 16 || !trimmed.Contains("="))
            return trimmed;
        
        // Try to decrypt
        try
        {
            var decrypted = _securityService.Decrypt(trimmed);
            
            // If decryption returned the same encrypted string, it failed => show empty for user to re-enter
            if (decrypted == trimmed && trimmed.EndsWith("="))
                return string.Empty;
            
            return decrypted;
        }
        catch
        {
            return string.Empty; // Failed to decrypt → user must re-enter
        }
    }

    private async Task LoadNextCode()
    {
        var nextCode = await _studentService.GetNextCodeAsync();
        if (Student != null && (string.IsNullOrWhiteSpace(Student.Code) || Student.Code == "0"))
        {
            Student.Code = nextCode;
            OnPropertyChanged(nameof(Student));
        }
    }

    private async Task LoadCoursesAsync()
    {
        try
        {
            var courses = await _courseService.GetAllAsync();
            AvailableCourses = new ObservableCollection<Course>(courses.OrderBy(c => c.Name));

            // Auto-select current course if we are adding a NEW student
            if (Student != null && Student.Id == 0 && _courseContext.CurrentCourse != null)
            {
                var current = AvailableCourses.FirstOrDefault(c => c.Id == _courseContext.CurrentCourse.Id);
                if (current != null)
                {
                    SelectedCourse = current;
                    TotalAgreedPrice = current.DefaultPrice;
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load courses in StudentFormViewModel");
        }
    }

    partial void OnSelectedCourseChanged(Course? value)
    {
        if (value != null)
        {
            TotalAgreedPrice = value.DefaultPrice;
            NumberOfInstallments = 1;
            DownPayment = 0;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isBusy;

    public bool IsConnected => _globalState.IsConnected;
    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents == true;

    private bool CanSave()
    {
        return !IsBusy && CanManageStudents;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task Save()
    {
        if (IsBusy) return;

        // Explicit Validation with User Feedback
        if (string.IsNullOrWhiteSpace(Student.Name))
        {
            _dialogService.ShowWarning("يرجى إدخال اسم الطالب.");
            return;
        }

        if (string.IsNullOrWhiteSpace(Student.Phone))
        {
            _dialogService.ShowWarning("يرجى إدخال رقم هاتف الطالب.");
            return;
        }

        if (SelectedCourse != null)
        {
            if (TotalAgreedPrice < 0)
            {
                _dialogService.ShowWarning("يرجى إدخال سعر صحيح.");
                return;
            }

            if (NumberOfInstallments <= 0)
            {
                _dialogService.ShowWarning("يرجى إدخال عدد أقساط صحيح.");
                return;
            }

            if (NumberOfInstallments > 60) NumberOfInstallments = 60;

            if (DownPayment < 0)
            {
                _dialogService.ShowWarning("يرجى إدخال مقدم صحيح.");
                return;
            }

            if (DownPayment > TotalAgreedPrice)
            {
                TotalAgreedPrice = DownPayment;
            }
        }

        IsBusy = true;
        try
        {
            if (Student.Id == 0)
            {
                // ATOMICITY FIX: Build enrollment BEFORE saving student so both go in 1 transaction
                if (SelectedCourse != null)
                {
                    var enrollment = BuildEnrollment(Student.Id); // ID will be 0, EF handles it
                    Student.Enrollments.Clear(); // Just in case
                    Student.Enrollments.Add(enrollment);
                    
                    // Call AddAsync with enrollInCurrentCourse: false since we provided a manual one
                    await _studentService.AddAsync(Student, enrollInCurrentCourse: false);
                }
                else if (_courseContext.CurrentCourse != null)
                {
                     // Even if they didn't touch the dropdown, use current course from context if available
                     var enrollment = BuildEnrollment(Student.Id);
                     Student.Enrollments.Add(enrollment);
                     await _studentService.AddAsync(Student, enrollInCurrentCourse: false);
                }
                else
                {
                    // Fallback to standard auto-enrollment logic if no specific course selected
                    await _studentService.AddAsync(Student, enrollInCurrentCourse: true);
                }
            }
            else
            {
                await _studentService.UpdateAsync(Student);
            }

            // Global Broadcast for UI Synchonization
            WeakReferenceMessenger.Default.Send(new Generic.StudentChangedMessage());

            if (_onSaved != null) await _onSaved();
            CloseAction?.Invoke();
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            _dialogService.ShowError("تنبيه: تم تعديل بيانات هذا المتدرب بواسطة مستخدم آخر. يرجى إعادة تحميل الصفحة والمحاولة مرة أخرى.");
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            if (ex.InnerException != null)
            {
                message += $"\n({ex.InnerException.Message})";
            }
             _dialogService.ShowError($"حدث خطأ أثناء الحفظ: {message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Enrollment BuildEnrollment(int studentId)
    {
        var installments = new List<Installment>();
        decimal remainingBalance = Math.Round(TotalAgreedPrice, 2);
        
        // 1. Handle Down Payment
        if (DownPayment > 0)
        {
            var dpAmount = Math.Round(DownPayment, 2);
            var dpInstallment = new Installment
            {
                Amount = dpAmount,
                OriginalPlannedAmount = dpAmount,
                DueDate = DownPaymentDueDate,
                IsPaid = true,
                IsDownPayment = true, // MARK AS DOWN PAYMENT
                PaymentMethod = DownPaymentMethod,
                BranchId = Student.BranchId
            };

            installments.Add(dpInstallment);
            remainingBalance = Math.Round(remainingBalance - dpAmount, 2);
        }

        // 2. Handle Remaining Balance
        int remainingInstallmentsCount = NumberOfInstallments;
        if (remainingInstallmentsCount > 0)
        {
            decimal amountPerInstallment = Math.Round(remainingBalance / remainingInstallmentsCount, 2);
            decimal lastRemainder = Math.Round(remainingBalance - (amountPerInstallment * remainingInstallmentsCount), 2);

            for (int i = 0; i < remainingInstallmentsCount; i++)
            {
                decimal currentAmount = amountPerInstallment;
                if (i == remainingInstallmentsCount - 1) currentAmount += lastRemainder;

                if (currentAmount > 0)
                {
                    installments.Add(new Installment
                    {
                        Amount = currentAmount,
                        OriginalPlannedAmount = currentAmount,
                        DueDate = FirstInstallmentDate.AddMonths(i), // Start from the selected date
                        IsPaid = false,
                        IsDownPayment = false,
                        BranchId = Student.BranchId
                    });
                }
            }
        }
        else if (remainingBalance > 0)
        {
            installments.Add(new Installment
            {
                Amount = remainingBalance,
                OriginalPlannedAmount = remainingBalance,
                DueDate = FirstInstallmentDate,
                IsPaid = false,
                IsDownPayment = false,
                BranchId = Student.BranchId
            });
        }

        return new Enrollment
        {
            StudentId = studentId,
            CourseId = SelectedCourse?.Id ?? _courseContext.CurrentCourse?.Id ?? 0,
            TotalAgreedPrice = TotalAgreedPrice,
            StartDate = Student.RegistrationDate,
            Installments = installments,
            BranchId = Student.BranchId
        };
    }

    [RelayCommand]
    public async Task Cancel()
    {
        if (_onSaved != null) await _onSaved();
        CloseAction?.Invoke();
    }
}
