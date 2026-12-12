using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public interface IReportPrintService
{
    Task PrintInstallmentsReportAsync(List<Installment> installments, DateTime fromDate, DateTime toDate, InstallmentStatusFilter filter);
    Task PrintPaymentsReportAsync(List<Payment> payments, DateTime? fromDate, DateTime? toDate);
    Task PrintStudentsReportAsync(List<Student> students, string courseName);
    Task PrintCourseStatusReportAsync(List<ViewModels.CourseStudentStatusRow> rows, string courseName);
}

public class ReportPrintService : IReportPrintService
{
    private readonly AppDbContext _context;
    private readonly IGlobalState _globalState;

    public ReportPrintService(AppDbContext context, IGlobalState globalState)
    {
        _context = context;
        _globalState = globalState;
    }

    public async Task PrintInstallmentsReportAsync(List<Installment> installments, DateTime fromDate, DateTime toDate, InstallmentStatusFilter filter)
    {
        if (installments == null || installments.Count == 0)
        {
            throw new InvalidOperationException("لا توجد بيانات للطباعة.");
        }

        FlowDocument doc = new FlowDocument();
        doc.FlowDirection = FlowDirection.RightToLeft;
        doc.PagePadding = new Thickness(40);
        doc.ColumnWidth = 999999; // Force single column
        doc.PageWidth = 816; // A4 width in pixels (96 DPI)

        // Header (Branch-aware)
        var branchId = _globalState.CurrentBranchId;
        var branch = branchId.HasValue
            ? await _context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.Id == branchId.Value)
            : await _context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync();
        var branchName = branch?.Name ?? "مركز البيان للتدريب";

        // Main Container for Header
        BlockUIContainer headerContainer = new BlockUIContainer();
        Grid headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Logo
        headerGrid.Margin = new Thickness(0, 0, 0, 30);

        // Text Info (Right - since RTL)
        StackPanel textPanel = new StackPanel();
        textPanel.HorizontalAlignment = HorizontalAlignment.Center;
        
        TextBlock titleBlock = new TextBlock
        {
            Text = branchName,
            FontSize = 20, // Reduced slightly if huge
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Foreground = Brushes.Black // Dark Blue
        };
        
        TextBlock subTitleBlock = new TextBlock
        {
            Text = "تقرير الأقساط المالية",
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(44, 62, 80)),
            Margin = new Thickness(0, 10, 0, 0)
        };
        
        textPanel.Children.Add(titleBlock);
        textPanel.Children.Add(subTitleBlock);
        Grid.SetColumn(headerGrid, 0); // Takes main space
        headerGrid.Children.Add(textPanel);

        // Logo (Left - RTL)
        try
        {
             string logoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "brand_logo.jpg");
             if (System.IO.File.Exists(logoPath))
             {
                 var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                 bitmap.BeginInit();
                 bitmap.UriSource = new Uri(logoPath);
                 bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // Crucial for missing file safety
                 bitmap.EndInit();

                 System.Windows.Controls.Image logo = new System.Windows.Controls.Image();
                 logo.Source = bitmap;
                 logo.Width = 80;
                 logo.Height = 80;
                 logo.Stretch = Stretch.Uniform;
                 logo.HorizontalAlignment = HorizontalAlignment.Left;
                 Grid.SetColumn(headerGrid, 1);
                 headerGrid.Children.Add(logo);
             }
             else
             {
                 Serilog.Log.Warning("Report logo not found at {Path}", logoPath);
             }
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Failed to load report logo safely");
        }

        headerContainer.Child = headerGrid;
        doc.Blocks.Add(headerContainer);

        // Report Info Box
        Border infoBorder = new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(15),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromRgb(248, 249, 250)),
            Margin = new Thickness(0, 0, 0, 20)
        };
        
        StackPanel infoPanel = new StackPanel(); // Horizontal or grid?
        
        Grid infoGrid = new Grid();
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        
        // Col 1
        StackPanel p1 = new StackPanel();
        p1.Children.Add(new TextBlock { Text = $"من تاريخ: {fromDate:yyyy-MM-dd}", FontSize=14 });
        p1.Children.Add(new TextBlock { Text = $"إلى تاريخ: {toDate:yyyy-MM-dd}", FontSize=14, Margin=new Thickness(0,5,0,0) });

        // Col 2
        StackPanel p2 = new StackPanel();
        string filterText = filter switch
        {
            InstallmentStatusFilter.Pending => "مستحق",
            InstallmentStatusFilter.Overdue => "متأخر فقط",
            InstallmentStatusFilter.Paid => "مدفوع",
            InstallmentStatusFilter.OverdueAndDue => "مستحق ومتأخر",
            _ => "الكل"
        };
        p2.Children.Add(new TextBlock { Text = $"تصفية الحالة: {filterText}", FontSize=14, FontWeight=FontWeights.SemiBold });
        p2.Children.Add(new TextBlock { Text = $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd hh:mm tt}", FontSize=12, Foreground=Brushes.Gray, Margin=new Thickness(0,5,0,0) });

        Grid.SetColumn(p1, 0);
        Grid.SetColumn(p2, 1);
        infoGrid.Children.Add(p1);
        infoGrid.Children.Add(p2);
        
        infoPanel.Children.Add(infoGrid);
        infoBorder.Child = infoPanel;
        doc.Blocks.Add(new BlockUIContainer(infoBorder));

        // Table
        Table table = new Table();
        table.CellSpacing = 0;
        table.BorderThickness = new Thickness(1);
        table.BorderBrush = new SolidColorBrush(Color.FromRgb(200, 200, 200));

        // Define columns
        // Cells: ID, Name, Parent, Code, Phone, Amount, Date, Status = 8.
        int colCount = 8;
        for (int i = 0; i < colCount; i++)
        {
            table.Columns.Add(new TableColumn());
        }

        // Header Row
        TableRowGroup headerGroup = new TableRowGroup();
        TableRow headerRow = new TableRow();
        headerRow.Background = new SolidColorBrush(Color.FromRgb(41, 128, 185)); // Professional Blue
        
        // Helper to create White text header
        TableCell H(string t) => new TableCell(new Paragraph(new Run(t) { Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12 }) { TextAlignment = TextAlignment.Center }) { Padding = new Thickness(10) };

        headerRow.Cells.Add(H("م"));
        headerRow.Cells.Add(H("الاسم"));
        headerRow.Cells.Add(H("ولي الأمر"));
        headerRow.Cells.Add(H("الكود"));
        headerRow.Cells.Add(H("الهاتف"));
        headerRow.Cells.Add(H("المبلغ"));
        headerRow.Cells.Add(H("التاريخ"));
        headerRow.Cells.Add(H("الحالة"));

        headerGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerGroup);

        // Data Rows
        TableRowGroup dataGroup = new TableRowGroup();
        decimal totalAmount = 0;
        int rowNumber = 1;

        foreach (var installment in installments.OrderBy(i => i.DueDate))
        {
            var student = installment.Enrollment.Student;
            totalAmount += installment.Amount;

            TableRow row = new TableRow();
            
            // Highlight overdue rows
            if (!installment.IsPaid && installment.DueDate.Date < DateTime.Now.Date)
            {
                row.Background = new SolidColorBrush(Color.FromArgb(30, 255, 0, 0));
            }
            else if (installment.IsPaid)
            {
                row.Background = new SolidColorBrush(Color.FromArgb(30, 0, 255, 0));
            }

            row.Cells.Add(CreateCell(rowNumber++.ToString()));
            row.Cells.Add(CreateCell(student.Name));
            row.Cells.Add(CreateCell(student.ParentPhone ?? "-")); 
            row.Cells.Add(CreateCell(student.Code ?? "-"));
            row.Cells.Add(CreateCell(student.Phone ?? "-"));
            row.Cells.Add(CreateCell(installment.Amount.ToString("N2"), true));
            row.Cells.Add(CreateCell(installment.DueDate.ToString("yyyy-MM-dd")));
            
            string status = installment.IsPaid ? "مدفوع" : 
                           (installment.DueDate.Date < DateTime.Now.Date ? "متأخر" : "مستحق");
            row.Cells.Add(CreateCell(status));

            dataGroup.Rows.Add(row);
        }

        table.RowGroups.Add(dataGroup);
        doc.Blocks.Add(table);

        // Summary Footer
        Paragraph summary = new Paragraph();
        summary.Margin = new Thickness(0, 30, 0, 0);
        
        Border summaryBorder = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 15, 0, 0)
        };

        StackPanel summaryPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        
        var paidCount = installments.Count(i => i.IsPaid);
        var overdueCount = installments.Count(i => !i.IsPaid && i.DueDate.Date < DateTime.Now.Date);
        var pendingCount = installments.Count(i => !i.IsPaid && i.DueDate.Date >= DateTime.Now.Date);

        summaryPanel.Children.Add(new TextBlock { Text = "ملخص التقرير", FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        
        Grid summaryGrid = new Grid { Width = 500 };
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());
        
        void AddSummaryRow(string label, string value, int row)
        {
            summaryGrid.RowDefinitions.Add(new RowDefinition());
            var l = new TextBlock { Text = label, FontSize = 13, Margin = new Thickness(5) };
            var v = new TextBlock { Text = value, FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetRow(l, row); Grid.SetColumn(l, 1);
            Grid.SetRow(v, row); Grid.SetColumn(v, 0);
            summaryGrid.Children.Add(l);
            summaryGrid.Children.Add(v);
        }

        AddSummaryRow("إجمالي عدد الأقساط:", installments.Count.ToString(), 0);
        AddSummaryRow("إجمالي المبالغ:", $"{totalAmount:N2} ج.م", 1);
        AddSummaryRow("عدد الأقساط المدفوعة:", paidCount.ToString(), 2);
        AddSummaryRow("عدد الأقساط المتأخرة:", overdueCount.ToString(), 3);
        AddSummaryRow("عدد الأقساط المستحقة:", pendingCount.ToString(), 4);

        summaryPanel.Children.Add(summaryGrid);
        
        // Add "Generated by"
        summaryPanel.Children.Add(new TextBlock 
        { 
            Text = $"تم استخراج هذا التقرير بتاريخ {DateTime.Now:yyyy-MM-dd HH:mm} بواسطة نظام إدارة المركز", 
            FontSize = 10, 
            Foreground = Brushes.Gray, 
            Margin = new Thickness(0, 25, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        });

        summaryBorder.Child = summaryPanel;
        doc.Blocks.Add(new BlockUIContainer(summaryBorder));

        // Print
        try 
        {
            PrintDialog printDialog = new PrintDialog();
            if (printDialog.ShowDialog() == true)
            {
                IDocumentPaginatorSource idp = doc;
                printDialog.PrintDocument(idp.DocumentPaginator, $"Installments_Report_{DateTime.Now:yyyyMMdd}");
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to execute print dialog for installments report");
            MessageBox.Show("عذراً، تعذر بدء عملية الطباعة. يرجى التأكد من تعريف طابعة على الجهاز.", "خطأ في الطباعة", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private TableCell CreateHeaderCell(string text)
    {
        return new TableCell(new Paragraph(new Run(text))
        {
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            FontSize = 12
        })
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Black,
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromRgb(240, 240, 240))
        };
    }

    public async Task PrintPaymentsReportAsync(List<Payment> payments, DateTime? fromDate, DateTime? toDate)
    {
         if (!payments.Any()) throw new InvalidOperationException("No data");

         FlowDocument doc = CreateBaseDocument();
         doc.Blocks.Add(CreateCommonHeader(await GetBranchName(), "تقرير المدفوعات"));
         doc.Blocks.Add(CreateInfoSection(fromDate, toDate, "الكل"));

         Table table = CreateTable(6);
         table.RowGroups.Add(CreateHeaderRow("م", "رقم الإيصال", "المتدرب", "المبلغ", "التاريخ", "طريقة الدفع"));

         TableRowGroup dataGroup = new TableRowGroup();
         int i = 1;
         decimal total = 0;
         foreach (var p in payments)
         {
             total += p.Amount;
             TableRow row = new TableRow();
             row.Cells.Add(CreateCell((i++).ToString()));
             row.Cells.Add(CreateCell(p.ReceiptNumber ?? "-"));
             row.Cells.Add(CreateCell(p.Installment?.Enrollment?.Student?.Name ?? "-"));
             row.Cells.Add(CreateCell(p.Amount.ToString("N2"), true));
             row.Cells.Add(CreateCell(p.PaymentDate.ToString("yyyy-MM-dd")));
             row.Cells.Add(CreateCell(p.Method.ToString()));
             dataGroup.Rows.Add(row);
         }
         table.RowGroups.Add(dataGroup);
         doc.Blocks.Add(table);
         
         doc.Blocks.Add(CreateSummary($"إجمالي العمليات: {payments.Count}", $"إجمالي التحصيل: {total:N2} ج.م"));

         Print(doc, "Payments_Report");
    }

    public async Task PrintStudentsReportAsync(List<Student> students, string courseName)
    {
         if (!students.Any()) throw new InvalidOperationException("No data");

         FlowDocument doc = CreateBaseDocument();
         doc.Blocks.Add(CreateCommonHeader(await GetBranchName(), $"تقرير الطلاب - {courseName}"));
         
         Table table = CreateTable(5);
         table.RowGroups.Add(CreateHeaderRow("م", "الاسم", "الكود", "الهاتف", "ولي الأمر"));

         TableRowGroup dataGroup = new TableRowGroup();
         int i = 1;
         foreach (var s in students)
         {
             TableRow row = new TableRow();
             row.Cells.Add(CreateCell((i++).ToString()));
             row.Cells.Add(CreateCell(s.Name));
             row.Cells.Add(CreateCell(s.Code));
             row.Cells.Add(CreateCell(s.Phone));
             row.Cells.Add(CreateCell(s.ParentPhone));
             dataGroup.Rows.Add(row);
         }
         table.RowGroups.Add(dataGroup);
         doc.Blocks.Add(table);
         
         doc.Blocks.Add(CreateSummary($"عدد الطلاب: {students.Count}", ""));

         Print(doc, "Students_Report");
    }

    public async Task PrintCourseStatusReportAsync(List<ViewModels.CourseStudentStatusRow> rows, string courseName)
    {
         if (!rows.Any()) throw new InvalidOperationException("No data");

         FlowDocument doc = CreateBaseDocument();
         doc.Blocks.Add(CreateCommonHeader(await GetBranchName(), $"تقرير حالة الدورة - {courseName}"));
         
         // 9 columns: #, Name, Phone, Agreed, Paid, Remaining, Left, Next #, Next Date
         Table table = CreateTable(9);
         table.RowGroups.Add(CreateHeaderRow("م", "المتدرب", "الهاتف", "باقي له", "الإجمالي", "المدفوع", "المتبقي", "قسط رقم", "تاريخه"));

         TableRowGroup dataGroup = new TableRowGroup();
         int i = 1;
         foreach (var r in rows)
         {
             TableRow row = new TableRow();
             row.Cells.Add(CreateCell((i++).ToString()));
             row.Cells.Add(CreateCell(r.StudentName));
             row.Cells.Add(CreateCell(r.Phone));
             
             // "Fadel kam qast"
             row.Cells.Add(CreateCell(r.RemainingInstallmentsCount.ToString()));
             
             row.Cells.Add(CreateCell(r.TotalAgreed.ToString("N2"), true));
             row.Cells.Add(CreateCell(r.TotalPaid.ToString("N2"), true));
             row.Cells.Add(CreateCell(r.Remaining.ToString("N2"), true));
             
             // "Next installment number"
             row.Cells.Add(CreateCell(r.NextInstallmentNumber > 0 ? r.NextInstallmentNumber.ToString() : "-"));
             
             // "Next due date"
             row.Cells.Add(CreateCell(r.NextDueDate?.ToString("yyyy-MM-dd") ?? "-"));
             
             dataGroup.Rows.Add(row);
         }
         table.RowGroups.Add(dataGroup);
         doc.Blocks.Add(table);
         
         doc.Blocks.Add(CreateSummary($"عدد الطلاب: {rows.Count}", ""));

         Print(doc, "Course_Status_Report");
    }

    // --- Helpers Refactored for Reuse ---

    private FlowDocument CreateBaseDocument()
    {
        return new FlowDocument 
        { 
            FlowDirection = FlowDirection.RightToLeft, 
            PagePadding = new Thickness(40), 
            ColumnWidth = 999999,
            PageWidth = 816
        };
    }

    private async Task<string> GetBranchName()
    {
        var branchId = _globalState.CurrentBranchId;
        var branch = branchId.HasValue
            ? await _context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId.Value)
            : await _context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();
        return branch?.Name ?? "مركز البيان للتدريب";
    }

    private Block CreateCommonHeader(string branchName, string reportTitle)
    {
        BlockUIContainer headerContainer = new BlockUIContainer();
        Grid headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Logo
        headerGrid.Margin = new Thickness(0, 0, 0, 30);

        StackPanel textPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        textPanel.Children.Add(new TextBlock { Text = branchName, FontSize = 20, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center });
        textPanel.Children.Add(new TextBlock { Text = reportTitle, FontSize = 26, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(44, 62, 80)), Margin = new Thickness(0, 10, 0, 0) });
        
        Grid.SetColumn(headerGrid, 0);
        headerGrid.Children.Add(textPanel);

        // Logo Logic
        try
        {
             string logoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "brand_logo.jpg");
             if (System.IO.File.Exists(logoPath))
             {
                 var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                 bitmap.BeginInit();
                 bitmap.UriSource = new Uri(logoPath);
                 bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                 bitmap.EndInit();

                 System.Windows.Controls.Image logo = new System.Windows.Controls.Image 
                 { 
                     Source = bitmap, 
                     Width = 80, 
                     Height = 80, 
                     Stretch = Stretch.Uniform 
                 };
                 Grid.SetColumn(headerGrid, 1);
                 headerGrid.Children.Add(logo);
             }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load common header logo");
        }

        headerContainer.Child = headerGrid;
        return headerContainer;
    }

    private Block CreateInfoSection(DateTime? from, DateTime? to, string filterText)
    {
        Border infoBorder = new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Padding = new Thickness(15), CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(248, 249, 250)), Margin = new Thickness(0, 0, 0, 20) };
        StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
        
        if (from.HasValue && to.HasValue)
            p.Children.Add(new TextBlock { Text = $"الفترة: {from:yyyy-MM-dd} إلى {to:yyyy-MM-dd}", FontSize=14, Margin=new Thickness(0,0,20,0) });
            
        p.Children.Add(new TextBlock { Text = $"تاريخ الطباعة: {DateTime.Now:yyyy-MM-dd hh:mm tt}", FontSize=12, Foreground=Brushes.Gray });
        
        infoBorder.Child = p;
        return new BlockUIContainer(infoBorder);
    }
    
    private Table CreateTable(int cols)
    {
        Table table = new Table { CellSpacing = 0, BorderThickness = new Thickness(1), BorderBrush = Brushes.LightGray };
        for(int i=0; i<cols; i++) table.Columns.Add(new TableColumn());
        return table;
    }
    
    private TableRowGroup CreateHeaderRow(params string[] headers)
    {
        TableRowGroup g = new TableRowGroup();
        TableRow r = new TableRow { Background = new SolidColorBrush(Color.FromRgb(41, 128, 185)) };
        foreach(var h in headers) r.Cells.Add(CreateHeaderCell(h));
        g.Rows.Add(r);
        return g;
    }

    private Block CreateSummary(params string[] lines)
    {
        Paragraph p = new Paragraph { TextAlignment = TextAlignment.Center, Margin = new Thickness(0,20,0,0) };
        p.Inlines.Add(new Run("────────────────────────────────────────"));
        p.Inlines.Add(new LineBreak());
        foreach(var line in lines)
        {
            if(!string.IsNullOrEmpty(line))
            {
                p.Inlines.Add(new Bold(new Run(line)));
                p.Inlines.Add(new LineBreak());
            }
        }
        return p;
    }

    private void Print(FlowDocument doc, string title)
    {
        PrintDialog printDialog = new PrintDialog();
        if (printDialog.ShowDialog() == true)
        {
            IDocumentPaginatorSource idp = doc;
            printDialog.PrintDocument(idp.DocumentPaginator, title);
        }
    }
    private TableCell CreateCell(string text, bool isNumber = false)
    {
        return new TableCell(new Paragraph(new Run(text))
        {
            TextAlignment = isNumber ? TextAlignment.Left : TextAlignment.Center,
            FontSize = 11
        })
        {
            BorderThickness = new Thickness(0, 0, 1, 1),
            BorderBrush = Brushes.Black,
            Padding = new Thickness(5)
        };
    }
}

