using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Windows.Media.Imaging;
using System.Linq;

namespace CenterManagmentSystem.Services;

public interface IReceiptService
{
    void PrintReceipt(Payment payment, Student student, Course course, Installment installment, string? templateOverride = null, string? colorOverride = null);
    Task PrintDailyReportAsync(DateTime date, IEnumerable<Payment> payments, User? printedBy);
}

public class ReceiptService : IReceiptService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;

    public ReceiptService(Func<AppDbContext> contextFactory, IGlobalState globalState)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
    }

    public async Task PrintReceiptAsync(Payment payment, Student student, Course course, Installment installment, string? templateOverride = null, string? colorOverride = null)
    {
        if (payment == null || student == null || course == null) return;
        
        // 1. Fetch Config and Branch Info in Background
        PrintingConfig config;
        string branchName;
        decimal remaining = 0;
        
        try 
        {
            using (var context = _contextFactory())
            {
                config = await context.PrintingConfigs.AsNoTracking().FirstOrDefaultAsync() ?? new PrintingConfig();
                var branchId = _globalState.CurrentBranchId;
                var branch = branchId.HasValue
                    ? await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId.Value)
                    : await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();
                branchName = branch?.Name ?? "مركز البيان للتدريب";

                // Pre-calculate remaining balance to avoid DB call in UI thread
                int studentId = student?.Id ?? 0;
                int courseId = course?.Id ?? 0;
                var enrollment = await context.Enrollments
                   .AsNoTracking()
                   .FirstOrDefaultAsync(e => e.StudentId == studentId && e.CourseId == courseId);

                
                if (enrollment != null)
                {
                    var totalPaid = await context.Payments
                        .Where(p => !p.IsVoided && p.EnrollmentId == enrollment.Id)
                        .SumAsync(p => (decimal?)p.Amount) ?? 0m;
                    remaining = enrollment.TotalAgreedPrice - totalPaid;
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error fetching data for receipt");
            config = new PrintingConfig();
            branchName = "مركز البيان للتدريب";
        }

        if (!string.IsNullOrEmpty(templateOverride)) config.Template = templateOverride;
        if (!string.IsNullOrEmpty(colorOverride)) config.PrimaryColor = colorOverride;

        // 2. Switch to UI Thread for Document Creation and Printing
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            try 
            {
                InternalPrint(payment, student!, course!, installment, config, branchName, remaining);
            }
            catch (Exception ex) 
            { 
                Serilog.Log.Error(ex, "Printing Error"); 
                MessageBox.Show($"خطأ أثناء تحضير الطباعة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        });
    }

    private void InternalPrint(Payment payment, Student student, Course course, Installment installment, PrintingConfig config, string branchName, decimal remaining)
    {
        if (student == null || course == null || payment == null) return;

        PrintDialog printDialog = new PrintDialog();
        if (printDialog.ShowDialog() != true) return;

        // 1. Create Document
        FlowDocument doc = new FlowDocument();
        doc.FlowDirection = FlowDirection.RightToLeft;
        doc.FontFamily = new FontFamily("Segoe UI, Tahoma, Arial");
        
        double margin = 30; // Slightly smaller margin to fit two copies
        doc.PageWidth = printDialog.PrintableAreaWidth;
        doc.PageHeight = printDialog.PrintableAreaHeight;
        doc.PagePadding = new Thickness(margin);
        doc.ColumnWidth = printDialog.PrintableAreaWidth - (margin * 2);
        doc.ColumnGap = 0;

        // Add Trainee Copy
        AddReceiptCopy(doc, "نسخة المتدرب", payment, student, course, installment, config, branchName, remaining);

        // Add Separator Line
        Paragraph separator = new Paragraph(new Run("----------------------------------------------------------------------------------------------------------------"))
        {
            TextAlignment = TextAlignment.Center,
            Foreground = Brushes.LightGray,
            Margin = new Thickness(0, 10, 0, 10)
        };
        doc.Blocks.Add(separator);

        // Add Center Copy
        AddReceiptCopy(doc, "نسخة المركز", payment, student, course, installment, config, branchName, remaining);

        // Print
        try {
            IDocumentPaginatorSource idpSource = doc;
            idpSource.DocumentPaginator.PageSize = new Size(printDialog.PrintableAreaWidth, printDialog.PrintableAreaHeight);
            printDialog.PrintDocument(idpSource.DocumentPaginator, "Receipt_" + (payment.ReceiptNumber ?? "New"));
        } catch (Exception ex) { 
            Serilog.Log.Error(ex, "Printer error");
            MessageBox.Show($"فشل الطباعة: {ex.Message}");
        }
    }

    private void AddReceiptCopy(FlowDocument doc, string copyTitle, Payment payment, Student student, Course course, Installment installment, PrintingConfig config, string branchName, decimal remaining)
    {
        // 1. Center Name (Header)
        Paragraph headerContent = new Paragraph(new Run("مركز البيان"))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 20)
        };
        doc.Blocks.Add(headerContent);

        // 2. Details (Name, Recipient, Paid, Remaining, Date)
        Grid contentGrid = new Grid { Margin = new Thickness(10, 0, 10, 0) };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Label
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Value

        int row = 0;
        
        void AddRow(string label, string value)
        {
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock tb = new TextBlock { FontSize = 14, Margin = new Thickness(0, 5, 0, 5) };
            tb.Inlines.Add(new Run(label));
            tb.Inlines.Add(new Run(" " + value));
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            Grid.SetColumnSpan(tb, 2);
            contentGrid.Children.Add(tb);
            row++;
        }

        AddRow("الاسم:", student.Name ?? "غير مسجل");
        AddRow("المستلم:", "مركز البيان");
        AddRow("المبلغ المدفوع :", $"{payment.Amount:G29}");
        
        string displayRemaining = (remaining <= 0) ? "-" : remaining.ToString("G29");
        AddRow("المبلغ المتبقي :", displayRemaining);
        AddRow("تاريخ الدفع :", payment.PaymentDate.ToString("yyyy-MM-dd"));

        doc.Blocks.Add(new BlockUIContainer(contentGrid));

        // 3. Warning Text - using native Paragraph (stretches to full page width automatically)
        string warningText = "تم التنبيه على المتدرب او ما ينوب عنه انه في حاله انه تأخر عن الاقساط عن الميعاد المتفق عليه او انه قام بالرجوع عن قراره في التقديم فانه لا يسترد اي مبلغ مالي قام بدفعه وهذا للعلم ويوقع المتدرب على ذلك او ما ينوب عنه.";
        Paragraph warningParagraph = new Paragraph(new Run(warningText))
        {
            TextAlignment = TextAlignment.Justify,
            FontSize = 12,
            Margin = new Thickness(10, 15, 10, 15),
            LineHeight = 22
        };
        doc.Blocks.Add(warningParagraph);

        // 4. Logo
        try {
            Image logo = new Image { Width = 60, Height = 60, Margin = new Thickness(0, 5, 0, 5) };
            logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Images/brand_logo.jpg"));
            doc.Blocks.Add(new BlockUIContainer(logo) { TextAlignment = TextAlignment.Center });
        } catch { }

        // 5. Signature on the LEFT side, shifted to the right via Margin to avoid edge alignment issues
        StackPanel signatureStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(150, 10, 0, 0)
        };
        
        signatureStack.Children.Add(new TextBlock 
        { 
            Text = "توقيع المتدرب", 
            FontSize = 14, 
            HorizontalAlignment = HorizontalAlignment.Center 
        });

        var signatureContainer = new BlockUIContainer(signatureStack)
        {
            FlowDirection = FlowDirection.LeftToRight
        };
        doc.Blocks.Add(signatureContainer);

        // 6. Copy title - small text on its own line
        Paragraph copyPara = new Paragraph(new Run(copyTitle))
        {
            TextAlignment = TextAlignment.Left,
            FontSize = 10,
            Foreground = Brushes.Gray,
            Margin = new Thickness(0, 5, 0, 0)
        };
        doc.Blocks.Add(copyPara);
    }


    public void PrintReceipt(Payment payment, Student student, Course course, Installment installment, string? templateOverride = null, string? colorOverride = null)
    {
         _ = PrintReceiptAsync(payment, student, course, installment, templateOverride, colorOverride);
    }

    public async Task PrintDailyReportAsync(DateTime date, IEnumerable<Payment> payments, User? printedBy)
    {
        string branchName;
        using (var context = _contextFactory())
        {
            var branchId = _globalState.CurrentBranchId;
            var branch = branchId.HasValue
                ? await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId.Value)
                : await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();
            branchName = branch?.Name ?? "مركز البيان للتدريب";
        }

        await Application.Current.Dispatcher.InvokeAsync(() => 
        {
            PrintDialog printDialog = new PrintDialog();
            if (printDialog.ShowDialog() != true) return;

            FlowDocument doc = new FlowDocument();
            doc.FlowDirection = FlowDirection.RightToLeft;
            doc.FontFamily = new FontFamily("Segoe UI, Tahoma, Arial");
            
            // CRITICAL: Match printer area and handle margins correctly
            double margin = 40;
            doc.PageWidth = printDialog.PrintableAreaWidth;
            doc.PageHeight = printDialog.PrintableAreaHeight;
            doc.PagePadding = new Thickness(margin);
            doc.ColumnWidth = printDialog.PrintableAreaWidth - (margin * 2);
            doc.ColumnGap = 0;


            // 1. Logo & Header
            try 
            {
                Image logo = new Image();
                logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Images/brand_logo.jpg"));
                logo.Width = 70;
                logo.FlowDirection = FlowDirection.LeftToRight;
                logo.Margin = new Thickness(0, 0, 0, 10);
                doc.Blocks.Add(new BlockUIContainer(logo) { TextAlignment = TextAlignment.Center });
            }
            catch { Serilog.Log.Warning("Could not load logo for daily report"); }

            Paragraph centerName = new Paragraph(new Run(branchName))
            {
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 5)
            };
            doc.Blocks.Add(centerName);

            Paragraph title = new Paragraph(new Run($"تقرير الخزنة اليومية - {date:yyyy-MM-dd}"))
            {
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Padding = new Thickness(8),
                Background = Brushes.Black,
                Foreground = Brushes.White,
                Margin = new Thickness(0,0,0,15)
            };
            doc.Blocks.Add(title);

            Paragraph info = new Paragraph();
            info.Inlines.Add(new Bold(new Run("تاريخ التقرير: ")));
            info.Inlines.Add(new Run($"{date:yyyy/MM/dd}        "));
            info.Inlines.Add(new Bold(new Run("تاريخ الطباعة: ")));
            info.Inlines.Add(new Run($"{DateTime.Now:yyyy/MM/dd HH:mm}\n"));
            info.Inlines.Add(new Bold(new Run("الموظف المسؤول: ")));
            info.Inlines.Add(new Run($"{printedBy?.Username ?? "النظام"}"));
            info.TextAlignment = TextAlignment.Right;
            info.Margin = new Thickness(0, 0, 0, 20);
            doc.Blocks.Add(info);

            doc.Blocks.Add(new BlockUIContainer(new Separator()));

            // Table
            Table table = new Table();
            table.CellSpacing = 0;
            table.BorderThickness = new Thickness(1);
            table.BorderBrush = Brushes.Black;
            
            // Columns
            int colCount = 6;
            for(int i=0; i<colCount; i++) table.Columns.Add(new TableColumn());
            
            // Header Row
            TableRowGroup headerGroup = new TableRowGroup();
            TableRow headerRow = new TableRow();
            headerRow.Background = Brushes.LightGray;
            headerRow.Cells.Add(CreateHeaderCell("الوقت"));
            headerRow.Cells.Add(CreateHeaderCell("رقم الإيصال"));
            headerRow.Cells.Add(CreateHeaderCell("المتدرب"));
            headerRow.Cells.Add(CreateHeaderCell("طريقة الدفع"));
            headerRow.Cells.Add(CreateHeaderCell("المبلغ"));
            headerRow.Cells.Add(CreateHeaderCell("الموظف المستلم"));
            headerGroup.Rows.Add(headerRow);
            table.RowGroups.Add(headerGroup);

            // Data Rows
            TableRowGroup dataGroup = new TableRowGroup();
            decimal total = 0;
            decimal cashTotal = 0;
            decimal visaTotal = 0;
            decimal vodafoneTotal = 0;
            decimal otherTotal = 0;
            
            foreach (var p in payments)
            {
                total += p.Amount;
                
                switch (p.Method)
                {
                    case PaymentMethod.Cash:
                        cashTotal += p.Amount;
                        break;
                    case PaymentMethod.Visa:
                        visaTotal += p.Amount;
                        break;
                    case PaymentMethod.VodafoneCash:
                        vodafoneTotal += p.Amount;
                        break;
                    default:
                        otherTotal += p.Amount;
                        break;
                }
                
                TableRow row = new TableRow();
                row.Cells.Add(CreateCell(p.PaymentDate.ToString("HH:mm")));
                row.Cells.Add(CreateCell(p.ReceiptNumber ?? "-"));
                var studentName = p.Installment?.Enrollment?.Student?.Name ?? p.Enrollment?.Student?.Name ?? "غير محدد";
                row.Cells.Add(CreateCell(studentName));
                row.Cells.Add(CreateCell(GetMethodName(p.Method)));
                row.Cells.Add(CreateCell(p.Amount.ToString("N2"), true));
                row.Cells.Add(CreateCell(p.User?.Username ?? "غير محدد"));
                dataGroup.Rows.Add(row);
            }
            table.RowGroups.Add(dataGroup);
            doc.Blocks.Add(table);

            // Footer Summary
            Paragraph summary = new Paragraph()
            {
                TextAlignment = TextAlignment.Right,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 20, 0, 10)
            };
            summary.Inlines.Add(new Run("────────────────────────────────────────"));
            summary.Inlines.Add(new LineBreak());
            summary.Inlines.Add(new Run($"إجمالي نقدي: {cashTotal:N2} ج.م"));
            summary.Inlines.Add(new LineBreak());
            summary.Inlines.Add(new Run($"إجمالي فيزا: {visaTotal:N2} ج.م"));
            summary.Inlines.Add(new LineBreak());
            summary.Inlines.Add(new Run($"إجمالي كاش: {vodafoneTotal:N2} ج.م"));
            if (otherTotal > 0)
            {
                summary.Inlines.Add(new LineBreak());
                summary.Inlines.Add(new Run($"إجمالي أخرى: {otherTotal:N2} ج.م"));
            }
            summary.Inlines.Add(new LineBreak());
            summary.Inlines.Add(new Run("────────────────────────────────────────"));
            summary.Inlines.Add(new LineBreak());
            summary.Inlines.Add(new Run($"الإجمالي الكلي: {total:N2} ج.م")
            {
                FontSize = 18
            });
            doc.Blocks.Add(summary);

            // Signatures
            Table sigTable = new Table { Margin = new Thickness(0, 40, 0, 0) };
            sigTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            sigTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            TableRowGroup sigGroup = new TableRowGroup();
            TableRow sigRow = new TableRow();
            sigRow.Cells.Add(new TableCell(new Paragraph(new Run("توقيع الموظف المسؤول:\n\n.......................")) { TextAlignment = TextAlignment.Center }));
            sigRow.Cells.Add(new TableCell(new Paragraph(new Run("توقيع المحاسب/المدير:\n\n.......................")) { TextAlignment = TextAlignment.Center }));
            sigGroup.Rows.Add(sigRow);
            sigTable.RowGroups.Add(sigGroup);
            doc.Blocks.Add(sigTable);

            try 
            {
                IDocumentPaginatorSource idp = doc;
                idp.DocumentPaginator.PageSize = new Size(printDialog.PrintableAreaWidth, printDialog.PrintableAreaHeight);
                printDialog.PrintDocument(idp.DocumentPaginator, $"DailyReport_{date:yyyyMMdd}");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Daily report printing failed");
                MessageBox.Show("فشل طباعة التقرير: " + ex.Message);
            }
        });
    }

    private TableCell CreateHeaderCell(string text)
    {
        return new TableCell(new Paragraph(new Run(text)) 
        { 
            FontWeight = FontWeights.Bold, 
            TextAlignment = TextAlignment.Center 
        }) { BorderThickness = new Thickness(0,0,0,1), BorderBrush = Brushes.Black, Padding = new Thickness(5) };
    }

    private TableCell CreateCell(string text, bool isNumber = false)
    {
        return new TableCell(new Paragraph(new Run(text))
        {
             TextAlignment = isNumber ? TextAlignment.Left : TextAlignment.Center
        }) { Padding = new Thickness(5) };
    }

    private string GetMethodName(PaymentMethod method)
    {
        return method switch 
        {
            PaymentMethod.Cash => "نقدي",
            PaymentMethod.Visa => "فيزا",
            PaymentMethod.VodafoneCash => "كاش",
            _ => method.ToString()
        };
    }
}
