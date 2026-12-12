using System.IO;
using System.Text;
using Microsoft.Win32;
using ClosedXML.Excel;
using System.Data;
using System.ComponentModel;
using System.Reflection;
using System.Linq;

namespace CenterManagmentSystem.Services;

public interface IExportService
{
    Task<(bool Success, string Message)> ExportToExcelAsync<T>(IEnumerable<T> data, string fileNamePrefix, string title);
}

public class ExportService : IExportService
{
    public async Task<(bool Success, string Message)> ExportToExcelAsync<T>(IEnumerable<T> data, string fileNamePrefix, string title)
    {
        if (data == null) return (false, "لا توجد بيانات للتصدير.");

        // Yield to silence CS1998 and allow UI thread to breathe, though SaveFileDialog blocks anyway.
        await Task.Yield();
        
        try
        {
            var saveFileDialog = new SaveFileDialog
            {
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                FileName = $"{fileNamePrefix}_{DateTime.Now:yyyyMMdd}.xlsx",
                Title = "تصدير إلى إكسيل"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Report");
                    
                    // Smart Property Discovery: If T is object, try to get actual type from first item
                    var typeToInspect = typeof(T);
                    if (typeToInspect == typeof(object))
                    {
                        var firstItem = data.FirstOrDefault();
                        if (firstItem != null) typeToInspect = firstItem.GetType();
                    }

                    var properties = typeToInspect.GetProperties()
                        .Where(p => p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false)
                        .ToArray();

                    // Add Title
                    var titleRange = worksheet.Range(1, 1, 1, Math.Max(1, properties.Length));
                    titleRange.Merge();
                    titleRange.Value = title;
                    titleRange.Style.Font.Bold = true;
                    titleRange.Style.Font.FontSize = 18;
                    titleRange.Style.Font.FontColor = XLColor.White;
                    titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    titleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78"); // Dark Blue
                    
                    // Add Headers
                    for (int i = 0; i < properties.Length; i++)
                    {
                        var cell = worksheet.Cell(2, i + 1);
                        var prop = properties[i];
                        
                        // Check for DisplayName
                        var displayNameAttribute = prop.GetCustomAttributes(typeof(DisplayNameAttribute), true).FirstOrDefault() as DisplayNameAttribute;
                        cell.Value = displayNameAttribute != null ? displayNameAttribute.DisplayName : prop.Name;
                    }

                    // Add Data
                    int row = 3;
                    foreach (var item in data)
                    {
                        if (item == null) continue;
                        var currentItemType = item.GetType();

                        for (int i = 0; i < properties.Length; i++)
                        {
                            var prop = properties[i];
                            object? val = null;

                            // If we identified properties from one type but are processing an object/dynamic list,
                            // we must get the property from the current item's actual type to avoid "Target type mismatch"
                            if (typeToInspect != currentItemType && typeToInspect == typeof(object))
                            {
                                val = currentItemType.GetProperty(prop.Name)?.GetValue(item);
                            }
                            else
                            {
                                try { val = prop.GetValue(item); }
                                catch { val = currentItemType.GetProperty(prop.Name)?.GetValue(item); }
                            }

                            var cell = worksheet.Cell(row, i + 1);
                            
                            // Type Handling for better Excel Sorting
                            if (val != null && (val is int || val is long || val is short))
                            {
                                cell.Value = Convert.ToDouble(val);
                                cell.Style.NumberFormat.Format = "0";
                            }
                            else if (val != null && (val is decimal || val is double || val is float))
                            {
                                cell.Value = Convert.ToDouble(val);
                                cell.Style.NumberFormat.Format = "#,##0.00"; 
                            }
                            else if (val is DateTime dt)
                            {
                                cell.Value = dt;
                                // Check if it has time component
                                if (dt.TimeOfDay.TotalSeconds == 0)
                                    cell.Style.NumberFormat.Format = "yyyy-MM-dd";
                                else
                                    cell.Style.NumberFormat.Format = "yyyy-MM-dd h:mm AM/PM";
                            }
                            else
                            {
                                cell.Value = val?.ToString() ?? "";
                            }

                            // Center align everything except possibly long notes
                            if (properties[i].Name != "Note" && properties[i].Name != "Details")
                            {
                                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                            }
                        }
                        row++;
                    }

                    // Create Table
                    var dataRange = worksheet.Range(2, 1, row - 1, properties.Length);
                    var table = dataRange.CreateTable();
                    table.Theme = XLTableTheme.TableStyleMedium9; // Blue Medium Theme
                    table.ShowAutoFilter = true;

                    // Header Specific Adjustments after Table creation implies existing style might be overridden, 
                    // but Table themes usually look good.
                    // Let's force header font logic again if needed, or trust the theme.
                    // Theme Medium9 usually has Blue header with White text.

                    // Custom Status Coloring (Applied on top of theme)
                    var statusColIndex = -1;
                    for (int i = 0; i < properties.Length; i++)
                    {
                        if (properties[i].Name == "Status" || properties[i].Name.Contains("الحالة"))
                        {
                            statusColIndex = i + 1;
                            break;
                        }
                    }

                    if (statusColIndex != -1)
                    {
                        for (int r = 3; r < row; r++)
                        {
                             var cell = worksheet.Cell(r, statusColIndex);
                             var status = cell.GetString();
                             if (status.Contains("مدفوع") || status.Contains("مكتمل"))
                             {
                                 cell.Style.Font.FontColor = XLColor.Green;
                                 cell.Style.Font.Bold = true;
                             }
                             else if (status.Contains("متأخر") || status.Contains("مستحق") || status.Contains("غير"))
                             {
                                 cell.Style.Font.FontColor = XLColor.Red;
                                 cell.Style.Font.Bold = true;
                             }
                        }
                    }

                    // Auto Fit
                    worksheet.Columns().AdjustToContents();

                    // Sheet Settings - Enforce RTL View
                    worksheet.RightToLeft = true;
                    // worksheet.SheetView.RightToLeft is not available in IXLSheetView in this version
                    // ReadingOrder enum also not found, skipping as RightToLeft should suffice.
                    worksheet.SheetView.ZoomScale = 110;

                    // Add Signature Lines if it's a "DailyReport"
                    if (fileNamePrefix.Contains("DailyReport"))
                    {
                        var lastRow = row + 2; // Reduced gap slightly
                        
                        var accountantCell = worksheet.Cell(lastRow, 1);
                        accountantCell.Value = "المحاسب:";
                        accountantCell.Style.Font.Bold = true;
                        
                        var reviewerCell = worksheet.Cell(lastRow, 3);
                        reviewerCell.Value = "المراجع:";
                        reviewerCell.Style.Font.Bold = true;
                        
                        var receiverCell = worksheet.Cell(lastRow, 5);
                        receiverCell.Value = "المستلم:";
                        receiverCell.Style.Font.Bold = true;
                        
                        // Add underlining dots
                         worksheet.Cell(lastRow + 2, 1).Value = "............................";
                         worksheet.Cell(lastRow + 2, 3).Value = "............................";
                         worksheet.Cell(lastRow + 2, 5).Value = "............................";
                    }

                    // Save logic
                    workbook.SaveAs(saveFileDialog.FileName);
                }

                return (true, "تم التصدير بنجاح!");
            }
            return (false, "تم إلغاء التصدير.");
        }
        catch (Exception ex)
        {
            return (false, $"فشل التصدير: {ex.Message}");
        }
    }
}
