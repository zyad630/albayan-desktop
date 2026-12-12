using System;

namespace CenterManagmentSystem.Models
{
    public class DailyTransaction
    {
        public int Id { get; set; } 
        public string Type { get; set; } = "Income"; 
        public string Title { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime Time { get; set; }
        public string User { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        [System.ComponentModel.Browsable(false)]
        public bool IsIncome => Type == "Income";
        
        [System.ComponentModel.Browsable(false)]
        public bool IsManual { get; set; } = false;
        
        [System.ComponentModel.Browsable(false)]
        public bool IsPhysical { get; set; } = true;

        public string ReceiptNumber { get; set; } = string.Empty;
        public int? CourseId { get; set; }
        public int InstallmentNumber { get; set; }
        public decimal StudentRemaining { get; set; }
        public decimal StudentPaidBefore { get; set; }
        public bool IsVoided { get; set; }
    }
}
