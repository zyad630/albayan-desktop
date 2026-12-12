using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;

namespace CenterManagmentSystem.Services;

public class StudentImportModel
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? ParentPhone { get; set; }
    public string? Code { get; set; }
    public string? NationalId { get; set; }
    public string? Notes { get; set; }
    public decimal? TotalAgreedPrice { get; set; }
    public decimal? TotalPaidAmount { get; set; }
    public decimal? RemainingAmount { get; set; }
    public decimal? DownPaymentAmount { get; set; }
    public List<decimal> InstallmentAmounts { get; set; } = new();
    public DateTime? RegistrationDate { get; set; }
    public bool IsValid => !string.IsNullOrWhiteSpace(Name);
}

public interface IImportService
{
    Task<List<StudentImportModel>> ParseStudentsFromExcelAsync(string filePath);
}

public class ImportService : IImportService
{
    public async Task<List<StudentImportModel>> ParseStudentsFromExcelAsync(string filePath)
    {
        return await Task.Run(() => 
        {
            var list = new List<StudentImportModel>();

            using var workbook = new XLWorkbook(filePath);
            var worksheet = workbook.Worksheet(1);
            var range = worksheet.RangeUsed();
            if (range == null) return list;

            var rows = range.RowsUsed().ToList();
            if (rows.Count < 2) return list; // Need at least header + 1 data row

            var headerRow = rows[0];
            var dataRows = rows.Skip(1);

            // Smart Mapping Logic
            Dictionary<string, int> columnMap = new();
            int maxCol = headerRow.LastCellUsed().Address.ColumnNumber;

            for (int i = 1; i <= maxCol; i++)
            {
                var headerText = headerRow.Cell(i).GetValue<string>().Trim().ToLower();
                if (string.IsNullOrEmpty(headerText)) continue;

                // Match keywords
                if (IsMatch(headerText, "الاسم", "name", "الأسم")) columnMap["Name"] = i;
                else if (IsMatch(headerText, "تلفون", "تليفون", "موبايل", "هاتف", "phone", "mobile", "رقم")) 
                {
                    // Avoid matching parent phone as primary phone
                    if (!headerText.Contains("ولي") && !headerText.Contains("امر") && !headerText.Contains("الأب") && !headerText.Contains("الاب"))
                        columnMap["Phone"] = i;
                }
                else if (IsMatch(headerText, "قومي", "قومى", "بطاقة", "بطاقه", "national", "id")) columnMap["NationalId"] = i;
                else if (IsMatch(headerText, "ولي", "ولى", "الأب", "الاب", "parent", "father")) columnMap["ParentPhone"] = i;
                else if (IsMatch(headerText, "كود", "كود الطالب", "رقم الطالب", "code")) columnMap["Code"] = i;
                else if (IsMatch(headerText, "تاريخ", "تقدديدم", "دفع", "date", "تسجيل")) columnMap["Date"] = i;
                else if (IsMatch(headerText, "ملاحظات", "notes", "بيان")) columnMap["Notes"] = i;
                else if (IsMatch(headerText, "عنوان", "address")) columnMap["Address"] = i;
                else if (IsMatch(headerText, "اجمالي", "إجمالي", "سعر", "price", "total")) columnMap["Total"] = i;
                else if (IsMatch(headerText, "مسدد", "مدفوع", "paid")) columnMap["Paid"] = i;
                else if (IsMatch(headerText, "متبقى", "متبقي", "باقي", "remaining", "rest")) columnMap["Remaining"] = i;
                else if (IsMatch(headerText, "مقدم", "المقدم", "down")) columnMap["DownPayment"] = i;
                else if (IsMatch(headerText, "دفعة", "دفعه", "قسط", "installment"))
                {
                    // Track multiple installment columns
                    columnMap[$"Inst_{i}"] = i;
                }
            }

            foreach (var row in dataRows)
            {
                var model = new StudentImportModel();

                if (columnMap.TryGetValue("Name", out int nameIdx)) model.Name = row.Cell(nameIdx).GetValue<string>().Trim();
                if (columnMap.TryGetValue("Phone", out int phoneIdx)) model.Phone = row.Cell(phoneIdx).GetValue<string>().Trim();
                if (columnMap.TryGetValue("NationalId", out int niIdx)) model.NationalId = row.Cell(niIdx).GetValue<string>().Trim();
                if (columnMap.TryGetValue("ParentPhone", out int ppIdx)) model.ParentPhone = row.Cell(ppIdx).GetValue<string>().Trim();
                if (columnMap.TryGetValue("Code", out int codeIdx)) model.Code = row.Cell(codeIdx).GetValue<string>().Trim();
                
                if (columnMap.TryGetValue("Total", out int totalIdx))
                {
                    if (row.Cell(totalIdx).TryGetValue(out decimal t)) model.TotalAgreedPrice = t;
                }
                if (columnMap.TryGetValue("Paid", out int paidIdx))
                {
                    if (row.Cell(paidIdx).TryGetValue(out decimal p)) model.TotalPaidAmount = p;
                }

                if (columnMap.TryGetValue("Remaining", out int remIdx))
                {
                    if (row.Cell(remIdx).TryGetValue(out decimal r) && r > 0) model.RemainingAmount = r;
                }

                if (columnMap.TryGetValue("DownPayment", out int dpIdx))
                {
                    if (row.Cell(dpIdx).TryGetValue(out decimal dp) && dp > 0) model.DownPaymentAmount = dp;
                }

                // Collect installments
                foreach (var kvp in columnMap
                             .Where(k => k.Key.StartsWith("Inst_"))
                             .OrderBy(k => k.Value))
                {
                    if (row.Cell(kvp.Value).TryGetValue(out decimal instAmt) && instAmt > 0)
                        model.InstallmentAmounts.Add(instAmt);
                }

                if (columnMap.TryGetValue("Date", out int dateIdx))
                {
                    if (row.Cell(dateIdx).TryGetValue(out DateTime dt)) model.RegistrationDate = dt;
                }

                StringBuilder notesBuilder = new();
                if (columnMap.TryGetValue("Notes", out int notesIdx)) notesBuilder.Append(row.Cell(notesIdx).GetValue<string>().Trim());
                if (columnMap.TryGetValue("Address", out int addrIdx)) 
                {
                    var addr = row.Cell(addrIdx).GetValue<string>().Trim();
                    if (!string.IsNullOrEmpty(addr))
                    {
                        if (notesBuilder.Length > 0) notesBuilder.Append(" | ");
                        notesBuilder.Append("العنوان: " + addr);
                    }
                }
                model.Notes = notesBuilder.ToString();

                if (model.IsValid)
                {
                    list.Add(model);
                }
            }

            return list;
        });
    }

    private bool IsMatch(string text, params string[] keywords)
    {
        return keywords.Any(k => text.Contains(k.ToLower()));
    }
}
