namespace CenterManagmentSystem.DTOs;

/// <summary>
/// تقرير الخزنة اليومي لفرع واحد
/// </summary>
public class BranchTreasuryReportDto
{
    public int BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    
    // الإيرادات
    public decimal TotalIncome { get; set; }
    public decimal CashIncome { get; set; }
    public decimal DigitalIncome { get; set; }
    public int PaymentCount { get; set; }
    
    // المصروفات
    public decimal TotalExpense { get; set; }
    public decimal CashExpense { get; set; }
    public decimal DigitalExpense { get; set; }
    public int ExpenseCount { get; set; }
    
    // الأرصدة
    public decimal TreasuryBalance { get; set; }  // نقدي فقط
    public decimal WalletBalance { get; set; }    // إلكتروني فقط
    public decimal NetBalance { get; set; }       // صافي الكل
    
    // تفاصيل إضافية
    public List<string> TopExpenses { get; set; } = new();
    public List<string> TopPayments { get; set; } = new();
    public decimal ManualIncomeTotal { get; set; }
}
