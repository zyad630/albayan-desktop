using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using System.Collections.ObjectModel;
using Microsoft.Data.SqlClient;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.Messaging;
using System.Windows;

namespace CenterManagmentSystem.ViewModels;

public enum CashReportPeriod
{
    Daily,
    Weekly,
    Monthly,
    Yearly,
    Custom
}

public partial class DailyCashViewModel : ObservableObject, IDisposable
{
    private readonly IPaymentService _paymentService;
    private readonly IExpenseService _expenseService;
    private readonly ICourseService _courseService;
    private readonly IGlobalState _globalState;
    private readonly IEnrollmentService _enrollmentService;
    private bool _isInitialized;


    [ObservableProperty]
    private decimal _totalIncome;

    [ObservableProperty]
    private decimal _totalExpense;

    [ObservableProperty]
    private decimal _totalPhysicalIncome; // Income (Cash)
    
    [ObservableProperty]
    private decimal _totalDigitalIncome; // Income (Digital/Wallet)

    [ObservableProperty]
    private decimal _totalPhysicalExpense; // Expense (Cash)

    [ObservableProperty]
    private decimal _totalDigitalExpense; // Expense (Digital/Wallet)

    [ObservableProperty]
    private decimal _treasuryBalance; // Net Cash (Physical Income - Physical Expense)

    [ObservableProperty]
    private decimal _walletBalance; // Net Digital (Digital Income - Digital Expense)

    [ObservableProperty]
    private decimal _netBalance; // Total Liquidity
    
    [ObservableProperty]
    private decimal _courseTotalAgreed;
    
    [ObservableProperty]
    private decimal _courseTotalPaid;
    
    [ObservableProperty]
    private decimal _courseTotalRemaining;

    [ObservableProperty]
    private bool _isCourseFilterActive;


    private readonly IRefreshService _refreshService;
    private readonly IConfigService _configService;

    [ObservableProperty]
    private ObservableCollection<DailyTransaction> _transactions = new();

    [ObservableProperty]
    private ObservableCollection<DailyTransaction> _filteredTransactions = new();

    [ObservableProperty]
    private string _currentFilter = "All";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteTransactionCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportExcelCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchReceiptNumber = string.Empty;

    [ObservableProperty]
    private bool _isPrivacyMode;

    [ObservableProperty]
    private ObservableCollection<Course> _courses = new();

    [ObservableProperty]
    private Course? _selectedCourseFilter;

    [ObservableProperty]
    private Course? _newEntryCourse;

    [ObservableProperty]
    private bool _showVoided;

    partial void OnShowVoidedChanged(bool value)
    {
        _ = LoadDataAsync();
    }

    private CancellationTokenSource? _loadCts;
    private readonly object _lock = new();

    [RelayCommand]
    private void TogglePrivacy()
    {
        IsPrivacyMode = !IsPrivacyMode;
    }

    // For Adding Entry (Income or Expense)
    [ObservableProperty]
    private string _newEntryTitle = string.Empty;

    [ObservableProperty]
    private string _newEntryAmount = string.Empty;

    [ObservableProperty]
    private bool _isEntryIncome = false; // Default to Expense

    private CancellationTokenSource? _searchCts;
    partial void OnSearchReceiptNumberChanged(string value)
    {
        CancellationToken ct;
        lock (_lock)
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            ct = _searchCts.Token;
        }
        
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, ct); 
                if (ct.IsCancellationRequested) return;
                await App.Current.Dispatcher.InvokeAsync(() => ApplyFilter());
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Unobserved error in receipt search debounce");
            }
        });
    }

    [ObservableProperty]
    private bool _isEntryDigital = false;

    [ObservableProperty]
    private CashReportPeriod _selectedPeriod = CashReportPeriod.Daily;

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        
        try 
        {
            await _enrollmentService.UpdateLatePenaltiesAsync();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "Error refreshing penalties during DailyCash initialization"); }

        await LoadDataAsync();
        _isInitialized = true;
    }

    [ObservableProperty]
    private DateTime _startDate = DateTime.Today;

    [ObservableProperty]
    private DateTime _endDate = DateTime.Today;

    [ObservableProperty]
    private DateTime _printFromDate = DateTime.Today;

    [ObservableProperty]
    private DateTime _printToDate = DateTime.Today;

    // P0 SECURITY: Gate expense operations on CanManageCash permission
    public bool CanAddExpense => _globalState.CurrentUser?.CanManageCash ?? false;

    // P0 SECURITY: Gate payment operations on CanManagePayments permission
    public bool CanManagePayments => _globalState.CurrentUser?.CanManagePayments ?? false;

    public bool CanViewReports => true;
    public bool IsConnected => _globalState.IsConnected;

    private readonly IDialogService _dialogService;

    private readonly IFinancialReportPrintService _printService;
    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public DailyCashViewModel(IPaymentService paymentService, IExpenseService expenseService, ICourseService courseService, IGlobalState globalState, IDialogService dialogService, IFinancialReportPrintService printService, IRefreshService refreshService, IConfigService configService, IEnrollmentService enrollmentService)
    {
        _paymentService = paymentService;
        _expenseService = expenseService;
        _courseService = courseService;
        _globalState = globalState;
        _dialogService = dialogService;
        _printService = printService;
        _refreshService = refreshService;
        _configService = configService;
        _enrollmentService = enrollmentService;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(CanAddExpense));
                OnPropertyChanged(nameof(CanManagePayments));
                OnPropertyChanged(nameof(CanViewReports));
                OnPropertyChanged(nameof(IsConnected));

                AddEntryCommand.NotifyCanExecuteChanged();
                DeleteTransactionCommand.NotifyCanExecuteChanged();
                PrintReportCommand.NotifyCanExecuteChanged();
                ExportExcelCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        // AUTO REFRESH MESSAGING
        WeakReferenceMessenger.Default.Register<ExpenseChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        WeakReferenceMessenger.Default.Register<PaymentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        WeakReferenceMessenger.Default.Register<EnrollmentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        WeakReferenceMessenger.Default.Register<BranchChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        _ = LoadDataAsync();

        // Start Silent Refresh
        _refreshService.StartAutoRefresh(SilentRefreshAsync, _configService.Settings.AutoRefreshIntervalSeconds);
    }

    private async Task SilentRefreshAsync()
    {
        if (IsLoading || _isDisposed) return;
        
        var cts = new CancellationTokenSource();
        var ct = cts.Token;
        
        try
        {
            await LoadDataCoreAsync(ct, true); // Silent mode
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "DailyCash silent refresh failed");
        }
        finally
        {
            cts.Dispose();
        }
    }

    private bool _isDisposed;
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        WeakReferenceMessenger.Default.UnregisterAll(this);

        try
        {
            if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
            {
                npc.PropertyChanged -= _globalStateChangedHandler;
            }
            _refreshService?.StopAutoRefresh();
            
            lock (_lock)
            {
                _loadCts?.Cancel();
                _loadCts?.Dispose();
                _loadCts = null;

                _searchCts?.Cancel();
                _searchCts?.Dispose();
                _searchCts = null;
            }
        }
        catch { }
    }

    public List<KeyValuePair<CashReportPeriod, string>> PeriodOptions { get; } = new()
    {
        new(CashReportPeriod.Daily, "يومي"),
        new(CashReportPeriod.Weekly, "أسبوعي"),
        new(CashReportPeriod.Monthly, "شهري"),
        new(CashReportPeriod.Yearly, "سنوي"),
        new(CashReportPeriod.Custom, "فترة مخصصة")
    };

    private bool CanAddEntry()
    {
        return !IsLoading && CanAddExpense;
    }

    private bool CanDeleteTransaction(DailyTransaction? transaction)
    {
        // P0 SECURITY: Void/Restore requires CanManagePayments for system payments, CanManageCash for manual entries
        if (IsLoading || transaction == null) return false;
        if (transaction.IsManual)
            return _globalState.CurrentUser?.CanManageCash ?? false;
        return _globalState.CurrentUser?.CanManagePayments ?? false;
    }

    private bool CanPrintOrExport()
    {
        return !IsLoading && CanViewReports && Transactions != null && Transactions.Count > 0;
    }

    partial void OnSelectedPeriodChanged(CashReportPeriod value)
    {
        var now = DateTime.Today;
        switch (value)
        {
            case CashReportPeriod.Daily:
                StartDate = now;
                EndDate = now;
                break;
            case CashReportPeriod.Weekly:
                // Start of week (Saturday)
                var diff = (7 + (now.DayOfWeek - DayOfWeek.Saturday)) % 7;
                StartDate = now.AddDays(-1 * diff).Date;
                EndDate = StartDate.AddDays(6);
                break;
            case CashReportPeriod.Monthly:
                StartDate = new DateTime(now.Year, now.Month, 1);
                EndDate = StartDate.AddMonths(1).AddDays(-1);
                break;
            case CashReportPeriod.Yearly:
                StartDate = new DateTime(now.Year, 1, 1);
                EndDate = new DateTime(now.Year, 12, 31);
                break;
            case CashReportPeriod.Custom:
                // Keep current Start/End
                break;
        }
        _ = LoadDataDebouncedAsync();
    }

    partial void OnStartDateChanged(DateTime value)
    {
        if (SelectedPeriod == CashReportPeriod.Daily)
        {
            EndDate = value;
        }
        PrintFromDate = value;
        _ = LoadDataDebouncedAsync();
    }

    partial void OnEndDateChanged(DateTime value)
    {
        PrintToDate = value;
        _ = LoadDataDebouncedAsync();
    }

    async partial void OnSelectedCourseFilterChanged(Course? value)
    {
        await LoadDataDebouncedAsync();
    }

    private async Task LoadDataDebouncedAsync()
    {
        try
        {
            if (_isDisposed) return;
            
            CancellationToken ct;
            lock (_lock)
            {
                _loadCts?.Cancel();
                _loadCts?.Dispose();
                _loadCts = new CancellationTokenSource();
                ct = _loadCts.Token;
            }

            // Wait 300ms before loading to debounce rapid selection
            await Task.Delay(300, ct);
            if (ct.IsCancellationRequested) return;

            await LoadDataCoreAsync(ct, false);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "LoadDataDebouncedAsync failed");
        }
    }


    [RelayCommand]
    public async Task LoadDataAsync()
    {
        if (_isDisposed) return;
        
        CancellationToken ct;
        lock (_lock)
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            ct = _loadCts.Token;
        }

        await LoadDataCoreAsync(ct, false); 
    }

    private async Task LoadDataCoreAsync(CancellationToken ct, bool isSilent)
    {
        if (!isSilent) IsLoading = true;

        try
        {
            // Load Courses if not loaded
            if (Courses.Count == 0)
            {
                var allCourses = await _courseService.GetAllAsync(false);
                var listWithAll = new List<Course> { new Course { Id = 0, Name = "--- الكل (جميع الدورات) ---" } };
                listWithAll.AddRange(allCourses.OrderBy(c => c.Name));
                Courses = new ObservableCollection<Course>(listWithAll);
            }

            var start = StartDate.Date;
            var end = EndDate.Date.AddDays(1).AddTicks(-1);
            int? courseFilterId = (SelectedCourseFilter != null && SelectedCourseFilter.Id > 0) ? SelectedCourseFilter.Id : (int?)null;

            // PERFORMANCE: Load payments and expenses in parallel
            var paymentsTask = _paymentService.GetPaymentRowsByPeriodAsync(start, end, courseFilterId, ShowVoided, ct);
            var expensesTask = _expenseService.GetExpensesByPeriodAsync(start, end, courseFilterId, ShowVoided, ct);
            
            await Task.WhenAll(paymentsTask, expensesTask);

            if (ct.IsCancellationRequested) return;

            var paymentRows = await paymentsTask ?? new List<DailyPaymentRow>();
            var expensesList = await expensesTask ?? new List<Expense>();

            var actualExpenses = expensesList.Where(e => !e.IsIncome).ToList();
            var manualIncome = expensesList.Where(e => e.IsIncome).ToList();

            if (!ShowVoided)
            {
                // Payments are already filtered in the service if ShowVoided is false
            }

            decimal physicalPayments = paymentRows.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount);
            decimal digitalPayments = paymentRows.Where(p => p.Method != PaymentMethod.Cash).Sum(p => p.Amount);
            decimal physicalManualIncome = manualIncome.Where(i => i.Method == PaymentMethod.Cash).Sum(i => i.Amount);
            decimal digitalManualIncome = manualIncome.Where(i => i.Method != PaymentMethod.Cash).Sum(i => i.Amount);

            var list = new List<DailyTransaction>();

            foreach (var p in paymentRows)
            {
                bool isPhysical = p.Method == PaymentMethod.Cash;
                string methodLabel = p.Method == PaymentMethod.Cash ? "نقدي" :
                                   p.Method == PaymentMethod.VodafoneCash ? "كاش" : "فيزا/أخرى";

                string installmentLabel = p.InstallmentNumber == -1 ? "مقدم" : $"القسط {p.InstallmentNumber}";
                
                // If it's a penalty and they've paid more than just the base, label it appropriately.
                // Or simply append " (+ غرامة)" if the installment has a penalty.
                string titleLabel = p.IsPenalty ? $"{installmentLabel} (+ غرامة)" : installmentLabel;

                list.Add(new DailyTransaction
                {
                    Id = p.Id,
                    Type = "Income",
                    Title = $"{titleLabel} | {p.StudentName} ({p.CourseName})",
                    Amount = p.Amount,
                    Time = p.PaymentDate,
                    User = p.Username,
                    Details = $"{installmentLabel} | متبقي بالدورة: {p.StudentRemaining:N0} | سابق: {p.StudentPaidBefore:N0} | وسيلة: {methodLabel}",
                    ReceiptNumber = string.IsNullOrWhiteSpace(p.ReceiptNumber) ? "-" : p.ReceiptNumber,
                    IsManual = false,
                    IsPhysical = isPhysical,
                    InstallmentNumber = p.InstallmentNumber,
                    StudentRemaining = p.StudentRemaining,
                    StudentPaidBefore = p.StudentPaidBefore,
                    IsVoided = p.IsVoided
                });
            }

            foreach (var inc in manualIncome)
            {
                list.Add(new DailyTransaction
                {
                    Id = inc.Id,
                    Type = "Income",
                    Title = inc.Title,
                    Amount = inc.Amount,
                    Time = inc.Date,
                    User = inc.User?.Username ?? "Unknown",
                    Details = $"{(inc.Course != null ? "دورة: " + inc.Course.Name + " | " : "")}{inc.Description ?? "(إيراد إضافي)"}",
                    IsManual = true,
                    IsPhysical = inc.Method == PaymentMethod.Cash,
                    CourseId = inc.CourseId,
                    IsVoided = inc.IsVoided
                });
            }

            foreach (var e in actualExpenses)
            {
                bool isPhysical = e.Method == PaymentMethod.Cash;
                list.Add(new DailyTransaction
                {
                    Id = e.Id,
                    Type = "Expense",
                    Title = e.Title,
                    Amount = e.Amount,
                    Time = e.Date,
                    User = e.User?.Username ?? "Unknown",
                    Details = $"{(e.Course != null ? "دورة: " + e.Course.Name + " | " : "")}{e.Description ?? ""} ({(isPhysical ? "نقدي من الخزنة" : "خارج الخزنة")})",
                    IsManual = true,
                    IsPhysical = isPhysical,
                    CourseId = e.CourseId,
                    IsVoided = e.IsVoided
                });
            }

            // Calculate Totals - ALWAYS exclude voided items from balance cards
            // ShowVoided only controls list display, NOT the financial summary
            var activePaymentRows = paymentRows.Where(p => !p.IsVoided).ToList();
            var activeManualIncome = manualIncome.Where(i => !i.IsVoided).ToList();
            var activeExpenses = actualExpenses.Where(e => !e.IsVoided).ToList();

            decimal physInc = activePaymentRows.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount)
                            + activeManualIncome.Where(i => i.Method == PaymentMethod.Cash).Sum(i => i.Amount);
            decimal digiInc = activePaymentRows.Where(p => p.Method != PaymentMethod.Cash).Sum(p => p.Amount)
                            + activeManualIncome.Where(i => i.Method != PaymentMethod.Cash).Sum(i => i.Amount);
            decimal physExp = activeExpenses.Where(e => e.Method == PaymentMethod.Cash).Sum(e => e.Amount);
            decimal digiExp = activeExpenses.Where(e => e.Method != PaymentMethod.Cash).Sum(e => e.Amount);

            TotalPhysicalIncome = physInc;
            TotalDigitalIncome = digiInc;
            TotalIncome = physInc + digiInc;

            TotalPhysicalExpense = physExp;
            TotalDigitalExpense = digiExp;
            TotalExpense = physExp + digiExp;

            TreasuryBalance = Math.Round(TotalPhysicalIncome - TotalPhysicalExpense, 2);
            WalletBalance = Math.Round(TotalDigitalIncome - TotalDigitalExpense, 2);
            NetBalance = Math.Round(TotalIncome - TotalExpense, 2);

            Transactions = new ObservableCollection<DailyTransaction>(list.OrderByDescending(x => x.Time));
            ApplyFilter();

            // COURSE SPECIFIC SUMMARY (After main totals are set)
            if (courseFilterId.HasValue)
            {
                var summary = await _paymentService.GetCourseFinancialSummaryAsync(courseFilterId.Value, ct);
                CourseTotalAgreed = summary.TotalAgreed;
                CourseTotalPaid = summary.TotalPaid;
                CourseTotalRemaining = summary.TotalRemaining;
                IsCourseFilterActive = true;
            }
            else
            {
                CourseTotalAgreed = 0;
                CourseTotalPaid = 0;
                CourseTotalRemaining = 0;
                IsCourseFilterActive = false;
            }

        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        catch (ObjectDisposedException)
        {
            // ignored - expected during rapid refreshing
        }
        catch (SqlException ex) when (
            ct.IsCancellationRequested ||
            ex.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase))
        {
            // SQL Server may surface cancellation as SqlException; treat as normal cancellation.
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في تحميل البيانات: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            // The CTS disposal is handled at the caller level in debounced flows usually,
            // but for direct LoadDataAsync calls, we should be careful.
            // Actually, LoadDataDebouncedAsync and LoadDataAsync both manage _loadCts.
            // Let's add the safe disposal here if it matches.
            
            // Note: Since LoadDataCoreAsync is called by both, and both manage _loadCts,
            // we should probably let them handle disposal or do it here carefully.
            // Let's do it in the callers to be consistent with the pattern.
        }
    }

    [RelayCommand]
    public void FilterTransactions(string filter)
    {
        CurrentFilter = filter;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (Transactions == null) return;

        IEnumerable<DailyTransaction> filtered;
        if (CurrentFilter == "Income")
            filtered = Transactions.Where(t => t.IsIncome);
        else if (CurrentFilter == "Expense")
            filtered = Transactions.Where(t => !t.IsIncome);
        else
            filtered = Transactions;

        if (!string.IsNullOrWhiteSpace(SearchReceiptNumber))
        {
            filtered = filtered.Where(t => t.Details.Contains(SearchReceiptNumber, StringComparison.OrdinalIgnoreCase) 
                                        || t.Title.Contains(SearchReceiptNumber, StringComparison.OrdinalIgnoreCase));
        }

        var filteredList = filtered.ToList();
        FilteredTransactions = new ObservableCollection<DailyTransaction>(filteredList);

        // ✅ تحديث الإجماليات بناءً على الفلترة الحالية لتجنب الالتباس (باستثناء المحذوفات)
        var activeList = filteredList.Where(t => !t.IsVoided).ToList();
        
        TotalIncome = activeList.Where(t => t.IsIncome).Sum(t => t.Amount);
        TotalExpense = activeList.Where(t => !t.IsIncome).Sum(t => t.Amount);
        
        TotalPhysicalIncome = activeList.Where(t => t.IsIncome && t.IsPhysical).Sum(t => t.Amount);
        TotalDigitalIncome = activeList.Where(t => t.IsIncome && !t.IsPhysical).Sum(t => t.Amount);
        
        TotalPhysicalExpense = activeList.Where(t => !t.IsIncome && t.IsPhysical).Sum(t => t.Amount);
        TotalDigitalExpense = activeList.Where(t => !t.IsIncome && !t.IsPhysical).Sum(t => t.Amount);

        TreasuryBalance = Math.Round(TotalPhysicalIncome - TotalPhysicalExpense, 2);
        WalletBalance = Math.Round(TotalDigitalIncome - TotalDigitalExpense, 2);
        NetBalance = Math.Round(TotalIncome - TotalExpense, 2);
    }

    [RelayCommand(CanExecute = nameof(CanAddEntry))]
    public async Task AddEntry()
    {
        if (IsLoading) return;
        if (string.IsNullOrWhiteSpace(NewEntryTitle))
        {
            _dialogService.ShowWarning("يرجى إدخال البيان.");
            return;
        }

        if (!decimal.TryParse(NewEntryAmount, out decimal amount) || amount <= 0)
        {
            _dialogService.ShowWarning("يرجى إدخال مبلغ صحيح.");
            return;
        }

        IsLoading = true;
        try
        {
            var entry = new Expense
            {
                Title = NewEntryTitle,
                Amount = amount,
                Date = StartDate.Date.Add(DateTime.Now.TimeOfDay), // Combine view start date with current time
                Description = IsEntryIncome ? "Manual Income" : "Manual Expense",
                IsIncome = IsEntryIncome,
                Method = IsEntryDigital ? PaymentMethod.VodafoneCash : PaymentMethod.Cash,
                UserId = _globalState.CurrentUser?.Id,
                BranchId = _globalState.CurrentBranchId ?? _globalState.CurrentUser?.BranchId ?? 0,
                CourseId = (NewEntryCourse != null && NewEntryCourse.Id > 0) ? NewEntryCourse.Id : null
            };

            await _expenseService.AddAsync(entry);
            
            NewEntryTitle = string.Empty;
            NewEntryAmount = string.Empty;
            _dialogService.ShowInfo("تم إضافة الحركة بنجاح.");
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في الإضافة: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }
    
    [RelayCommand(CanExecute = nameof(CanDeleteTransaction))]
    public async Task DeleteTransaction(DailyTransaction transaction)
    {
         if (transaction == null) return;

         // Ask for Reason
         var reason = _dialogService.AskForInput("يرجى إدخال سبب الإلغاء (إجباري):", "تأكيد الإلغاء");
         if (string.IsNullOrWhiteSpace(reason)) return;

         try
         {
             if (transaction.IsManual) 
             {
                 // Manual Entry (Expense or Manual Income) -> Use ExpenseService
                 await _expenseService.VoidAsync(transaction.Id, reason);
                 await LoadDataAsync();
                 _dialogService.ShowInfo("تم إلغاء السجل بنجاح.");
             }
             else
             {
                 // System Payment -> Use PaymentService
                 var result = await _paymentService.VoidPaymentAsync(transaction.Id, reason);
                 if (result.Success)
                 {
                     await LoadDataAsync();
                     _dialogService.ShowInfo(result.Message);
                 }
                 else
                 {
                      _dialogService.ShowError($"فشل الإلغاء: {result.Message}");
                 }
             }
         }
         catch (Exception ex)
         {
             _dialogService.ShowError($"خطأ أثناء العملية: {ex.Message}");
         }
    }

    [RelayCommand]
    public async Task RestoreTransaction(DailyTransaction transaction)
    {
        if (transaction == null || !transaction.IsVoided) return;

        try
        {
            if (transaction.IsManual)
            {
                await _expenseService.RestoreAsync(transaction.Id);
                await LoadDataAsync();
                _dialogService.ShowInfo("تم استعادة السجل بنجاح.");
            }
            else
            {
                var result = await _paymentService.RestorePaymentAsync(transaction.Id);
                if (result.Success)
                {
                    await LoadDataAsync();
                    _dialogService.ShowInfo(result.Message);
                }
                else
                {
                    _dialogService.ShowError($"فشل الاستعادة: {result.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء العملية: {ex.Message}");
        }
    }
    [RelayCommand(CanExecute = nameof(CanPrintOrExport))]
    public async Task PrintReport()
    {
        if (FilteredTransactions.Count == 0)
        {
            _dialogService.ShowWarning("لا توجد بيانات للطباعة في هذه الفترة.");
            return;
        }

        IsLoading = true;
        try
        {
            string title = SelectedPeriod switch
            {
                CashReportPeriod.Daily => $"تقرير اليومية - {StartDate:dd/MM/yyyy}",
                CashReportPeriod.Weekly => $"تقرير الأسبوع - من {StartDate:dd/MM} إلى {EndDate:dd/MM/yyyy}",
                CashReportPeriod.Monthly => $"تقرير اليومية لشهر {StartDate:MM / yyyy}",
                CashReportPeriod.Yearly => $"تقرير اليومية لسنة {StartDate:yyyy}",
                _ => $"تقرير اليومية من {StartDate:dd/MM/yyyy} إلى {EndDate:dd/MM/yyyy}"
            };

            var finalResults = FilteredTransactions.ToList();
            decimal inc = finalResults.Where(r => r.IsIncome).Sum(r => r.Amount);
            decimal exp = finalResults.Where(r => !r.IsIncome).Sum(r => r.Amount);

            await _printService.PrintDailySheetAsync(finalResults, title, inc, exp, inc - exp, TreasuryBalance, WalletBalance, _globalState.CurrentUser?.Username ?? "System");
        }
        catch (Exception ex) { _dialogService.ShowError("خطأ في الطباعة: " + ex.Message); }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanPrintOrExport))]
    public async Task ExportExcel()
    {
         if (FilteredTransactions.Count == 0) return;

         try
         {
             var exportService = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IExportService>(App.Current.Services);
             var title = SelectedPeriod switch
             {
                 CashReportPeriod.Daily => $"تقرير اليومية - {StartDate:yyyy-MM-dd}",
                 _ => $"تقرير اليومية من {StartDate:yyyy-MM-dd} إلى {EndDate:yyyy-MM-dd}"
             };

             // 1. Create specialized projection for the report
             int index = 1;
             var exportData = FilteredTransactions.Select(t => new
             {
                 م = index++,
                 النوع = t.IsIncome ? "وارد 📥" : "صرف 📤",
                 وسيلة_الدفع = t.IsPhysical ? "كاش (خزنة)" : "ديجيتال (محفظة)",
                 رقم_الإيصال = t.ReceiptNumber,
                 الوقت = t.Time.ToString("yyyy/MM/dd hh:mm tt"),
                 البند = t.Title,
                 التفاصيل = t.Details,
                 المبلغ = t.Amount,
                 المستخدم = t.User
             }).ToList<object>();

             // 2. Add Summary Rows at the bottom
             exportData.Add(new { م = "", النوع = "", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "-------------------", التفاصيل = "", المبلغ = 0m, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "إجماليات", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "إجمالي الواردات", التفاصيل = "", المبلغ = TotalIncome, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "إجمالي المصروفات", التفاصيل = "", المبلغ = TotalExpense, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "الصافي", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "إجمالي السيولة (الصافي)", التفاصيل = "", المبلغ = NetBalance, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "-------------------", التفاصيل = "", المبلغ = 0m, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "التحصيل", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "المبلغ المطلوب تسليمه (نقدى - خزنة)", التفاصيل = "المبلغ الفعلي الموجود بالخزينة", المبلغ = TreasuryBalance, المستخدم = "" });
             exportData.Add(new { م = "", النوع = "", وسيلة_الدفع = "", رقم_الإيصال = "", الوقت = "", البند = "رصيد المحافظ والديجيتال", التفاصيل = "فودافون كاش / فيزا / بنك", المبلغ = WalletBalance, المستخدم = "" });

             var result = await exportService.ExportToExcelAsync(exportData, "DailyReport", title);
             
             if (result.Success) _dialogService.ShowInfo(result.Message);
             else _dialogService.ShowError(result.Message);
         }
         catch (Exception ex)
         {
             _dialogService.ShowError("خطأ في التصدير: " + ex.Message);
         }
    }
}


