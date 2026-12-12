using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Windows;


namespace CenterManagmentSystem.ViewModels;

public partial class EnrollmentViewModel : ObservableObject
{
    private readonly IStudentService _studentService;
    private readonly ICourseService _courseService;
    private readonly IEnrollmentService _enrollmentService;
    private readonly IGlobalState _globalState;
    private readonly IServiceProvider _serviceProvider;

    // Data Sources
    [ObservableProperty]
    private ObservableCollection<Student> _students = new();

    [ObservableProperty]
    private ObservableCollection<Course> _courses = new();

    [ObservableProperty]
    private CourseType? _courseTypeFilter;

    // Selections
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEnrollmentCommand))] // Added
    private Student? _selectedStudent;

    [ObservableProperty]
    private int? _selectedStudentId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalAgreedPrice))] 
    [NotifyCanExecuteChangedFor(nameof(SaveEnrollmentCommand))] // Added
    private Course? _selectedCourse;

    // Financials
    [ObservableProperty]
    private decimal _totalAgreedPrice;

    [ObservableProperty]
    private int _numberOfInstallments = 1;

    [ObservableProperty]
    private decimal _downPayment;

    [ObservableProperty]
    private DateTime _registrationDate = DateTime.Now.Date;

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

    // Generated Schedule
    [ObservableProperty]
    private ObservableCollection<Installment> _previewInstallments = new();

    [ObservableProperty]
    private bool _isLoading;

    partial void OnRegistrationDateChanged(DateTime value)
    {
        GenerateSchedule();
    }

    public int? ReturnToDetailsForStudentId { get; set; }

    private readonly Func<Student, CommunityToolkit.Mvvm.ComponentModel.ObservableObject, StudentDetailViewModel> _studentDetailFactory;
    private readonly IDialogService _dialogService;
    private CancellationTokenSource? _loadCts;

    private bool _isInitialized;

    public EnrollmentViewModel(IStudentService studentService, ICourseService courseService, IEnrollmentService enrollmentService, IGlobalState globalState, IServiceProvider serviceProvider, IDialogService dialogService, Func<Student, CommunityToolkit.Mvvm.ComponentModel.ObservableObject, StudentDetailViewModel> studentDetailFactory)
    {
        _studentService = studentService;
        _courseService = courseService;
        _enrollmentService = enrollmentService;
        _globalState = globalState;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _studentDetailFactory = studentDetailFactory;

        // AUTO-RELOAD when the app switches between Online and Offline modes
        WeakReferenceMessenger.Default.Register<Generic.ConnectionStateChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            Serilog.Log.Information("EnrollmentViewModel: Connection state changed to {State}. Reloading data.", m.IsOnline ? "ONLINE" : "OFFLINE");
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _isInitialized = true;

        var sw = Stopwatch.StartNew();
        try
        {
            await LoadDataAsync();
        }
        finally
        {
            sw.Stop();
            Serilog.Log.Information("EnrollmentViewModel InitializeAsync took {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isStudentDropDownOpen;

    private bool _isInternalChange;

    private CancellationTokenSource? _searchCts;

    partial void OnSearchTextChanged(string value)
    {
        if (_isInternalChange) return;

        // If the text matches the current selection, no need to re-search.
        if (SelectedStudent != null && SelectedStudent.Name == value)
            return;

        var oldCts = _searchCts;
        try { oldCts?.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "EnrollmentViewModel: Failed to cancel search CTS"); }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;

        _ = DebouncedSearchAsync(value, ct);
    }

    private async Task DebouncedSearchAsync(string query, CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
            if (ct.IsCancellationRequested) return;

            if (System.Windows.Application.Current != null)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _ = SearchStudentsAsync(query);
                });
            }
            else
            {
                await SearchStudentsAsync(query);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SearchStudentsAsync(string query)
    {
        await LoadStudentsAsync();
        
        // Open dropdown if we have results and there's text
        if (!string.IsNullOrWhiteSpace(query) && Students.Any())
        {
            IsStudentDropDownOpen = true;
        }
    }

    partial void OnSelectedStudentChanged(Student? value)
    {
        if (value != null && SearchText != value.Name)
        {
            _isInternalChange = true;
            SearchText = value.Name;
            RegistrationDate = value.RegistrationDate; // Sync registration date
            _isInternalChange = false;
        }

        SelectedStudentId = value?.Id;
        IsStudentDropDownOpen = false;
        GenerateSchedule();
    }

    partial void OnSelectedStudentIdChanged(int? value)
    {
        if (value == null)
        {
            SelectedStudent = null;
            return;
        }

        var match = Students.FirstOrDefault(s => s.Id == value.Value);
        if (match != null)
        {
            SelectedStudent = match;
        }
    }

    [RelayCommand]
    public async Task SearchStudents()
    {
        await LoadStudentsAsync();
    }

    private async Task LoadDataAsync()
    {
        var sw = Stopwatch.StartNew();
        IsLoading = true;
        try
        {
            await LoadStudentsAsync();
            await LoadCoursesAsync();
        }
        finally
        {
            IsLoading = false;
            sw.Stop();
            Serilog.Log.Information("EnrollmentViewModel LoadDataAsync took {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    private async Task LoadStudentsAsync()
    {
        var oldCts = _loadCts;
        try { oldCts?.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "EnrollmentViewModel: Failed to cancel load CTS"); }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;
        IsLoading = true;
        try 
        {
             IEnumerable<Student> list;
                if (string.IsNullOrWhiteSpace(SearchText))
                {
                    // UX Fix: Load recent students instead of showing nothing so the dropdown isn't "empty"
                    list = await _studentService.GetRecentStudentsAsync(20, ct) ?? Enumerable.Empty<Student>();
                }
                else
                {
                    list = await _studentService.SearchGlobalAsync(SearchText, cancellationToken: ct, includeDetails: false) ?? Enumerable.Empty<Student>();
                }

                if (ct.IsCancellationRequested) return;
                
                Students = new ObservableCollection<Student>(list);
                
                // Preserve Selection or Apply PreSelect
                if (_preSelectStudentId.HasValue)
                {
                     var target = Students.FirstOrDefault(s => s.Id == _preSelectStudentId.Value);
                     if (target != null)
                     {
                         SelectedStudent = target;
                         SelectedStudentId = target.Id;
                         _preSelectStudentId = null; 
                     }
                }
                else if (SelectedStudent != null)
                {
                     var exists = Students.FirstOrDefault(s => s.Id == SelectedStudent.Id);
                     if (exists == null)
                     {
                         Students.Insert(0, SelectedStudent);
                     }
                     else
                     {
                         _isInternalChange = true;
                         SelectedStudent = exists;
                         _isInternalChange = false;
                     }

                     SelectedStudentId = SelectedStudent?.Id;
                }
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
             _dialogService.ShowError("فشل تحميل قائمة المتدربين: " + ex.Message);
        }
        finally
        {
            IsLoading = false;
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                try { cts.Dispose(); } catch (Exception ex) { Serilog.Log.Error(ex, "EnrollmentViewModel: Failed to dispose load CTS"); }
            }
        }
    }

    partial void OnCourseTypeFilterChanged(CourseType? value)
    {
        _ = LoadCoursesAsync();
    }

    private async Task LoadCoursesAsync()
    {
        var oldCts = _loadCts;
        try { oldCts?.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "EnrollmentViewModel: Failed to cancel load CTS in LoadCoursesAsync"); }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;
        try
        {
            var courses = await _courseService.GetByTypeAsync(CourseTypeFilter) ?? Enumerable.Empty<Course>();
            if (ct.IsCancellationRequested) return;
            
            // Preserve current selection ID before replacing collection
            var currentSelectionId = SelectedCourse?.Id;
            
            Courses = new ObservableCollection<Course>(courses);
            
            // Restore selection from NEW collection (critical for ComboBox binding)
            if (currentSelectionId.HasValue)
            {
                var match = Courses.FirstOrDefault(c => c.Id == currentSelectionId.Value);
                if (match != null)
                {
                    SelectedCourse = match; // Use object from new collection
                }
            }
            
            // Apply PreSelect
            if (_preSelectCourseId.HasValue)
            {
                 var target = Courses.FirstOrDefault(c => c.Id == _preSelectCourseId.Value);
                 if (target != null)
                 {
                     SelectedCourse = target;
                     _preSelectCourseId = null;
                 }
            }
        }
        catch (OperationCanceledException)
        {
            // Swallow
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load courses in EnrollmentViewModel");
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                try { cts.Dispose(); } catch (Exception ex) { Serilog.Log.Error(ex, "EnrollmentViewModel: Failed to dispose load CTS in LoadCoursesAsync"); }
            }
        }
    }

    private int? _preSelectCourseId;
    private int? _preSelectStudentId;

    public void PreSelectCourse(int courseId)
    {
        _preSelectCourseId = courseId;
        // Try to select if already loaded
        var course = Courses.FirstOrDefault(c => c.Id == courseId);
        if (course != null)
        {
            SelectedCourse = course;
            _preSelectCourseId = null; // Consumed
        }
    }

    public void PreSelectStudent(int studentId) 
    {
         _preSelectStudentId = studentId;
         var student = Students.FirstOrDefault(s => s.Id == studentId);
         if (student != null)
         {
             SelectedStudent = student;
             _preSelectStudentId = null; // Consumed
         }
    }

    // Overload for Object (used by Factory)
    public void PreSelectStudent(Student student)
    {
        if (student == null) return;
        
        // Reset state for new selection
        SelectedCourse = null;
        TotalAgreedPrice = 0;
        PreviewInstallments.Clear();
        ReturnToDetailsForStudentId = null;

        // Ensure student is in the collection so it shows up in ComboBox
        if (!Students.Any(s => s.Id == student.Id))
        {
            Students.Insert(0, student);
        }

        SelectedStudent = Students.FirstOrDefault(s => s.Id == student.Id);
        
        if (SelectedStudent != null)
        {
            _isInternalChange = true;
            SearchText = SelectedStudent.Name;
            RegistrationDate = SelectedStudent.RegistrationDate; // Sync registration date
            _isInternalChange = false;
        }

        _preSelectStudentId = null; // Clear any pending ID-based preselect
    }

    partial void OnSelectedCourseChanged(Course? value)
    {
        try
        {
            if (value != null)
            {
                // Reset to defaults for the new course
                NumberOfInstallments = 1; // Use generated property
                OnPropertyChanged(nameof(NumberOfInstallments));
                
                TotalAgreedPrice = value.DefaultPrice;
                DownPayment = 0;
                // GenerateSchedule() will be triggered by TotalAgreedPrice change if it's different.
                // But to be 100% safe (especially if price is same as before), we call it explicitly at the end.
            }
            
            PreviewInstallments.Clear();
            
            if (value != null)
            {
                GenerateSchedule();
            }
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Error changing selected course in EnrollmentViewModel");
        }
    }

    partial void OnTotalAgreedPriceChanged(decimal value)
    {
        GenerateSchedule();
    }

    partial void OnNumberOfInstallmentsChanged(int value)
    {
        GenerateSchedule();
    }

    partial void OnFirstInstallmentDateChanged(DateTime value)
    {
        GenerateSchedule();
    }

    partial void OnDownPaymentChanged(decimal value)
    {
        GenerateSchedule();
    }

    partial void OnDownPaymentDueDateChanged(DateTime value)
    {
        GenerateSchedule();
    }

    [RelayCommand]
    public void GenerateSchedule()
    {
        try
        {
            if (SelectedStudent == null)
            {
                PreviewInstallments.Clear();
                SaveEnrollmentCommand.NotifyCanExecuteChanged();
                return;
            }

            if (TotalAgreedPrice < 0 || NumberOfInstallments <= 0) return; // Allow 0 price for free courses

            if (DownPayment > TotalAgreedPrice)
            {
                TotalAgreedPrice = DownPayment;
            }

            // Safety check to prevent UI freeze on large numbers (user typo protection)
            if (NumberOfInstallments > 60) NumberOfInstallments = 60;

            PreviewInstallments.Clear();
            
            if (TotalAgreedPrice == 0)
            {
                 // Free Course - 1 Installment of 0 check? Or just empty?
                 // Usually system requires at least one installment to mark as 'Paid'.
                 PreviewInstallments.Add(new Installment
                 {
                     DisplayNumber = 1,
                     Amount = 0,
                     DueDate = FirstInstallmentDate,
                     IsPaid = true // Auto-pay free course
                 });
                 SaveEnrollmentCommand.NotifyCanExecuteChanged();
                 return;
            }

            decimal remainingToDistribute = TotalAgreedPrice;
            int installmentIndex = 0;

            // 1. Handle Down Payment
            if (DownPayment > 0)
            {
                var dpInstallment = new Installment
                {
                    DisplayNumber = 0, // Special for Mokaddem
                    Amount = DownPayment,
                    OriginalPlannedAmount = DownPayment,
                    DueDate = DownPaymentDueDate,
                    IsPaid = true,
                    IsDownPayment = true, // Explicit Flag
                    PaymentMethod = DownPaymentMethod,
                    BranchId = _globalState.CurrentBranchId ?? 0
                };

                PreviewInstallments.Add(dpInstallment);
                remainingToDistribute -= DownPayment;
            }

            // 2. Handle Additional Installments
            int remainingCount = NumberOfInstallments;
            
            if (remainingCount > 0)
            {
                decimal amountPerInstallment = Math.Round(remainingToDistribute / remainingCount, 2);
                decimal lastInstallmentRemainder = remainingToDistribute - (amountPerInstallment * remainingCount);

                for (int i = 0; i < remainingCount; i++)
                {
                    decimal currentAmount = amountPerInstallment;
                    if (i == remainingCount - 1) currentAmount += lastInstallmentRemainder;

                    PreviewInstallments.Add(new Installment
                    {
                        DisplayNumber = ++installmentIndex,
                        Amount = currentAmount,
                        OriginalPlannedAmount = currentAmount,
                        DueDate = FirstInstallmentDate.AddMonths(i),
                        IsPaid = false,
                        IsDownPayment = false
                    });
                }
            }
            else if (remainingToDistribute > 0.05m)
            {
                // If 0 additional installments but debt remains (e.g. Price > DP)
                // We add one more installment for the balance.
                PreviewInstallments.Add(new Installment
                {
                    DisplayNumber = ++installmentIndex,
                    Amount = remainingToDistribute,
                    OriginalPlannedAmount = remainingToDistribute,
                    DueDate = FirstInstallmentDate,
                    IsPaid = false
                });
            }
            SaveEnrollmentCommand.NotifyCanExecuteChanged(); 
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error generating schedule in EnrollmentViewModel");
            _dialogService.ShowError("حدث خطأ أثناء إنشاء الجدول.");
        }
    }



    [RelayCommand(CanExecute = nameof(CanSaveEnrollment))]
    public async Task SaveEnrollment()
    {
        if (IsLoading) return;

        if (SelectedStudent == null)
        {
            _dialogService.ShowWarning("يرجى اختيار المتدرب من القائمة.");
            return;
        }

        // Additional safeguard against selection swaps
        if (!string.IsNullOrWhiteSpace(SearchText) && !SelectedStudent.Name.Contains(SearchText) && !SelectedStudent.Code.Contains(SearchText) && !SelectedStudent.Phone.Contains(SearchText))
        {
             _dialogService.ShowWarning($"تنبيه: يبدو أن الاختيار قد تغير أو لم يكتمل البحث. الطالب المختار حالياً هو ({SelectedStudent.Name}) ولكنه لا يطابق نص البحث. يرجى مسح مربع البحث واختيار الطالب مرة أخرى للتأكيد.");
             return;
        }

        if (SelectedCourse == null)
        {
            _dialogService.ShowWarning("يرجى اختيار الدورة التدريبية.");
            return;
        }

        if (PreviewInstallments.Count == 0)
        {
             _dialogService.ShowWarning("يجب إنشاء جدول الأقساط أولاً.");
             return;
        }

        IsLoading = true;
        try
        {
            var enrollment = new Enrollment
            {
                StudentId = SelectedStudent.Id,
                CourseId = SelectedCourse.Id,
                TotalAgreedPrice = TotalAgreedPrice,
                StartDate = RegistrationDate,
                // BranchId handled by service
                Installments = PreviewInstallments.Select(pi => new Installment
                {
                    Amount = pi.Amount,
                    OriginalPlannedAmount = pi.OriginalPlannedAmount ?? pi.Amount, 
                    DueDate = pi.DueDate,
                    IsPaid = pi.IsPaid,
                    IsDownPayment = pi.IsDownPayment,
                    PaymentMethod = pi.IsDownPayment ? DownPaymentMethod : pi.PaymentMethod
                    // BranchId handled by service
                }).ToList() 
            };

            await _enrollmentService.AddEnrollmentAsync(enrollment);

            _dialogService.ShowInfo("تم تسجيل المتدرب في الدورة بنجاح.");

            // Navigate back
            if (ReturnToDetailsForStudentId.HasValue)
            {
                var student = await _studentService.GetByIdWithDetailsAsync(ReturnToDetailsForStudentId.Value);
                if (student != null)
                {
                    var studentListVm = _serviceProvider.GetRequiredService<StudentListViewModel>();
                    var detailVm = _studentDetailFactory(student, studentListVm);
                    WeakReferenceMessenger.Default.Send(new NavigationMessage(detailVm));
                    return;
                }
            }

            // Default fallback: Go to list
            WeakReferenceMessenger.Default.Send(new NavigationMessage(_serviceProvider.GetRequiredService<StudentListViewModel>()));
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء التسجيل: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    public bool CanManageEnrollments => _globalState.CurrentUser?.CanManageEnrollments ?? false;

    private bool CanSaveEnrollment() => !IsLoading && CanManageEnrollments && SelectedStudent != null && SelectedCourse != null && PreviewInstallments.Count > 0;

    partial void OnIsLoadingChanged(bool value)
    {
        SaveEnrollmentCommand.NotifyCanExecuteChanged();
    }
}
