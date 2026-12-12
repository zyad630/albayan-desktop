using System;

namespace CenterManagmentSystem.Models;

public class FinancialRecord
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public string Type { get; set; } = string.Empty; // "Income" or "Expense"
    public string Category { get; set; } = string.Empty; // e.g. "Enrollment", "Manual", "Electricity"
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string User { get; set; } = string.Empty;
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash; // Added for treasury segmentation
    public bool IsIncome => Type == "Income";
}
