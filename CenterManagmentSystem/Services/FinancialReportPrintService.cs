using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Printing;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CenterManagmentSystem.DTOs;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services
{
    public class FinancialReportPrintService : IFinancialReportPrintService
    {
        private readonly IConfigService _configService;

        public FinancialReportPrintService(IConfigService configService)
        {
            _configService = configService;
        }

        public Task PrintFinancialReportAsync(IEnumerable<FinancialRecord> records, string title, decimal totalIncome, decimal totalExpense, decimal netProfit, string printedBy)
        {
            return Task.Run(() =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    PrintDocument(records, title, totalIncome, totalExpense, netProfit, printedBy);
                });
            });
        }

        public Task PrintDailySheetAsync(IEnumerable<DailyTransaction> transactions, string title, decimal totalIncome, decimal totalExpense, decimal netBalance, decimal treasuryBalance, decimal walletBalance, string printedBy)
        {
            return Task.Run(() =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    PrintDailyDocument(transactions, title, totalIncome, totalExpense, netBalance, treasuryBalance, walletBalance, printedBy);
                });
            });
        }

        private void PrintDailyDocument(IEnumerable<DailyTransaction> transactions, string reportTitle, decimal inc, decimal exp, decimal balance, decimal treasury, decimal wallet, string printerName)
        {
            try
            {
                PrintDialog printDialog = new PrintDialog();
                if (printDialog.ShowDialog() == true)
                {
                    FlowDocument doc = new FlowDocument
                    {
                        PageHeight = printDialog.PrintableAreaHeight,
                        PageWidth = printDialog.PrintableAreaWidth,
                        PagePadding = new Thickness(40),
                        ColumnWidth = printDialog.PrintableAreaWidth,
                        FontFamily = new FontFamily("Segoe UI"),
                        FlowDirection = FlowDirection.RightToLeft
                    };

                    doc.Blocks.Add(CreateHeader(reportTitle));
                    doc.Blocks.Add(CreateDailySummarySection(inc, exp, balance, treasury, wallet));
                    doc.Blocks.Add(CreateDailySheetTable(transactions));
                    doc.Blocks.Add(CreateFooter(printerName));

                    IDocumentPaginatorSource idpSource = doc;
                    printDialog.PrintDocument(idpSource.DocumentPaginator, reportTitle);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ في الطباعة: {ex.Message}");
            }
        }



        private void PrintDocument(IEnumerable<FinancialRecord> records, string reportTitle, decimal inc, decimal exp, decimal profit, string printerName)
        {
            try
            {
                PrintDialog printDialog = new PrintDialog();
                if (printDialog.ShowDialog() == true)
                {
                    FlowDocument doc = new FlowDocument
                    {
                        PageHeight = printDialog.PrintableAreaHeight,
                        PageWidth = printDialog.PrintableAreaWidth,
                        PagePadding = new Thickness(40),
                        ColumnWidth = printDialog.PrintableAreaWidth,
                        FontFamily = new FontFamily("Segoe UI"),
                        FlowDirection = FlowDirection.RightToLeft
                    };

                    // 1. Header (Logo + Info)
                    doc.Blocks.Add(CreateHeader(reportTitle));

                    // 2. Summary Boxes
                    doc.Blocks.Add(CreateSummarySection(inc, exp, profit));

                    // 3. Transactions Table
                    doc.Blocks.Add(CreateTransactionsTable(records));

                    // 4. Footer & Signature
                    doc.Blocks.Add(CreateFooter(printerName));

                    IDocumentPaginatorSource idpSource = doc;
                    printDialog.PrintDocument(idpSource.DocumentPaginator, reportTitle);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Failed to print financial report");
                MessageBox.Show("حدث خطأ أثناء محاولة الطباعة. تأكد من توصيل الطابعة.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private Block CreateHeader(string title)
        {
            Table table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 20) };
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) }); // Right (Logo)
            table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) }); // Middle (Title)
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) }); // Left (Date)

            TableRowGroup group = new TableRowGroup();
            TableRow row = new TableRow();

            // Logo (Right)
            var logoCell = new TableCell();
            try
            {
                Image logo = new Image { Height = 60, HorizontalAlignment = HorizontalAlignment.Right };
                var logoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "brand_logo.jpg");
                if (File.Exists(logoPath))
                {
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(logoPath);
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.EndInit();
                    logo.Source = bi;
                    logoCell.Blocks.Add(new BlockUIContainer(logo));
                }
                else
                {
                    Serilog.Log.Warning("Financial report logo not found at {Path}", logoPath);
                }
            }
            catch (Exception ex) 
            { 
                Serilog.Log.Error(ex, "Failed to load logo for financial report");
            }
            row.Cells.Add(logoCell);

            // Title (Center)
            var centerStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            centerStack.Children.Add(new TextBlock { Text = _configService.CenterName, FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            centerStack.Children.Add(new TextBlock { Text = title, FontSize = 16, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
            row.Cells.Add(new TableCell(new BlockUIContainer(centerStack)));

            // Date (Left)
            var leftStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            leftStack.Children.Add(new TextBlock { Text = $"تاريخ التقرير:", FontWeight = FontWeights.Bold, FontSize = 12 });
            leftStack.Children.Add(new TextBlock { Text = DateTime.Now.ToString("dd/MM/yyyy hh:mm tt"), FontSize = 12 });
            row.Cells.Add(new TableCell(new BlockUIContainer(leftStack)));

            group.Rows.Add(row);
            table.RowGroups.Add(group);
            return table;
        }

        private Block CreateSummarySection(decimal inc, decimal exp, decimal profit)
        {
            Table table = new Table { CellSpacing = 10, Margin = new Thickness(0, 0, 0, 30) };
            for(int i=0; i<3; i++) table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            TableRowGroup group = new TableRowGroup();
            TableRow row = new TableRow();

            row.Cells.Add(CreateSummaryCell("إجمالي الإيرادات", inc, Brushes.Green));
            row.Cells.Add(CreateSummaryCell("إجمالي المصروفات", exp, Brushes.Red));
            row.Cells.Add(CreateSummaryCell("صافي الربح", profit, Brushes.Blue));

            group.Rows.Add(row);
            table.RowGroups.Add(group);
            return table;
        }

        private Block CreateDailySummarySection(decimal inc, decimal exp, decimal balance, decimal treasury, decimal wallet)
        {
            Table table = new Table { CellSpacing = 10, Margin = new Thickness(0, 0, 0, 30) };
            for (int i = 0; i < 4; i++) table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            TableRowGroup group = new TableRowGroup();
            
            // Row 1: Totals
            TableRow row1 = new TableRow();
            row1.Cells.Add(CreateSummaryCell("إجمالي الواردات", inc, Brushes.Green));
            row1.Cells.Add(CreateSummaryCell("إجمالي المصروفات", exp, Brushes.Red));
            row1.Cells.Add(CreateSummaryCell("صافي السيولة", balance, Brushes.Blue));
            row1.Cells.Add(CreateSummaryCell("رصيد الديجيتال", wallet, Brushes.DarkCyan));
            group.Rows.Add(row1);

            // Row 2: Handover
            TableRow row2 = new TableRow();
            var handoverCell = CreateSummaryCell("المبلغ المطلوب تسليمه (نقدى)", treasury, Brushes.DarkBlue);
            handoverCell.ColumnSpan = 4; // Make it prominent
            row2.Cells.Add(handoverCell);
            group.Rows.Add(row2);

            table.RowGroups.Add(group);
            return table;
        }

        private TableCell CreateSummaryCell(string title, decimal value, Brush color)
        {
            var border = new Border 
            { 
                BorderBrush = Brushes.LightGray, 
                BorderThickness = new Thickness(1), 
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10),
                Background = Brushes.GhostWhite
            };
            
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center });
            stack.Children.Add(new TextBlock { Text = value.ToString("N2"), FontSize = 18, FontWeight = FontWeights.Bold, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
            
            border.Child = stack;
            return new TableCell(new BlockUIContainer(border));
        }

        private Block CreateTransactionsTable(IEnumerable<FinancialRecord> records)
        {
            Table table = new Table { CellSpacing = 0, BorderBrush = Brushes.Black, BorderThickness = new Thickness(0.5) };
            
            // Columns
            table.Columns.Add(new TableColumn { Width = new GridLength(1.5, GridUnitType.Star) }); // Date
            table.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // Type
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });   // Category
            table.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // Method
            table.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) }); // Amount
            table.Columns.Add(new TableColumn { Width = new GridLength(2.2, GridUnitType.Star) });   // Details

            TableRowGroup headerGroup = new TableRowGroup();
            TableRow headerRow = new TableRow { Background = Brushes.LightGray };
            headerRow.Cells.Add(CreateHeaderCell("التاريخ"));
            headerRow.Cells.Add(CreateHeaderCell("النوع"));
            headerRow.Cells.Add(CreateHeaderCell("التصنيف"));
            headerRow.Cells.Add(CreateHeaderCell("الدفع"));
            headerRow.Cells.Add(CreateHeaderCell("المبلغ"));
            headerRow.Cells.Add(CreateHeaderCell("التفاصيل"));
            headerGroup.Rows.Add(headerRow);
            table.RowGroups.Add(headerGroup);

            TableRowGroup bodyGroup = new TableRowGroup();
            bool alt = false;
            foreach (var r in records)
            {
                TableRow row = new TableRow { Background = alt ? Brushes.WhiteSmoke : Brushes.White };
                
                row.Cells.Add(CreateTextCell(r.Date.ToString("yyyy/MM/dd HH:mm")));
                row.Cells.Add(CreateTextCell(r.IsIncome ? "إيراد" : "مصروف", r.IsIncome ? Brushes.Green : Brushes.Red, true));
                row.Cells.Add(CreateTextCell(r.Category));
                row.Cells.Add(CreateTextCell(r.Method == PaymentMethod.Cash ? "نقدى" : "ديجيتال"));
                row.Cells.Add(CreateTextCell(r.Amount.ToString("N2"), Brushes.Black, true));
                row.Cells.Add(CreateTextCell(r.Description));

                bodyGroup.Rows.Add(row);
                alt = !alt;
            }
            table.RowGroups.Add(bodyGroup);
            return table;
        }

        private Table CreateDailySheetTable(IEnumerable<DailyTransaction> transactions)
        {
            Table table = new Table
            {
                CellSpacing = 0,
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0.5),
                Margin = new Thickness(0, 20, 0, 0)
            };

            // Columns matching DailyCashView: Type, Receipt, Time, Method, Title, Amount, User
            table.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // Type
            table.Columns.Add(new TableColumn { Width = new GridLength(1.0, GridUnitType.Star) }); // Receipt
            table.Columns.Add(new TableColumn { Width = new GridLength(1.0, GridUnitType.Star) }); // Time
            table.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // Method
            table.Columns.Add(new TableColumn { Width = new GridLength(2.0, GridUnitType.Star) }); // Title/Description
            table.Columns.Add(new TableColumn { Width = new GridLength(1.0, GridUnitType.Star) }); // Amount
            table.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // User

            TableRowGroup headerGroup = new TableRowGroup();
            TableRow headerRow = new TableRow { Background = Brushes.LightGray };
            headerRow.Cells.Add(CreateHeaderCell("النوع"));
            headerRow.Cells.Add(CreateHeaderCell("الإيصال"));
            headerRow.Cells.Add(CreateHeaderCell("التاريخ/الوقت"));
            headerRow.Cells.Add(CreateHeaderCell("الوسيلة"));
            headerRow.Cells.Add(CreateHeaderCell("البيان"));
            headerRow.Cells.Add(CreateHeaderCell("المبلغ"));
            headerRow.Cells.Add(CreateHeaderCell("المستخدم"));
            headerGroup.Rows.Add(headerRow);
            table.RowGroups.Add(headerGroup);

            TableRowGroup dataGroup = new TableRowGroup();
            bool alt = false;
            foreach (var t in transactions)
            {
                // Row 1: Main Transaction Info
                TableRow row1 = new TableRow { Background = alt ? Brushes.WhiteSmoke : Brushes.White };
                
                row1.Cells.Add(CreateTextCell(t.IsIncome ? "وارد 📥" : "مصروف 📤", t.IsIncome ? Brushes.Green : Brushes.Red, true));
                row1.Cells.Add(CreateTextCell(string.IsNullOrWhiteSpace(t.ReceiptNumber) ? "-" : t.ReceiptNumber));
                row1.Cells.Add(CreateTextCell(t.Time.ToString("yyyy/MM/dd hh:mm tt")));
                row1.Cells.Add(CreateTextCell(t.IsPhysical ? "نقدى" : "ديجيتال"));
                
                // Title (Student Name & Course)
                row1.Cells.Add(CreateTextCell(t.Title, Brushes.Black, true));
                
                row1.Cells.Add(CreateTextCell(t.Amount.ToString("N2"), Brushes.Black, true));
                row1.Cells.Add(CreateTextCell(t.User));
                dataGroup.Rows.Add(row1);

                // Row 2: Details / Statement (If exists)
                if (!string.IsNullOrEmpty(t.Details))
                {
                    TableRow rowDetails = new TableRow { Background = alt ? Brushes.WhiteSmoke : Brushes.White };
                    
                    // Empty cells to align details under the 'Title' column (which is index 4)
                    rowDetails.Cells.Add(new TableCell(new Paragraph()) { ColumnSpan = 4 });
                    
                    var detailsCell = CreateTextCell("↳ " + t.Details, Brushes.DimGray, false);
                    detailsCell.FontSize = 10;
                    detailsCell.Padding = new Thickness(10, 0, 0, 5);
                    detailsCell.ColumnSpan = 3; // Spans Title, Amount, and User columns or just enough to show
                    
                    rowDetails.Cells.Add(detailsCell);
                    dataGroup.Rows.Add(rowDetails);
                }
                
                alt = !alt;
            }
            table.RowGroups.Add(dataGroup);

            return table;
        }

        private TableCell CreateHeaderCell(string text)
        {
            return new TableCell(new Paragraph(new Run(text) { FontWeight = FontWeights.Bold })) 
            { 
                Padding = new Thickness(5), 
                BorderBrush = Brushes.Gray, 
                BorderThickness = new Thickness(0,0,0,1) 
            };
        }

        private TableCell CreateTextCell(string text, Brush? color = null, bool bold = false)
        {
            var p = new Paragraph(new Run(text) { Foreground = color ?? Brushes.Black });
            if (bold) p.FontWeight = FontWeights.Bold;
            return new TableCell(p) { Padding = new Thickness(5) };
        }

        private Block CreateFooter(string printerName)
        {
            StackPanel footerStack = new StackPanel { Margin = new Thickness(0, 40, 0, 0) };
            
            // Signatures
            Grid sigGrid = new Grid();
            sigGrid.ColumnDefinitions.Add(new ColumnDefinition());
            sigGrid.ColumnDefinitions.Add(new ColumnDefinition());
            
            StackPanel s1 = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            s1.Children.Add(new TextBlock { Text = "المحاسب", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            s1.Children.Add(new TextBlock { Text = ".......................", Margin = new Thickness(0, 30, 0, 0) });
            Grid.SetColumn(s1, 0);

            StackPanel s2 = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            s2.Children.Add(new TextBlock { Text = "المدير العام", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            s2.Children.Add(new TextBlock { Text = ".......................", Margin = new Thickness(0, 30, 0, 0) });
            Grid.SetColumn(s2, 1);

            sigGrid.Children.Add(s1);
            sigGrid.Children.Add(s2);
            
            footerStack.Children.Add(sigGrid);
            
            // Divider
            footerStack.Children.Add(new Border { Height = 1, Background = Brushes.LightGray, Margin = new Thickness(0, 20, 0, 10) });
            
            // System Info
            var infoStack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            infoStack.Children.Add(new TextBlock { Text = "تم إنشاء هذا التقرير تلقائياً بواسطة نظام إدارة المركز", FontSize = 10, Foreground = Brushes.Gray });
            // Remove Printed By as requested
            
            footerStack.Children.Add(infoStack);

            return new BlockUIContainer(footerStack);
        }
    }
}
