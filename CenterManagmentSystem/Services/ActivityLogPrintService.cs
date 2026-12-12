using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;

using System.Windows.Media.Imaging;
using System.Linq;

namespace CenterManagmentSystem.Services;

public interface IActivityLogPrintService
{
    Task PrintActivityLogReportAsync(List<ActivityLog> logs, DateTime startDate, DateTime endDate, string? filterUser, string? filterAction);
}

public class ActivityLogPrintService : IActivityLogPrintService
{
    private readonly IActivityLogService _logService;

    public ActivityLogPrintService(IActivityLogService logService)
    {
        _logService = logService;
    }

    public Task PrintActivityLogReportAsync(List<ActivityLog> logs, DateTime startDate, DateTime endDate, string? filterUser, string? filterAction)
    {
        FlowDocument doc = new FlowDocument();
        doc.FlowDirection = FlowDirection.RightToLeft;
        doc.PagePadding = new Thickness(40);
        doc.ColumnWidth = 999999; // Force single column
        doc.PageWidth = 816; // A4 width

        // 1. Logo & Branding
        try 
        {
            Image logo = new Image();
            logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Images/brand_logo.jpg"));
            logo.Width = 70;
            logo.Margin = new Thickness(0, 0, 0, 10);
            doc.Blocks.Add(new BlockUIContainer(logo) { TextAlignment = TextAlignment.Center });
        }
        catch { Serilog.Log.Warning("Could not load logo for activity report"); }

        Paragraph centerName = new Paragraph(new Run("مركز البيان للتدريب"))
        {
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 5)
        };
        doc.Blocks.Add(centerName);

        Paragraph header = new Paragraph(new Run("سجل النشاطات (Activity Log)"))
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Padding = new Thickness(8),
            Background = Brushes.Black,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 15)
        };
        doc.Blocks.Add(header);

        // 2. Report Info
        Paragraph info = new Paragraph();
        info.Inlines.Add(new Bold(new Run("الفترة: ")));
        info.Inlines.Add(new Run($"من {startDate:yyyy-MM-dd} إلى {endDate:yyyy-MM-dd}\n"));
        info.Inlines.Add(new Bold(new Run("تاريخ الطباعة: ")));
        info.Inlines.Add(new Run($"{DateTime.Now:yyyy/MM/dd HH:mm}\n"));
        
        if (!string.IsNullOrEmpty(filterUser))
        {
            info.Inlines.Add(new Bold(new Run("فلتر المستخدم: ")));
            info.Inlines.Add(new Run($"{filterUser}\n"));
        }
        
        if (!string.IsNullOrEmpty(filterAction))
        {
            info.Inlines.Add(new Bold(new Run("فلتر الحركة: ")));
            info.Inlines.Add(new Run($"{filterAction}\n"));
        }
        
        info.Inlines.Add(new Bold(new Run("إجمالي السجلات: ")));
        info.Inlines.Add(new Run($"{logs.Count}"));
        info.TextAlignment = TextAlignment.Right;
        info.Margin = new Thickness(0, 0, 0, 15);
        doc.Blocks.Add(info);

        doc.Blocks.Add(new BlockUIContainer(new Separator()));

        // Table
        Table table = new Table();
        table.CellSpacing = 0;
        table.BorderThickness = new Thickness(1);
        table.BorderBrush = Brushes.Black;

        // Define columns
        int colCount = 6;
        for (int i = 0; i < colCount; i++)
        {
            table.Columns.Add(new TableColumn());
        }

        // Header Row
        TableRowGroup headerGroup = new TableRowGroup();
        TableRow headerRow = new TableRow();
        headerRow.Background = new SolidColorBrush(Color.FromRgb(240, 240, 240));
        
        headerRow.Cells.Add(CreateHeaderCell("الوقت"));
        headerRow.Cells.Add(CreateHeaderCell("المستخدم"));
        headerRow.Cells.Add(CreateHeaderCell("الحركة"));
        headerRow.Cells.Add(CreateHeaderCell("نوع الكائن"));
        headerRow.Cells.Add(CreateHeaderCell("المعرف"));
        headerRow.Cells.Add(CreateHeaderCell("التفاصيل"));

        headerGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerGroup);

        // Data Rows
        TableRowGroup dataGroup = new TableRowGroup();
        
        foreach (var log in logs.OrderByDescending(l => l.Timestamp))
        {
            TableRow row = new TableRow();
            
            row.Cells.Add(CreateCell(log.Timestamp.ToString("yyyy-MM-dd HH:mm")));
            row.Cells.Add(CreateCell(log.User?.Username ?? "غير محدد"));
            row.Cells.Add(CreateCell(log.Action));
            row.Cells.Add(CreateCell(log.EntityType ?? "-"));
            row.Cells.Add(CreateCell(log.EntityId ?? "-"));
            row.Cells.Add(CreateCell(log.Details ?? "-"));

            dataGroup.Rows.Add(row);
        }

        table.RowGroups.Add(dataGroup);
        doc.Blocks.Add(table);

        // Summary Footer
        Paragraph summary = new Paragraph();
        summary.Inlines.Add(new LineBreak());
        summary.Inlines.Add(new Run("────────────────────────────────────────"));
        summary.Inlines.Add(new LineBreak());
        
        var uniqueUsers = logs.Select(l => l.UserId).Distinct().Count();
        var actionsByType = logs.GroupBy(l => l.Action)
            .Select(g => new { Action = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(5);
        
        summary.Inlines.Add(new Bold(new Run($"إجمالي السجلات: {logs.Count}")));
        summary.Inlines.Add(new LineBreak());
        summary.Inlines.Add(new Bold(new Run($"عدد المستخدمين: {uniqueUsers}")));
        summary.Inlines.Add(new LineBreak());
        summary.Inlines.Add(new Run("أكثر الحركات:"));
        summary.Inlines.Add(new LineBreak());
        
        foreach (var action in actionsByType)
        {
            summary.Inlines.Add(new Run($"  - {action.Action}: {action.Count}"));
            summary.Inlines.Add(new LineBreak());
        }
        
        summary.TextAlignment = TextAlignment.Center;
        summary.Margin = new Thickness(0, 20, 0, 0);
        doc.Blocks.Add(summary);

        // Print
        PrintDialog printDialog = new PrintDialog();
        if (printDialog.ShowDialog() == true)
        {
            IDocumentPaginatorSource idp = doc;
            printDialog.PrintDocument(idp.DocumentPaginator, $"ActivityLog_{DateTime.Now:yyyyMMdd}");
        }

        return Task.CompletedTask;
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

    private TableCell CreateCell(string text)
    {
        return new TableCell(new Paragraph(new Run(text))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 10
        })
        {
            BorderThickness = new Thickness(0, 0, 1, 1),
            BorderBrush = Brushes.Black,
            Padding = new Thickness(5)
        };
    }
}

