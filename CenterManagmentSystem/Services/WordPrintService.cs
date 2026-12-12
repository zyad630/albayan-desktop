using System.IO;
using System.Diagnostics;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using System.Windows;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public class WordPrintService : IPrintService
{
    private readonly string _templatePath;
    private readonly IDialogService _dialogService;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;

    public WordPrintService(IDialogService dialogService, Func<AppDbContext> contextFactory, IGlobalState globalState)
    {
        _dialogService = dialogService;
        _contextFactory = contextFactory;
        _globalState = globalState;
        
        // Use application directory for templates
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        _templatePath = Path.Combine(baseDir, "ايصال تقديم.docx");
    }

    public void PrintReceipt(Student student, string amount, string date, string remaining, string details)
    {
        if (!File.Exists(_templatePath))
        {
            _dialogService.ShowError($"ملف قالب الإيصال غير موجود في المسار: {_templatePath}\nيرجى التأكد من وجود الملف.");
            return;
        }

        try
        {
            string branchName = "مركز البيان للتدريب";
            List<string> allBranchNames = new();
            try
            {
                using var context = _contextFactory();
                var branchId = _globalState.CurrentBranchId;
                var branch = branchId.HasValue
                    ? context.Branches.IgnoreQueryFilters().FirstOrDefault(b => b.Id == branchId.Value)
                    : context.Branches.IgnoreQueryFilters().FirstOrDefault();
                branchName = branch?.Name ?? branchName;

                allBranchNames = context.Branches
                    .IgnoreQueryFilters()
                    .Select(b => b.Name)
                    .Where(n => n != null && n.Trim() != "")
                    .Distinct()
                    .ToList();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Failed to resolve branch name for Word receipt printing");
            }

            // 1. Create a temporary file
            string tempFile = Path.Combine(Path.GetTempPath(), $"Receipt_{student.Code}_{DateTime.Now.Ticks}.docx");
            File.Copy(_templatePath, tempFile, true);

            // 2. Open and Replace Text
            using (WordprocessingDocument wordDoc = WordprocessingDocument.Open(tempFile, true))
            {
                var mainPart = wordDoc.MainDocumentPart;
                if (mainPart?.Document?.Body == null)
                {
                    _dialogService.ShowError("الملف معطوب أو فارغ.");
                    return;
                }

                var body = mainPart.Document.Body;
                string bodyText = body.InnerText;

                // Smart Replacements
                // We do a simple Replace on all Text elements to preserve formatting
                var textElements = body.Descendants<Text>();

                ReplaceText(textElements, "{{StudentName}}", student.Name);
                ReplaceText(textElements, "{{Phone}}", student.Phone ?? "");
                ReplaceText(textElements, "{{Amount}}", amount);
                ReplaceText(textElements, "{{Date}}", date);
                ReplaceText(textElements, "{{Remaining}}", remaining);
                ReplaceText(textElements, "{{Details}}", details);
                ReplaceText(textElements, "{{BranchName}}", branchName);
                ReplaceText(textElements, "{{CenterName}}", branchName);

                // Fallback: if the template uses a fixed branch name (e.g. "فرع أسيوط"), replace it dynamically.
                // This makes the template branch-aware without requiring manual editing.
                foreach (var n in allBranchNames)
                {
                    if (string.IsNullOrWhiteSpace(n)) continue;
                    if (string.Equals(n, branchName, StringComparison.OrdinalIgnoreCase)) continue;
                    ReplaceText(textElements, n, branchName);
                }

                // Common legacy text in templates
                ReplaceText(textElements, "مركز البيان", branchName);
                
                // Try to infer course name from details or context if possible, otherwise it might be passed in details
                mainPart.Document!.Save();
            }

            // 3. Print (using ShellExecute)
            var p = new Process();
            p.StartInfo = new ProcessStartInfo
            {
                FileName = tempFile,
                UseShellExecute = true,  // Important for .NET Core to use default association
                Verb = "print" // Try print first
            };

            try 
            {
                p.Start();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Fallback: If "print" verb not supported (e.g. no default printer or Word issue), try "open"
                p.StartInfo.Verb = "open"; 
                p.Start();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Word Print Error");
            _dialogService.ShowError($"تم حفظ الإيصال ولكن فشل فتحه تلقائياً.\nمسار الملف: {Path.Combine(Path.GetTempPath(), $"Receipt_{student.Code}_....docx")}\n\nتفاصيل الخطأ: {ex.Message}");
        }
    }

    private void ReplaceText(IEnumerable<Text> textElements, string placeholder, string value)
    {
        // Simple replacement: finds exact placeholder in a single run. 
        // Note: In Word, placeholders often get split across runs. 
        // A robust solution usually involves getting all text, replacing, but preserving formatting is hard.
        // For this task, we assume the user types the placeholder in one go or we search loosely.
        
        foreach (var text in textElements)
        {
            if (text.Text.Contains(placeholder))
            {
                text.Text = text.Text.Replace(placeholder, value);
            }
        }
    }
}
