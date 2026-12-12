using System.Globalization;
using System.Text;
using System.IO;
using ClosedXML.Excel;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.DTOs;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace CenterManagmentSystem.Services;

public interface ITreasuryReportService
{
    /// <summary>
    /// يجمع بيانات تقرير الخزنة لكل الفروع ليوم معين
    /// </summary>
    Task<List<BranchTreasuryReportDto>> GenerateAllBranchesReportAsync(
        DateTime date, CancellationToken ct = default);

    /// <summary>
    /// ينسّق رسالة واتساب لفرع واحد
    /// </summary>
    string FormatBranchWhatsAppMessage(BranchTreasuryReportDto report, DateTime date);

    /// <summary>
    /// توليد ملف إكسيل تفصيلي للخزنة لفرع معين وحفظه محلياً
    /// </summary>
    Task<string> GenerateDetailedExcelReportAsync(int branchId, DateTime date, string outputDirectory, CancellationToken ct = default);
}

public class TreasuryReportService : ITreasuryReportService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IConfigService _config;

    public TreasuryReportService(Func<AppDbContext> contextFactory, IConfigService config)
    {
        _contextFactory = contextFactory;
        _config = config;
    }

    public async Task<List<BranchTreasuryReportDto>> GenerateAllBranchesReportAsync(
        DateTime date, CancellationToken ct = default)
    {
        var results = new List<BranchTreasuryReportDto>();

        using var context = _contextFactory();

        // 1. جلب كل الفروع
        var branches = await context.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        if (branches.Count == 0)
        {
            Log.Warning("TreasuryReport: No branches found in database");
            return results;
        }

        var start = date.Date;
        var end = date.Date.AddDays(1);

        foreach (var branch in branches)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var report = await GenerateBranchReportAsync(context, branch, start, end, ct);
                results.Add(report);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "TreasuryReport: Failed to generate report for branch {BranchName}", branch.Name);
                // Continue with other branches
            }
        }

        return results;
    }

    private async Task<BranchTreasuryReportDto> GenerateBranchReportAsync(
        AppDbContext context, Branch branch, DateTime start, DateTime end, CancellationToken ct)
    {
        var report = new BranchTreasuryReportDto
        {
            BranchId = branch.Id,
            BranchName = branch.Name
        };

        // ============================================
        // 1. الدفعات (إيرادات أقساط الطلاب)
        // ============================================
        var payments = await context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.BranchId == branch.Id
                     && p.PaymentDate >= start
                     && p.PaymentDate < end
                     && !p.IsVoided)
            .Select(p => new
            {
                p.Amount,
                p.Method,
                StudentName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Student != null
                    ? p.Installment.Enrollment.Student.Name : "غير معروف",
                CourseName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Course != null
                    ? p.Installment.Enrollment.Course.Name : "عام",
                p.ReceiptNumber
            })
            .ToListAsync(ct);

        decimal cashPayments = payments.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount);
        decimal digitalPayments = payments.Where(p => p.Method != PaymentMethod.Cash).Sum(p => p.Amount);

        // ============================================
        // 2. المصروفات والإيرادات الإضافية (اليدوية)
        // ============================================
        var expenses = await context.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.BranchId == branch.Id
                     && e.Date >= start
                     && e.Date < end
                     && !e.IsVoided)
            .Include(e => e.User)
            .ToListAsync(ct);

        var actualExpenses = expenses.Where(e => !e.IsIncome).ToList();
        var manualIncome = expenses.Where(e => e.IsIncome).ToList();

        decimal cashManualIncome = manualIncome.Where(i => i.Method == PaymentMethod.Cash).Sum(i => i.Amount);
        decimal digitalManualIncome = manualIncome.Where(i => i.Method != PaymentMethod.Cash).Sum(i => i.Amount);

        decimal cashExpense = actualExpenses.Where(e => e.Method == PaymentMethod.Cash).Sum(e => e.Amount);
        decimal digitalExpense = actualExpenses.Where(e => e.Method != PaymentMethod.Cash).Sum(e => e.Amount);

        // ============================================
        // 3. حساب الإجماليات
        // ============================================
        report.CashIncome = cashPayments + cashManualIncome;
        report.DigitalIncome = digitalPayments + digitalManualIncome;
        report.TotalIncome = report.CashIncome + report.DigitalIncome;
        report.PaymentCount = payments.Count + manualIncome.Count;

        report.CashExpense = cashExpense;
        report.DigitalExpense = digitalExpense;
        report.TotalExpense = cashExpense + digitalExpense;
        report.ExpenseCount = actualExpenses.Count;

        report.TreasuryBalance = Math.Round(report.CashIncome - report.CashExpense, 2);
        report.WalletBalance = Math.Round(report.DigitalIncome - report.DigitalExpense, 2);
        report.NetBalance = Math.Round(report.TotalIncome - report.TotalExpense, 2);

        report.ManualIncomeTotal = manualIncome.Sum(i => i.Amount);

        // ============================================
        // 4. أكبر 5 مصروفات
        // ============================================
        report.TopExpenses = actualExpenses
            .OrderByDescending(e => e.Amount)
            .Take(5)
            .Select(e => $"{e.Title}: {e.Amount:N0} ج.م")
            .ToList();

        // ============================================
        // 5. أكبر 5 مدفوعات (أقساط)
        // ============================================
        report.TopPayments = payments
            .OrderByDescending(p => p.Amount)
            .Take(5)
            .Select(p => $"{p.StudentName} ({p.CourseName}): {p.Amount:N0} ج.م")
            .ToList();

        return report;
    }

    public string FormatBranchWhatsAppMessage(BranchTreasuryReportDto report, DateTime date)
    {
        var culture = new CultureInfo("ar-EG");
        var dayName = date.ToString("dddd", culture);
        var dateStr = date.ToString("yyyy/MM/dd");

        var sb = new StringBuilder();

        sb.AppendLine($"📊 تقرير خزنة فرع {report.BranchName}");
        sb.AppendLine($"📅 {dayName} {dateStr}");
        sb.AppendLine("━━━━━━━━━━━━━━━━━━");
        sb.AppendLine();

        // --- الإيرادات ---
        sb.AppendLine($"💰 إجمالي الإيرادات: {report.TotalIncome:N0} ج.م");
        sb.AppendLine($"   ├ نقدي: {report.CashIncome:N0} ج.م");
        sb.AppendLine($"   └ إلكتروني: {report.DigitalIncome:N0} ج.م");
        sb.AppendLine($"   📝 عدد العمليات: {report.PaymentCount}");

        if (report.ManualIncomeTotal > 0)
        {
            sb.AppendLine($"   💵 إيرادات إضافية: {report.ManualIncomeTotal:N0} ج.م");
        }

        sb.AppendLine();

        // --- المصروفات ---
        sb.AppendLine($"💸 إجمالي المصروفات: {report.TotalExpense:N0} ج.م");
        sb.AppendLine($"   ├ نقدي: {report.CashExpense:N0} ج.م");
        sb.AppendLine($"   └ إلكتروني: {report.DigitalExpense:N0} ج.م");
        sb.AppendLine($"   📝 عدد العمليات: {report.ExpenseCount}");
        sb.AppendLine();

        // --- الأرصدة ---
        sb.AppendLine($"🏦 رصيد الخزنة (نقدي): {report.TreasuryBalance:N0} ج.م");
        sb.AppendLine($"📱 رصيد المحفظة (إلكتروني): {report.WalletBalance:N0} ج.م");
        sb.AppendLine($"✅ صافي اليوم: {report.NetBalance:N0} ج.م");
        sb.AppendLine();

        // --- أكبر المصروفات ---
        if (report.TopExpenses.Count > 0)
        {
            sb.AppendLine("📌 أكبر المصروفات:");
            foreach (var exp in report.TopExpenses)
            {
                sb.AppendLine($"   • {exp}");
            }
            sb.AppendLine();
        }

        // --- أكبر المدفوعات ---
        if (report.TopPayments.Count > 0)
        {
            sb.AppendLine("🎓 أكبر المدفوعات:");
            foreach (var pay in report.TopPayments)
            {
                sb.AppendLine($"   • {pay}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("━━━━━━━━━━━━━━━━━━");
        sb.AppendLine($"⏰ تم الإرسال: {DateTime.Now:hh:mm tt}");
        sb.AppendLine($"🤖 تقرير تلقائي — {_config.CenterName}");

        return sb.ToString();
    }

    public async Task<string> GenerateDetailedExcelReportAsync(int branchId, DateTime date, string outputDirectory, CancellationToken ct = default)
    {
        using var context = _contextFactory();
        
        var branch = await context.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == branchId, ct);
            
        if (branch == null)
            throw new ArgumentException("الفرع غير موجود");
            
        var start = date.Date;
        var end = date.Date.AddDays(1);
        
        // Query payments (Detailed)
        var payments = await context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.BranchId == branchId
                     && p.PaymentDate >= start
                     && p.PaymentDate < end
                     && !p.IsVoided)
            .Include(p => p.User)
            .Include(p => p.Installment!)
                .ThenInclude(i => i.Enrollment!)
                    .ThenInclude(e => e.Student!)
            .Include(p => p.Installment!)
                .ThenInclude(i => i.Enrollment!)
                    .ThenInclude(e => e.Course!)
            .OrderBy(p => p.PaymentDate)
            .ToListAsync(ct);
            
        // Query expenses (Detailed)
        var expenses = await context.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.BranchId == branchId
                     && e.Date >= start
                     && e.Date < end
                     && !e.IsVoided)
            .Include(e => e.User)
            .OrderBy(e => e.Date)
            .ToListAsync(ct);
            
        // Reuse summary calculations
        var reportDto = await GenerateBranchReportAsync(context, branch, start, end, ct);
        
        Directory.CreateDirectory(outputDirectory);
        var safeBranchName = string.Join("_", branch.Name.Split(Path.GetInvalidFileNameChars()));
        var fileName = $"DailyReport_{date:yyyy-MM-dd}_{safeBranchName}.xlsx";
        var filePath = Path.Combine(outputDirectory, fileName);
        
        using (var workbook = new XLWorkbook())
        {
            // --- Sheet 1: الملخص ---
            var summarySheet = workbook.Worksheets.Add("ملخص الخزنة");
            summarySheet.RightToLeft = true;
            summarySheet.SheetView.ZoomScale = 110;
            
            // Merged Title Header
            var titleRange = summarySheet.Range("A1:C1");
            titleRange.Merge();
            titleRange.Value = $"تقرير خزنة فرع {branch.Name} - ليوم {date:yyyy/MM/dd}";
            titleRange.Style.Font.Bold = true;
            titleRange.Style.Font.FontSize = 16;
            titleRange.Style.Font.FontColor = XLColor.White;
            titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            titleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            summarySheet.Row(1).Height = 40;
            
            // Summary rows
            summarySheet.Cell("A3").Value = "إجمالي الإيرادات (نقدي + إلكتروني)";
            summarySheet.Cell("B3").Value = reportDto.TotalIncome;
            summarySheet.Cell("B3").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C3").Value = "ج.م";
            summarySheet.Cell("A3").Style.Font.Bold = true;
            summarySheet.Cell("B3").Style.Font.Bold = true;
            
            summarySheet.Cell("A4").Value = "├ الإيرادات النقدية (الكاش)";
            summarySheet.Cell("B4").Value = reportDto.CashIncome;
            summarySheet.Cell("B4").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C4").Value = "ج.م";
            
            summarySheet.Cell("A5").Value = "└ الإيرادات الإلكترونية";
            summarySheet.Cell("B5").Value = reportDto.DigitalIncome;
            summarySheet.Cell("B5").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C5").Value = "ج.م";
            
            summarySheet.Cell("A7").Value = "إجمالي المصروفات";
            summarySheet.Cell("B7").Value = reportDto.TotalExpense;
            summarySheet.Cell("B7").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C7").Value = "ج.م";
            summarySheet.Cell("A7").Style.Font.Bold = true;
            summarySheet.Cell("B7").Style.Font.Bold = true;
            
            summarySheet.Cell("A8").Value = "├ المصروفات النقدية";
            summarySheet.Cell("B8").Value = reportDto.CashExpense;
            summarySheet.Cell("B8").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C8").Value = "ج.م";
            
            summarySheet.Cell("A9").Value = "└ المصروفات الإلكترونية";
            summarySheet.Cell("B9").Value = reportDto.DigitalExpense;
            summarySheet.Cell("B9").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C9").Value = "ج.م";
            
            summarySheet.Cell("A11").Value = "رصيد الخزنة الفعلي (كاش)";
            summarySheet.Cell("B11").Value = reportDto.TreasuryBalance;
            summarySheet.Cell("B11").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C11").Value = "ج.م";
            summarySheet.Cell("A11").Style.Font.Bold = true;
            summarySheet.Cell("B11").Style.Font.Bold = true;
            summarySheet.Cell("B11").Style.Fill.BackgroundColor = XLColor.FromHtml("#E2EFDA");
            
            summarySheet.Cell("A12").Value = "رصيد المحفظة الإلكترونية";
            summarySheet.Cell("B12").Value = reportDto.WalletBalance;
            summarySheet.Cell("B12").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C12").Value = "ج.م";
            summarySheet.Cell("A12").Style.Font.Bold = true;
            summarySheet.Cell("B12").Style.Font.Bold = true;
            
            summarySheet.Cell("A13").Value = "صافي اليوم الكلي";
            summarySheet.Cell("B13").Value = reportDto.NetBalance;
            summarySheet.Cell("B13").Style.NumberFormat.Format = "#,##0.00";
            summarySheet.Cell("C13").Value = "ج.م";
            summarySheet.Cell("A13").Style.Font.Bold = true;
            summarySheet.Cell("B13").Style.Font.Bold = true;
            summarySheet.Cell("B13").Style.Fill.BackgroundColor = XLColor.FromHtml("#DDEBF7");
            
            summarySheet.Cell("A15").Value = "عدد عمليات الإيراد";
            summarySheet.Cell("B15").Value = reportDto.PaymentCount;
            summarySheet.Cell("A16").Value = "عدد عمليات المصروف";
            summarySheet.Cell("B16").Value = reportDto.ExpenseCount;
            
            // Signatures Section
            int sigRow = 19;
            summarySheet.Cell(sigRow, 1).Value = "توقيع المحاسب:";
            summarySheet.Cell(sigRow, 1).Style.Font.Bold = true;
            summarySheet.Cell(sigRow, 3).Value = "توقيع مدير الفرع:";
            summarySheet.Cell(sigRow, 3).Style.Font.Bold = true;
            summarySheet.Cell(sigRow + 2, 1).Value = "............................";
            summarySheet.Cell(sigRow + 2, 3).Value = "............................";
            
            // Apply nice borders to summary table
            var summaryRange = summarySheet.Range("A3:C13");
            summaryRange.Style.Border.OutsideBorder = XLBorderStyleValues.Medium;
            summaryRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;




            

            
            summarySheet.Columns().AdjustToContents();
            
            // --- Sheet 2: الإيرادات التفصيلية ---
            var paySheet = workbook.Worksheets.Add("حركة الإيرادات بالتفصيل");
            paySheet.RightToLeft = true;
            paySheet.SheetView.ZoomScale = 110;
            
            // Headers
            paySheet.Cell(1, 1).Value = "م";
            paySheet.Cell(1, 2).Value = "رقم الإيصال";
            paySheet.Cell(1, 3).Value = "اسم الطالب";
            paySheet.Cell(1, 4).Value = "الدورة/الكورس";
            paySheet.Cell(1, 5).Value = "المبلغ";
            paySheet.Cell(1, 6).Value = "طريقة الدفع";
            paySheet.Cell(1, 7).Value = "المسؤول";
            paySheet.Cell(1, 8).Value = "الوقت";
            paySheet.Cell(1, 9).Value = "ملاحظات";
            
            var payHeaderRange = paySheet.Range("A1:I1");
            payHeaderRange.Style.Font.Bold = true;
            payHeaderRange.Style.Font.FontColor = XLColor.White;
            payHeaderRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2C3E50");
            payHeaderRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            paySheet.Row(1).Height = 25;
            
            int pRow = 2;
            for (int i = 0; i < payments.Count; i++)
            {
                var p = payments[i];
                paySheet.Cell(pRow, 1).Value = i + 1;
                paySheet.Cell(pRow, 2).Value = p.ReceiptNumber;
                
                string studentName = p.Installment?.Enrollment?.Student?.Name ?? "إيراد مباشر";
                string courseName = p.Installment?.Enrollment?.Course?.Name ?? "عام";
                
                paySheet.Cell(pRow, 3).Value = studentName;
                paySheet.Cell(pRow, 4).Value = courseName;
                
                paySheet.Cell(pRow, 5).Value = p.Amount;
                paySheet.Cell(pRow, 5).Style.NumberFormat.Format = "#,##0.00";
                
                paySheet.Cell(pRow, 6).Value = p.Method == PaymentMethod.Cash ? "نقدي (كاش)" : p.Method.ToString();
                paySheet.Cell(pRow, 7).Value = p.User?.Username ?? "غير معروف";
                paySheet.Cell(pRow, 8).Value = p.PaymentDate.ToString("hh:mm tt");
                paySheet.Cell(pRow, 9).Value = p.Note ?? "";
                
                for (int col = 1; col <= 9; col++)
                {
                    paySheet.Cell(pRow, col).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }
                
                pRow++;
            }
            
            if (payments.Count > 0)
            {
                var payTableRange = paySheet.Range(1, 1, pRow - 1, 9);
                payTableRange.CreateTable().Theme = XLTableTheme.TableStyleMedium2;
                paySheet.Columns().AdjustToContents();
            }
            else
            {
                paySheet.Cell(2, 1).Value = "لا توجد إيرادات مسجلة لهذا اليوم";
                paySheet.Range("A2:I2").Merge();
                paySheet.Range("A2:I2").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                paySheet.Range("A2:I2").Style.Font.Italic = true;
            }
            
            // --- Sheet 3: المصروفات التفصيلية ---
            var expSheet = workbook.Worksheets.Add("حركة المصروفات والإيرادات الأخرى");
            expSheet.RightToLeft = true;
            expSheet.SheetView.ZoomScale = 110;
            
            // Headers
            expSheet.Cell(1, 1).Value = "م";
            expSheet.Cell(1, 2).Value = "البند";
            expSheet.Cell(1, 3).Value = "المبلغ";
            expSheet.Cell(1, 4).Value = "النوع";
            expSheet.Cell(1, 5).Value = "طريقة الدفع";
            expSheet.Cell(1, 6).Value = "الوصف/التفاصيل";
            expSheet.Cell(1, 7).Value = "المسؤول";
            expSheet.Cell(1, 8).Value = "الوقت";
            
            var expHeaderRange = expSheet.Range("A1:H1");
            expHeaderRange.Style.Font.Bold = true;
            expHeaderRange.Style.Font.FontColor = XLColor.White;
            expHeaderRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#C0392B");
            expHeaderRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            expSheet.Row(1).Height = 25;
            
            int eRow = 2;
            for (int i = 0; i < expenses.Count; i++)
            {
                var e = expenses[i];
                expSheet.Cell(eRow, 1).Value = i + 1;
                expSheet.Cell(eRow, 2).Value = e.Title;
                
                expSheet.Cell(eRow, 3).Value = e.Amount;
                expSheet.Cell(eRow, 3).Style.NumberFormat.Format = "#,##0.00";
                
                expSheet.Cell(eRow, 4).Value = e.IsIncome ? "إيراد إضافي" : "مصروف";
                if (e.IsIncome)
                {
                    expSheet.Cell(eRow, 4).Style.Font.FontColor = XLColor.Green;
                    expSheet.Cell(eRow, 4).Style.Font.Bold = true;
                }
                else
                {
                    expSheet.Cell(eRow, 4).Style.Font.FontColor = XLColor.Red;
                }
                
                expSheet.Cell(eRow, 5).Value = e.Method == PaymentMethod.Cash ? "نقدي (كاش)" : e.Method.ToString();
                expSheet.Cell(eRow, 6).Value = e.Description ?? "";
                expSheet.Cell(eRow, 7).Value = e.User?.Username ?? "غير معروف";
                expSheet.Cell(eRow, 8).Value = e.Date.ToString("hh:mm tt");
                
                for (int col = 1; col <= 8; col++)
                {
                    expSheet.Cell(eRow, col).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }
                
                eRow++;
            }
            
            if (expenses.Count > 0)
            {
                var expTableRange = expSheet.Range(1, 1, eRow - 1, 8);
                expTableRange.CreateTable().Theme = XLTableTheme.TableStyleMedium3;
                expSheet.Columns().AdjustToContents();
            }
            else
            {
                expSheet.Cell(2, 1).Value = "لا توجد مصروفات أو إيرادات أخرى مسجلة لهذا اليوم";
                expSheet.Range("A2:H2").Merge();
                expSheet.Range("A2:H2").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                expSheet.Range("A2:H2").Style.Font.Italic = true;
            }
            
            workbook.SaveAs(filePath);
        }
        
        Log.Information("TreasuryReport: Detailed Excel report generated for branch {BranchId} at {Path}", branchId, filePath);
        return filePath;
    }
}
