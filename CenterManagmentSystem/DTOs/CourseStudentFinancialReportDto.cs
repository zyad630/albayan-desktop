using System.ComponentModel;

namespace CenterManagmentSystem.DTOs;

public class CourseStudentFinancialReportDto
{
    [DisplayName("اسم المتدرب")]
    public string StudentName { get; set; } = string.Empty;

    [DisplayName("رقم الهاتف")]
    public string Phone { get; set; } = string.Empty;

    [DisplayName("تاريخ الاشتراك")]
    public DateTime SubscriptionDate { get; set; }

    [DisplayName("إجمالي المبلغ")]
    public decimal TotalAmount { get; set; }

    [DisplayName("المدفوع")]
    public decimal PaidAmount { get; set; }

    [DisplayName("المتبقي")]
    public decimal RemainingAmount { get; set; }

    [DisplayName("المتأخر")]
    public decimal OverdueAmount { get; set; }

    [DisplayName("الحالة")]
    public string Status { get; set; } = string.Empty;
}
