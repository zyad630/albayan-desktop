using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace CenterManagmentSystem.ViewModels;

public partial class FinancialReportViewModel : ObservableObject, IDisposable
{
    private readonly IExpenseService _expenseService;
    private readonly IExportService _exportService;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;

    // Filter Options
    [ObservableProperty]
    private DateTime _selectedDate = DateTime.Now;

    [ObservableProperty]
    private DateTime? _endDate; // For Custom Range

    [ObservableProperty]
    private ReportPeriod _selectedPeriod = ReportPeriod.Monthly; 

    // Data Summary
    [ObservableProperty]
    private decimal _totalIncome;

    [ObservableProperty]
    private decimal _totalExpense;

    [ObservableProperty]
    private decimal _netProfit;

    // Grid Data
    [ObservableProperty]
    private ObservableCollection<FinancialRecord> _records = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    private bool _isLoading;

    // Available Periods for ComboBox
    public ObservableCollection<ReportPeriod> AvailablePeriods { get; } = new(Enum.GetValues<ReportPeriod>());

    private readonly IFinancialReportPrintService _printService;

    private bool _isInitialized;
    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public FinancialReportViewModel(IExpenseService expenseService, IExportService exportService, IDialogService dialogService, IGlobalState globalState, IFinancialReportPrintService printService)
    {
        _expenseService = expenseService;
        _exportService = exportService;
        _dialogService = dialogService;
        _globalState = globalState;
        _printService = printService;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(CanViewReports));

                LoadDataCommand.NotifyCanExecuteChanged();
                ExportCommand.NotifyCanExecuteChanged();
                PrintCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        // Messaging for Real-time Connection
        WeakReferenceMessenger.Default.Register<PaymentChangedMessage>(this, async (r, m) =>
        {
            if (_isInitialized) await LoadData();
        });

        WeakReferenceMessenger.Default.Register<ExpenseChangedMessage>(this, async (r, m) =>
        {
            if (_isInitialized) await LoadData();
        });

        WeakReferenceMessenger.Default.Register<EnrollmentChangedMessage>(this, async (r, m) =>
        {
            if (_isInitialized) await LoadData();
        });
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _isInitialized = true;

        var sw = Stopwatch.StartNew();
        try
        {
            await LoadData();
        }
        finally
        {
            sw.Stop();
            Serilog.Log.Information("FinancialReportViewModel InitializeAsync took {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    public bool IsConnected => _globalState.IsConnected;
    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports == true;

    private bool CanLoadData()
    {
        return !IsLoading && CanViewReports;
    }

    private bool CanExport()
    {
        return !IsLoading && CanViewReports && Records.Count > 0;
    }

    private bool CanPrint()
    {
        return !IsLoading && CanViewReports && Records.Count > 0;
    }

    async partial void OnSelectedDateChanged(DateTime value)
    {
        if (!_isInitialized) return;
        await LoadData();
    }
    
    async partial void OnEndDateChanged(DateTime? value)
    {
        if (!_isInitialized) return;
        if (SelectedPeriod == ReportPeriod.Custom) await LoadData();
    }

    async partial void OnSelectedPeriodChanged(ReportPeriod value)
    {
        if (!_isInitialized) return;
        await LoadData();
    }

    [RelayCommand(CanExecute = nameof(CanLoadData))]
    public async Task LoadData()
    {
        if (IsLoading) return;
        IsLoading = true;

        var sw = Stopwatch.StartNew();

        try
        {
            DateTime start = DateTime.Now;
            DateTime end = DateTime.Now;

            // Date Calculation Logic
            switch (SelectedPeriod)
            {
                case ReportPeriod.Daily:
                    start = SelectedDate.Date;
                    end = SelectedDate.Date.AddDays(1);
                    break;
                case ReportPeriod.Weekly:
                     // Assuming week starts on Saturday
                     int diff = (7 + (SelectedDate.DayOfWeek - DayOfWeek.Saturday)) % 7;
                     start = SelectedDate.AddDays(-1 * diff).Date;
                     end = start.AddDays(7);
                    break;
                case ReportPeriod.Monthly:
                    start = new DateTime(SelectedDate.Year, SelectedDate.Month, 1);
                    end = start.AddMonths(1);
                    break;
                case ReportPeriod.Yearly:
                    start = new DateTime(SelectedDate.Year, 1, 1);
                    end = start.AddYears(1);
                    break;
                case ReportPeriod.YearToDate:
                    start = new DateTime(DateTime.Now.Year, 1, 1);
                    end = DateTime.Now;
                    break;
                case ReportPeriod.AllTime:
                    start = new DateTime(2000, 1, 1);
                    end = DateTime.Now.AddYears(100); // Far future
                    break;
                case ReportPeriod.Custom:
                    start = SelectedDate.Date;
                    end = EndDate?.Date.AddDays(1) ?? SelectedDate.Date.AddDays(1);
                    break;
            }

            var data = await _expenseService.GetFinancialsByPeriodAsync(start, end);
            
            Records = new ObservableCollection<FinancialRecord>(data);

            // Calc Totals
            TotalIncome = data.Where(r => r.IsIncome).Sum(r => r.Amount);
            TotalExpense = data.Where(r => !r.IsIncome).Sum(r => r.Amount);
            NetProfit = TotalIncome - TotalExpense;
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Financial Report Load Error");
             _dialogService.ShowError("فشل تحميل التقرير المالي.");
        }
        finally
        {
            sw.Stop();
            Serilog.Log.Information("FinancialReportViewModel LoadData took {ElapsedMs}ms", sw.ElapsedMilliseconds);
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    public async Task Export()
    {
        if (Records.Count == 0)
        {
            _dialogService.ShowWarning("لا توجد بيانات لتصديرها.");
            return;
        }

        string title = $"التقرير المالي ({GetPeriodText()}) - {SelectedDate:dd/MM/yyyy}";

        var exportData = Records.Select(r => new
        {
            التاريخ = r.Date.ToString("yyyy/MM/dd HH:mm"),
            النوع = r.IsIncome ? "واردات" : "مصروفات",
            التصنيف = r.Category,
            البيان = r.Description,
            المبلغ = r.Amount,
            المستخدم = r.User,
            الوسيلة = r.Method == PaymentMethod.Cash ? "نقدى" : "ديجيتال"
        });

        var result = await _exportService.ExportToExcelAsync(exportData, "FinancialReport", title);
        
        if (result.Success)
            _dialogService.ShowInfo(result.Message);
        else
            _dialogService.ShowError(result.Message);
    }
    
    [RelayCommand(CanExecute = nameof(CanPrint))]
    public async Task Print()
    {
         if (Records.Count == 0) return;
         
         await _printService.PrintFinancialReportAsync(Records, $"التقرير المالي - {GetPeriodText()}", TotalIncome, TotalExpense, NetProfit, _globalState.CurrentUser?.Username ?? "System");
    }

    private string GetPeriodText()
    {
        return SelectedPeriod switch
        {
            ReportPeriod.Daily => "يومي",
            ReportPeriod.Weekly => "أسبوعي",
            ReportPeriod.Monthly => "شهري",
            ReportPeriod.Yearly => "سنوي",
            ReportPeriod.YearToDate => "من بداية السنة",
            ReportPeriod.AllTime => "الكل (تراكمي)",
            ReportPeriod.Custom => "مخصص",
            _ => ""
        };
    }
}
