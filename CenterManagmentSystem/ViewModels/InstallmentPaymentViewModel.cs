using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Data.SqlClient;

namespace CenterManagmentSystem.ViewModels;

public partial class InstallmentPaymentViewModel : ObservableObject, IDisposable
{
    private readonly IStudentService _studentService;
    private readonly IPaymentService _paymentService;
    private readonly IFinancialCalculator _financialCalculator;
    private readonly IPrintService _printService;
    private readonly IReceiptService _receiptService;
    private readonly IGlobalState _globalState;
    private readonly IDialogService _dialogService;
    private readonly IRefreshService _refreshService;
    private readonly ICourseContext _courseContext;
    private readonly IEnrollmentService _enrollmentService;
    private bool _isInitialized;

    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    [ObservableProperty]
    private ObservableCollection<Student> _students = new();

    [ObservableProperty]
    private Student? _selectedStudent;

    [ObservableProperty]
    private int? _selectedStudentId;

    [ObservableProperty]
    private ObservableCollection<Enrollment> _enrollments = new();

    [ObservableProperty]
    private Enrollment? _selectedEnrollment;

    [ObservableProperty]
    private ObservableCollection<Installment> _installments = new();

    [ObservableProperty]
    private Installment? _selectedInstallment;

    [ObservableProperty]
    private string _selectedInstallmentNote = string.Empty;

    [ObservableProperty]
    private int? _selectedInstallmentNotePaymentId;

    [ObservableProperty]
    private decimal _paymentAmount;

    [ObservableProperty]
    private PaymentMethod _selectedMethod = PaymentMethod.Cash;

    [ObservableProperty]
    private string _note = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isStudentDropDownOpen;

    [ObservableProperty]
    private decimal _totalStudentDebt;

    private bool _isInternalChange;
    private bool _isInternalEnrollmentChange;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _studentLoadCts;
    private CancellationTokenSource? _enrollmentLoadCts;

    public bool IsConnected => _globalState.IsConnected;

    public InstallmentPaymentViewModel(
        IStudentService studentService,
        IPaymentService paymentService,
        IFinancialCalculator financialCalculator,
        IPrintService printService,
        IReceiptService receiptService,
        IGlobalState globalState,
        IDialogService dialogService,
        IRefreshService refreshService,
        ICourseContext courseContext,
        IEnrollmentService enrollmentService)
    {
        _studentService = studentService;
        _paymentService = paymentService;
        _financialCalculator = financialCalculator;
        _printService = printService;
        _receiptService = receiptService;
        _globalState = globalState;
        _dialogService = dialogService;
        _refreshService = refreshService;
        _courseContext = courseContext;
        _enrollmentService = enrollmentService;

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            _globalStateChangedHandler = (s, e) => 
            {
                if (e.PropertyName == nameof(IGlobalState.IsConnected)) OnPropertyChanged(nameof(IsConnected));
                if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
                {
                    PayCommand.NotifyCanExecuteChanged();
                }
            };
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        // MESSAGING
        WeakReferenceMessenger.Default.Register<PaymentChangedMessage>(this, async (r, m) =>
        {
            if (SelectedStudent != null)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () => await LoadStudentDetailsAsync(SelectedStudent));
            }
        });

        _ = LoadInitialStudentsAsync();

        _refreshService.StartAutoRefresh(SilentRefreshAsync, 60);
    }

    private async Task SilentRefreshAsync()
    {
        if (IsLoading || _isDisposed) return;
        try
        {
            await LoadStudentsInternalAsync(null, true);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "InstallmentPayment silent refresh failed");
        }
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        
        try 
        {
            await _enrollmentService.UpdateLatePenaltiesAsync();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "Error refreshing penalties during InstallmentPayment initialization"); }

        _isInitialized = true;
    }

    private bool _isDisposed;
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }

        try
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _studentLoadCts?.Cancel();
            _studentLoadCts?.Dispose();
            _enrollmentLoadCts?.Cancel();
            _enrollmentLoadCts?.Dispose();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "InstallmentPaymentViewModel: Failed to dispose cancellation tokens"); }
    }

    private async Task LoadInitialStudentsAsync()
    {
        await LoadStudentsInternalAsync(null, false);
    }

    private async Task LoadStudentsInternalAsync(CancellationToken? externalToken, bool isSilent)
    {
        CancellationTokenSource? cts = null;
        try
        {
            if (!isSilent)
            {
                var oldCts = _searchCts;
                try { oldCts?.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "InstallmentPaymentViewModel: Failed to cancel search CTS"); }

                cts = new CancellationTokenSource();
                _searchCts = cts;
            }
            
            var ct = externalToken ?? cts?.Token ?? CancellationToken.None;

            if (!isSilent) IsLoading = true;
            var list = await _studentService.GetRecentStudentsAsync(30, ct);
            if (ct.IsCancellationRequested) return;

            _isInternalChange = true;
            Students = new ObservableCollection<Student>(list);

            if (SelectedStudent != null)
            {
                var match = Students.FirstOrDefault(s => s.Id == SelectedStudent.Id);
                if (match != null) SelectedStudent = match;
            }

            SelectedStudentId = SelectedStudent?.Id;

            _isInternalChange = false;
        }
        catch (SqlException ex) when (
            (cts?.IsCancellationRequested == true) ||
            (externalToken?.IsCancellationRequested == true) ||
            ex.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase))
        {
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            Serilog.Log.Error(ex, "Failed to load initial students in InstallmentPaymentViewModel");
        }
        finally
        {
            if (!isSilent) IsLoading = false;

            if (cts != null && ReferenceEquals(_searchCts, cts))
            {
                _searchCts = null;
                try { cts.Dispose(); } catch (Exception ex) { Serilog.Log.Error(ex, "InstallmentPaymentViewModel: Failed to dispose search CTS"); }
            }
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        if (_isInternalChange) return;
        
        // FIX: If user is typing something new, clear the old selection 
        // to prevent the ComboBox from fighting the user and resetting the text to the old name.
        if (SelectedStudent != null && SelectedStudent.Name != value)
        {
            _isInternalChange = true;
            SelectedStudent = null;
            SelectedStudentId = null;
            _isInternalChange = false;
        }

        if (SelectedStudent != null && SelectedStudent.Name == value) return;

        var oldCts = _searchCts;
        try { oldCts?.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "InstallmentPaymentViewModel: Failed to cancel search CTS on SelectedStudent change"); }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;
        _ = DebouncedSearchAsync(ct);
    }

    private async Task DebouncedSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
            if (ct.IsCancellationRequested) return;
            await SearchStudentsAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SearchStudentsAsync(CancellationToken ct)
    {
        IsLoading = true;
        try
        {
            var list = string.IsNullOrWhiteSpace(SearchText)
                ? await _studentService.GetRecentStudentsAsync(30, ct)
                : await _studentService.SearchGlobalAsync(SearchText, cancellationToken: ct, includeDetails: false);

            if (ct.IsCancellationRequested) return;

            // Update UI on standard thread as much as possible, use Dispatcher only for collection modification if needed.
            // But CommunityToolkit ObservableCollection handles this better if updated consistently.
            _isInternalChange = true;
            
            // Optimization: Only replace collection if items actually changed to avoid unnecessary UI flickering
            if (list.Count != Students.Count || !list.Select(x => x.Id).SequenceEqual(Students.Select(x => x.Id)))
            {
                Students = new ObservableCollection<Student>(list);
            }

            if (SelectedStudent != null)
            {
                var match = Students.FirstOrDefault(s => s.Id == SelectedStudent.Id);
                if (match != null) SelectedStudent = match;
            }

            SelectedStudentId = SelectedStudent?.Id;
            _isInternalChange = false;

            if (Students.Any())
                IsStudentDropDownOpen = true;
        }
        catch (SqlException ex) when (
            ct.IsCancellationRequested ||
            ex.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase))
        {
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            Serilog.Log.Error(ex, "Search error in InstallmentPaymentViewModel");
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnSelectedStudentChanged(Student? value)
    {
        if (_isInternalChange) return;
        SelectedStudentId = value?.Id;
    }

    async partial void OnSelectedStudentIdChanged(int? value)
    {
        if (_isInternalChange) return;

        if (value == null)
        {
            SelectedStudent = null;
            Enrollments.Clear();
            Installments.Clear();
            return;
        }

        var match = Students.FirstOrDefault(s => s.Id == value.Value);
        if (match != null)
        {
            try
            {
                _isInternalChange = true;
                SelectedStudent = match;
            }
            finally
            {
                _isInternalChange = false;
            }
        }
        IsStudentDropDownOpen = false;
        if (SelectedStudent != null)
        {
            _isInternalChange = true;
            SearchText = SelectedStudent.Name;
            _isInternalChange = false;

            _studentLoadCts?.Cancel();
            _studentLoadCts?.Dispose();
            _studentLoadCts = new CancellationTokenSource();
            var ct = _studentLoadCts.Token;
            await LoadStudentDetailsAsync(SelectedStudent, ct);
        }
    }

    // --- Navigation & Filtering Support for Global Redirect ---
    private int? _filterCourseId;

    public void FilterByCourse(int courseId)
    {
        _filterCourseId = courseId;
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;
        _ = SearchStudentsAsync(ct);
    }

    public async Task PreSelectStudentAsync(Student student)
    {
        if (student == null) return;
        
        // Stop background loading if any
        _searchCts?.Cancel();
        IsLoading = false;

        _isInternalChange = true;
        var match = Students.FirstOrDefault(s => s.Id == student.Id);
        if (match != null)
        {
            SelectedStudent = match;
            SearchText = match.Name;
        }
        else
        {
            // Ensure the selected instance exists in the ItemsSource so ComboBox renders it.
            Students.Insert(0, student);
            SelectedStudent = student;
            SearchText = student.Name;
        }

        SelectedStudentId = SelectedStudent?.Id;
        IsStudentDropDownOpen = false;
        _isInternalChange = false;

        // Force load enrollments for this specific student
        await LoadStudentDetailsAsync(SelectedStudent ?? student);
    }

    // Existing public method for manual selection (updated to use the common one)
    public async Task OnSelectedStudentChangedManualAsync(Student student)
    {
        await PreSelectStudentAsync(student);
    }

    private Task LoadStudentDetailsAsync(Student student)
    {
        return LoadStudentDetailsAsync(student, CancellationToken.None);
    }

    private async Task LoadStudentDetailsAsync(Student student, CancellationToken ct)
    {
        try
        {
            var enr = await _paymentService.GetEnrollmentsByStudentAsync(student.Id);
            if (ct.IsCancellationRequested) return;

            // Ensure UI-bound collections are updated on UI thread
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Enrollments = new ObservableCollection<Enrollment>(enr);
                TotalStudentDebt = Enrollments.Sum(e => e.RemainingBalance);
                
                if (_filterCourseId.HasValue)
                {
                    var targetEnr = Enrollments.FirstOrDefault(e => e.CourseId == _filterCourseId.Value && !e.IsArchived);
                    targetEnr ??= Enrollments.FirstOrDefault(e => e.CourseId == _filterCourseId.Value);
                    
                    if (targetEnr != null)
                        SelectedEnrollment = targetEnr;
                    else if (Enrollments.Count == 1) 
                        SelectedEnrollment = Enrollments.First();
                }
                else if (Enrollments.Count == 1) 
                {
                    SelectedEnrollment = Enrollments.First();
                }

                PrintReceiptCommand.NotifyCanExecuteChanged();
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load enrollments");
            _dialogService.ShowError("فشل تحميل الاشتراكات");
        }
    }

    async partial void OnSelectedEnrollmentChanged(Enrollment? value)
    {
        if (_isInternalEnrollmentChange) return;
        
        SelectedInstallment = null;
        PaymentAmount = 0;
        PrintReceiptCommand.NotifyCanExecuteChanged();
        _enrollmentLoadCts?.Cancel();
        _enrollmentLoadCts = new CancellationTokenSource();
        var ct = _enrollmentLoadCts.Token;

        if (value != null) await LoadEnrollmentDataAsync(value.Id, ct);
        else Installments.Clear();
    }

    private async Task LoadEnrollmentDataAsync(int enrollmentId, CancellationToken ct)
    {
        try
        {
            var env = await _paymentService.GetEnrollmentWithPaymentsAsync(enrollmentId);
            if (ct.IsCancellationRequested) return;
            if (env != null)
            {
                // CRITICAL UI REFRESH: Update the item in the collection to refresh sidebar cards
            try
            {
                _isInternalEnrollmentChange = true;
                var existingEnrollment = Enrollments.FirstOrDefault(e => e.Id == enrollmentId);
                if (existingEnrollment != null)
                {
                    var index = Enrollments.IndexOf(existingEnrollment);
                    if (index >= 0)
                    {
                        Enrollments[index] = env;
                        SelectedEnrollment = env;
                    }
                    else
                    {
                        SelectedEnrollment = env;
                    }
                }
                else
                {
                    // Enrollment not in current list - just select it
                    SelectedEnrollment = env;
                }
            }
            finally { _isInternalEnrollmentChange = false; }

                var list = env.Installments.OrderBy(i => i.DueDate).ToList();

                // Apply centralized financial snapshot for deterministic per-line required/paid/remaining.
                var summary = _financialCalculator.CalculateEnrollment(env);
                var byId = summary.Lines.ToDictionary(l => l.InstallmentId);

                foreach (var item in list)
                {
                    if (!byId.TryGetValue(item.Id, out var line)) continue;

                    item.DisplayNumber = line.DisplayNumber;
                    item.AllocatedAmount = line.PaidAmount;
                    item.IsPaid = line.IsPaid;
                }

                Installments = new ObservableCollection<Installment>(list);
                SelectedInstallment = Installments.FirstOrDefault(i => !i.IsPaid);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load installments");
        }
    }

    partial void OnSelectedInstallmentChanged(Installment? value)
    {
        UpdateSelectedInstallmentNoteContext(value);

        if (value != null)
        {
            // IMPORTANT: Payments may be recorded on a single installment, but the system redistributes
            // the total paid amount across the plan (see PaymentService.RedistributeInternalAsync).
            // Therefore, per-installment remaining must use the redistributed allocation snapshot.
            var remainingForThisLine = Math.Max(0, Math.Round(value.DisplayRemaining, 2));
            var remainingOverall = SelectedEnrollment != null
                ? Math.Max(0, Math.Round(SelectedEnrollment.RemainingBalance, 2))
                : remainingForThisLine;

            PaymentAmount = Math.Min(remainingForThisLine, remainingOverall);
        }
        else PaymentAmount = 0;
        PayCommand.NotifyCanExecuteChanged();
        PrintReceiptCommand.NotifyCanExecuteChanged();

        SaveSelectedInstallmentNoteCommand.NotifyCanExecuteChanged();
        ClearSelectedInstallmentNoteCommand.NotifyCanExecuteChanged();
    }

    private void UpdateSelectedInstallmentNoteContext(Installment? inst)
    {
        if (inst == null)
        {
            SelectedInstallmentNotePaymentId = null;
            SelectedInstallmentNote = string.Empty;
            return;
        }

        var latestPayment = inst.Payments
            .Where(p => !p.IsVoided)
            .OrderByDescending(p => p.PaymentDate)
            .ThenByDescending(p => p.Id)
            .FirstOrDefault();

        SelectedInstallmentNotePaymentId = latestPayment?.Id;
        SelectedInstallmentNote = latestPayment?.Note ?? string.Empty;
    }

    private bool CanEditSelectedInstallmentNote()
    {
        return SelectedInstallmentNotePaymentId.HasValue && _globalState.CurrentUser?.CanManagePayments == true;
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedInstallmentNote))]
    private async Task SaveSelectedInstallmentNote()
    {
        if (SelectedInstallmentNotePaymentId == null) return;
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            var result = await _paymentService.UpdatePaymentNoteAsync(SelectedInstallmentNotePaymentId.Value, SelectedInstallmentNote);
            if (result.Success)
            {
                if (SelectedEnrollment != null)
                    await LoadEnrollmentDataAsync(SelectedEnrollment.Id, CancellationToken.None);
            }
            else
            {
                _dialogService.ShowError(result.Message);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedInstallmentNote))]
    private async Task ClearSelectedInstallmentNote()
    {
        if (SelectedInstallmentNotePaymentId == null) return;
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            var result = await _paymentService.UpdatePaymentNoteAsync(SelectedInstallmentNotePaymentId.Value, null);
            if (result.Success)
            {
                SelectedInstallmentNote = string.Empty;
                if (SelectedEnrollment != null)
                    await LoadEnrollmentDataAsync(SelectedEnrollment.Id, CancellationToken.None);
            }
            else
            {
                _dialogService.ShowError(result.Message);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanPay))]
    private async Task Pay()
    {
        if (IsBusy || SelectedInstallment == null || PaymentAmount <= 0) return;

        // Log overpayment warning but do not block the transaction
        if (SelectedEnrollment != null && PaymentAmount > SelectedEnrollment.RemainingBalance)
        {
            Serilog.Log.Warning("Overpayment: Amount {Amount} exceeds remaining {Remaining} for Enrollment {Id}",
                PaymentAmount, SelectedEnrollment.RemainingBalance, SelectedEnrollment.Id);
        }

        IsBusy = true;
        try
        {
            var result = await _paymentService.ProcessPaymentAsync(
                SelectedInstallment.Id,
                PaymentAmount,
                SelectedMethod,
                Note,
                SelectedInstallment.RowVersion);

            if (result.Success && result.Payment != null)
            {
                _dialogService.ShowInfo("تمت عملية الدفع بنجاح. يمكنك الآن طباعة الوصل.");
                
                // Track last payment for printing
                _lastPayment = result.Payment;
                PrintReceiptCommand.NotifyCanExecuteChanged();

                // Global Broadcast for UI Synchonization
                WeakReferenceMessenger.Default.Send(new Generic.PaymentChangedMessage());
                WeakReferenceMessenger.Default.Send(new Generic.StudentChangedMessage());

                // Refresh Data - Deterministic reload
                if (SelectedStudent != null)
                {
                    var currentEnrId = SelectedEnrollment?.Id;
                    await LoadStudentDetailsAsync(SelectedStudent);
                    
                    // Critical: Re-sync SelectedEnrollment by ID and ensure it triggers a reload
                    if (currentEnrId.HasValue)
                    {
                        var updated = Enrollments.FirstOrDefault(e => e.Id == currentEnrId.Value);
                        if (updated != null)
                        {
                            // We WANT OnSelectedEnrollmentChanged to run so it reloads Installments
                            SelectedEnrollment = updated; 
                        }
                    }
                }
                Note = string.Empty;
            }
            else 
            {
                _dialogService.ShowError(result.Message);
                
                // If it's a concurrency conflict, help the user by refreshing automatically
                if (result.Message.Contains("تحديث البيانات من قبل مستخدم آخر") || result.Message.Contains("another user"))
                {
                    if (SelectedStudent != null)
                    {
                        await LoadStudentDetailsAsync(SelectedStudent);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message);
        }
        finally { IsBusy = false; }
    }

    private Payment? _lastPayment;

    [RelayCommand(CanExecute = nameof(CanPrint))]
    private void PrintReceipt()
    {
        if (SelectedStudent == null)
        {
            _dialogService.ShowWarning("يرجى اختيار المتدرب أولاً.");
            return;
        }

        var enrollment = SelectedEnrollment ?? Enrollments.FirstOrDefault();
        if (enrollment == null)
        {
            _dialogService.ShowWarning("لا يوجد اشتراك لهذا المتدرب للطباعة.");
            return;
        }

        if (SelectedEnrollment == null)
        {
            try { _isInternalEnrollmentChange = true; SelectedEnrollment = enrollment; }
            finally { _isInternalEnrollmentChange = false; }
        }

        if (_lastPayment != null) PrintReceipt(_lastPayment);
        else if (SelectedInstallment?.Payments.LastOrDefault(p => !p.IsVoided) is Payment p) PrintReceipt(p);
        else if (SelectedInstallment != null) PrintInstallmentPrePayment(SelectedInstallment);
        else PrintEnrollmentSummary(enrollment);
    }

    private void PrintEnrollmentSummary(Enrollment enrollment)
    {
        if (SelectedStudent == null) return;

        var dummyPayment = new Payment 
        { 
            Amount = 0, 
            PaymentDate = DateTime.Now, 
            ReceiptNumber = "كشف حساب",
            Method = PaymentMethod.Cash
        };
        
        _receiptService.PrintReceipt(dummyPayment, SelectedStudent, enrollment.Course!, new Installment { DisplayNumber = 0, Amount = enrollment.RemainingBalance });
    }

    private void PrintInstallmentPrePayment(Installment installment)
    {
        if (SelectedStudent == null || SelectedEnrollment == null) return;

        var dummyPayment = new Payment 
        { 
            Amount = installment.Amount, 
            PaymentDate = DateTime.Now, 
            ReceiptNumber = installment.IsDownPayment ? "إيصال مقدم" : "إيصال قسط",
            Method = PaymentMethod.Cash,
            Note = installment.IsDownPayment ? "طلب سداد مقدم" : "طلب سداد قسط"
        };
        
        _receiptService.PrintReceipt(dummyPayment, SelectedStudent, SelectedEnrollment.Course!, installment);
    }

    private void PrintReceipt(Payment payment)
    {
        if (SelectedStudent == null || SelectedEnrollment == null) return;

        // Use new professional receipt service (ReceiptService with FlowDocument)
        var installment = SelectedInstallment
            ?? Installments.FirstOrDefault(i => i.Payments.Any(p => p.Id == payment.Id))
            ?? Installments.FirstOrDefault();

        var course = SelectedEnrollment.Course;

        if (installment != null && course != null)
        {
            _receiptService.PrintReceipt(payment, SelectedStudent, course, installment);
        }
        else
        {
            // Fallback to old print if data is incomplete
            var scheduledInstallments = Installments.Where(i => !i.IsDownPayment).ToList();
            var totalCount = scheduledInstallments.Count;
            var paidCount = scheduledInstallments.Count(i => i.IsPaid || i.Id == SelectedInstallment?.Id);
            var remaining = Math.Max(0, SelectedEnrollment.RemainingBalance);
            var details = $"سداد: {SelectedEnrollment.Course?.Name}";
            if (totalCount > 0) details += $" | القسط {paidCount} من {totalCount}";
            _printService.PrintReceipt(
                SelectedStudent,
                payment.Amount.ToString("N2"),
                payment.PaymentDate.ToString("yyyy-MM-dd"),
                remaining.ToString("N2"),
                details);
        }
    }



    private bool CanPay() => !IsBusy && SelectedInstallment != null && PaymentAmount > 0 && _globalState.CurrentUser?.CanManagePayments == true;
    private bool CanPrint() => SelectedStudent != null && (SelectedEnrollment != null || Enrollments.Count > 0);
}
