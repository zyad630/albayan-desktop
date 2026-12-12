namespace CenterManagmentSystem.Models;

public enum InstallmentStatus
{
    Pending,
    Paid,
    Overdue
}

public enum PaymentMethod
{
    Cash,
    Visa,
    VodafoneCash,
    Other
}

public enum InstallmentStatusFilter
{
    All,
    Pending,
    Overdue,
    Paid,
    OverdueAndDue
}

public enum CourseType
{
    Course,    // دورة
    Training   // تدريب
}

public enum ReportPeriod
{
    Daily,      // يومي
    Weekly,     // أسبوعي
    Monthly,    // شهري
    Yearly,     // سنوي
    YearToDate, // من بداية السنة
    AllTime,    // الكل
    Custom      // مخصص
}