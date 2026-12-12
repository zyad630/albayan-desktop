using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using System.Windows.Markup;
using System.IO;

namespace CenterManagmentSystem.Services;

public interface IPrintService
{
    void PrintReceipt(Student student, string amount, string date, string remaining, string details);
}

public class PrintService : IPrintService
{
    private readonly IGlobalState _globalState;
    private readonly Func<AppDbContext> _contextFactory;

    public PrintService(IGlobalState globalState, Func<AppDbContext> contextFactory)
    {
        _globalState = globalState;
        _contextFactory = contextFactory;
    }

    public void PrintReceipt(Student student, string amount, string date, string remaining, string details)
    {
        string branchName = "مركز البيان للتدريب";
        try
        {
            using var context = _contextFactory();
            var branchId = _globalState.CurrentBranchId;
            var branch = branchId.HasValue 
                ? context.Branches.IgnoreQueryFilters().FirstOrDefault(b => b.Id == branchId.Value)
                : context.Branches.IgnoreQueryFilters().FirstOrDefault();
            branchName = branch?.Name ?? branchName;
        }
        catch { }

        // 1. Create Document
        FlowDocument doc = new FlowDocument();
        doc.FlowDirection = FlowDirection.RightToLeft;
        doc.PagePadding = new Thickness(40); // Optimized for A4/A5
        doc.FontFamily = new FontFamily("Segoe UI");
        doc.ColumnWidth = 999999;
        doc.PageWidth = 816; // A4 Width in pixels

        // First Copy (Student)
        doc.Blocks.Add(CreateReceiptSection(student, amount, date, remaining, details, "نسخة الطالب", branchName));

        // Cutting Line
        doc.Blocks.Add(new Paragraph(new Run("✂ ──────────────────────────────────────────────────────────────────────────────────")) 
        { 
            TextAlignment = TextAlignment.Center, 
            Foreground = Brushes.Gray,
            Margin = new Thickness(0, 20, 0, 20),
            FontSize = 10
        });

        // Second Copy (Center)
        doc.Blocks.Add(CreateReceiptSection(student, amount, date, remaining, details, "نسخة المركز", branchName));

        // 7. Preview
        var previewWindow = new CenterManagmentSystem.Views.ReceiptPreviewWindow();
        previewWindow.DocViewer.Document = doc;
        previewWindow.ShowDialog();
    }

    private Section CreateReceiptSection(Student student, string amount, string date, string remaining, string details, string copyTitle, string branchName)
    {
        Section section = new Section();

        // 1. Center Name (Header)
        Paragraph headerContent = new Paragraph(new Run("مركز البيان"))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 30)
        };
        section.Blocks.Add(headerContent);

        // 2. Details (Name, Recipient, Paid, Remaining, Date)
        Grid contentGrid = new Grid { Margin = new Thickness(10, 0, 10, 0) };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Label
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Value

        int row = 0;
        
        void AddRow(string label, string value)
        {
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock tb = new TextBlock { FontSize = 16, Margin = new Thickness(0, 5, 0, 5) };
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
        AddRow("المبلغ المدفوع :", amount);
        
        string displayRemaining = (remaining == "0" || string.IsNullOrWhiteSpace(remaining)) ? "-" : remaining;
        AddRow("المبلغ المتبقي :", displayRemaining);
        AddRow("تاريخ الدفع :", date);

        section.Blocks.Add(new BlockUIContainer(contentGrid));

        // 3. Warning Text
        string warningText = "تم التنبيه على المتدرب او ما ينوب عنه انه في حاله انه تأخر عن الاقساط عن الميعاد المتفق عليه او انه قام بالرجوع عن قراره في التقديم فانه لا يسترد اي مبلغ مالي قام بدفعه وهذا للعلم ويوقع المتدرب على ذلك او ما ينوب عنه.";
        Paragraph warningParagraph = new Paragraph(new Run(warningText))
        {
            TextAlignment = TextAlignment.Justify,
            FontSize = 13,
            Margin = new Thickness(10, 20, 10, 20),
            LineHeight = 22
        };
        section.Blocks.Add(warningParagraph);

        // 4. Logo placeholder could go here if needed

        // 5. Signature on the LEFT side, shifted to the right via Margin to avoid edge alignment issues
        StackPanel signatureStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(150, 20, 0, 0)
        };
        
        signatureStack.Children.Add(new TextBlock 
        { 
            Text = "توقيع المتدرب", 
            FontSize = 16, 
            HorizontalAlignment = HorizontalAlignment.Center 
        });

        var signatureContainer = new BlockUIContainer(signatureStack)
        {
            FlowDirection = FlowDirection.LeftToRight
        };
        section.Blocks.Add(signatureContainer);

        // 6. Copy title
        Paragraph copyPara = new Paragraph(new Run(copyTitle))
        {
            TextAlignment = TextAlignment.Left,
            FontSize = 11,
            Foreground = Brushes.Gray,
            Margin = new Thickness(0, 5, 0, 0)
        };
        section.Blocks.Add(copyPara);

        return section;
    }

    private void AddSimpleRow(Grid grid, string label, string value, int row)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TextBlock lbl = new TextBlock { Text = label, FontSize = 16, Margin = new Thickness(0, 5, 10, 5) };
        Grid.SetRow(lbl, row);
        Grid.SetColumn(lbl, 0);
        grid.Children.Add(lbl);

        TextBlock val = new TextBlock { Text = value, FontSize = 16, Margin = new Thickness(0, 5, 0, 5) };
        Grid.SetRow(val, row);
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);
    }
}
