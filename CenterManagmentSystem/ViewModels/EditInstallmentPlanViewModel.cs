using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace CenterManagmentSystem.ViewModels;

public partial class EditInstallmentPlanViewModel : ObservableObject
{
    private readonly IEnrollmentService _enrollmentService;
    private readonly IDialogService _dialogService;
    private readonly Enrollment _enrollment;
    private bool _isUpdatingPreviewSum;

    [ObservableProperty]
    private int _currentTotalCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private int _newTotalCount;

    [ObservableProperty]
    private decimal _totalAgreedPrice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _reason = string.Empty;

    [ObservableProperty]
    private ObservableCollection<InstallmentPreview> _previewItems = new();

    [ObservableProperty]
    private decimal _remainingTotal;

    [ObservableProperty]
    private decimal _currentPreviewSum;

    public string StudentName => _enrollment.Student.Name;

    public Action? CloseAction { get; set; }

    public EditInstallmentPlanViewModel(Enrollment enrollment, IEnrollmentService enrollmentService, IDialogService dialogService)
    {
        _enrollment = enrollment;
        _enrollmentService = enrollmentService;
        _dialogService = dialogService;

        TotalAgreedPrice = enrollment.TotalAgreedPrice;
        CurrentTotalCount = enrollment.Installments.Count;
        NewTotalCount = CurrentTotalCount;

        GeneratePreview();
    }

    partial void OnNewTotalCountChanged(int value) => GeneratePreview();
    
    partial void OnTotalAgreedPriceChanged(decimal value)
    {
        if (_isUpdatingPreviewSum) return;
        GeneratePreview();
    }

    private void GeneratePreview()
    {
        PreviewItems.Clear();
        var paidInstallments = _enrollment.Installments.Where(i => i.IsPaid).OrderBy(i => i.DueDate).ToList();
        var unpaidInstallments = _enrollment.Installments.Where(i => !i.IsPaid).OrderBy(i => i.DueDate).ToList();
        var totalPaid = Math.Round(_enrollment.TotalPaid, 2);
        RemainingTotal = TotalAgreedPrice - totalPaid;

        if (NewTotalCount < paidInstallments.Count) return;

        // Show Paid (always)
        foreach (var paid in paidInstallments)
        {
            PreviewItems.Add(new InstallmentPreview
            {
                Status = "مدفوع",
                Amount = paid.Amount,
                DueDate = paid.DueDate,
                IsEditable = false
            });
        }

        int newUnpaidCount = NewTotalCount - paidInstallments.Count;
        if (newUnpaidCount <= 0) { UpdatePreviewSum(); return; }

        // KEY FIX: If count is unchanged, load the REAL unpaid installments
        // to preserve any manual edits the user previously made.
        bool countIsUnchanged = NewTotalCount == CurrentTotalCount && unpaidInstallments.Count == newUnpaidCount;

        if (countIsUnchanged)
        {
            foreach (var unpaid in unpaidInstallments)
            {
                var item = new InstallmentPreview
                {
                    Status = "غير مدفوع",
                    Amount = unpaid.Amount,
                    DueDate = unpaid.DueDate,
                    IsEditable = true
                };
                item.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(InstallmentPreview.Amount)) UpdatePreviewSum();
                    if (e.PropertyName == nameof(InstallmentPreview.DueDate)) ShiftDatesFrom(item);
                };
                PreviewItems.Add(item);
            }
        }
        else
        {
            // Count changed: generate equal-split new schedule
            decimal amountPerInstallment = Math.Round(RemainingTotal / newUnpaidCount, 2);
            decimal lastExtra = Math.Round(RemainingTotal - (amountPerInstallment * newUnpaidCount), 2);

            var firstUnpaid = unpaidInstallments.FirstOrDefault();
            DateTime anchorDate = firstUnpaid?.DueDate
                ?? (paidInstallments.LastOrDefault()?.DueDate.AddMonths(1)
                    ?? _enrollment.StartDate.AddMonths(1));

            for (int i = 0; i < newUnpaidCount; i++)
            {
                var amt = Math.Round(amountPerInstallment + (i == newUnpaidCount - 1 ? lastExtra : 0), 2);
                var item = new InstallmentPreview
                {
                    Status = "جديد",
                    Amount = amt,
                    DueDate = anchorDate.AddMonths(i),
                    IsEditable = true
                };
                item.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(InstallmentPreview.Amount)) UpdatePreviewSum();
                    if (e.PropertyName == nameof(InstallmentPreview.DueDate)) ShiftDatesFrom(item);
                };
                PreviewItems.Add(item);
            }
        }

        UpdatePreviewSum();
    }

    private void ShiftDatesFrom(InstallmentPreview changedItem)
    {
        int index = PreviewItems.IndexOf(changedItem);
        if (index < 0) return;

        var currentParent = changedItem.DueDate;
        for (int i = index + 1; i < PreviewItems.Count; i++)
        {
            if (PreviewItems[i].IsEditable)
            {
                currentParent = currentParent.AddMonths(1);
                PreviewItems[i].DueDate = currentParent;
            }
        }
    }

    private void UpdatePreviewSum()
    {
        CurrentPreviewSum = Math.Round(PreviewItems.Sum(x => x.Amount), 2);
        
        _isUpdatingPreviewSum = true;
        try
        {
            TotalAgreedPrice = CurrentPreviewSum;
        }
        finally
        {
            _isUpdatingPreviewSum = false;
        }
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    public bool CanConfirm => 
        NewTotalCount >= _enrollment.Installments.Count(i => i.IsPaid) && 
        !string.IsNullOrWhiteSpace(Reason) &&
        CurrentPreviewSum > 0;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    public async Task Confirm()
    {
        var manualList = PreviewItems
            .Where(x => x.IsEditable)
            .Select(x => (x.Amount, x.DueDate))
            .ToList();
            
        var originalPrice = _enrollment.TotalAgreedPrice;
        decimal? priceToUpdate = (Math.Abs(TotalAgreedPrice - originalPrice) > 0.01m) ? TotalAgreedPrice : null;

        var result = await _enrollmentService.RescheduleInstallmentsManualAsync(_enrollment.Id, manualList, Reason, priceToUpdate);
        if (result.Success)
        {
            _dialogService.ShowInfo(result.Message);
            CloseAction?.Invoke();
        }
        else
        {
            _dialogService.ShowError(result.Message);
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        CloseAction?.Invoke();
    }
}

public partial class InstallmentPreview : ObservableObject
{
    public string Status { get; set; } = string.Empty;
    
    [ObservableProperty]
    private decimal _amount;
    
    [ObservableProperty]
    private DateTime _dueDate;

    public bool IsEditable { get; set; }
}
