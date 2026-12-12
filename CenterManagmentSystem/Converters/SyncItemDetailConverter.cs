using System;
using System.Globalization;
using System.Text.Json;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters;

/// <summary>
/// يحول عناصر طابور المزامنة إلى وصف عربي تفصيلي ومفهوم للمستخدم
/// </summary>
public class SyncItemDetailConverter : IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not SyncQueueItem item)
        {
            return "لا توجد تفاصيل";
        }

        if (string.IsNullOrEmpty(item.PayloadJson))
        {
            return $"{item.ActionType} {item.EntityType}";
        }

        try
        {
            using var doc = JsonDocument.Parse(item.PayloadJson);
            var root = doc.RootElement;

            return item.EntityType switch
            {
                "Student" => item.ActionType switch
                {
                    "Create" => $"إضافة الطالب: {GetPropString(root, "Name")} (كود: {GetPropString(root, "Code")})",
                    "Update" => $"تعديل بيانات الطالب: {GetPropString(root, "Name")} (كود: {GetPropString(root, "Code")})",
                    "Delete" => $"حذف الطالب: {GetPropString(root, "Name")} (كود: {GetPropString(root, "Code")})",
                    _ => $"{item.ActionType} طالب"
                },
                "Enrollment" => item.ActionType switch
                {
                    "Create" => $"تسجيل اشتراك جديد - إجمالي: {GetPropDecimal(root, "TotalAgreedPrice")} ج.م",
                    "Update" => $"تعديل خطة أقساط الاشتراك - إجمالي: {GetPropDecimal(root, "TotalAgreedPrice")} ج.م",
                    "Delete" => $"حذف الاشتراك",
                    _ => $"{item.ActionType} اشتراك"
                },
                "Payment" => item.ActionType switch
                {
                    "Create" => $"دفع قسط بقيمة {GetPropDecimal(root, "Amount")} ج.م (إيصال: {GetPropString(root, "ReceiptNumber")})",
                    "Update" => GetPropBool(root, "IsVoided") 
                        ? $"إلغاء دفعة بقيمة {GetPropDecimal(root, "Amount")} ج.م (إيصال: {GetPropString(root, "ReceiptNumber")})"
                        : $"تعديل دفعة بقيمة {GetPropDecimal(root, "Amount")} ج.م (إيصال: {GetPropString(root, "ReceiptNumber")})",
                    "Delete" => $"حذف دفعة بقيمة {GetPropDecimal(root, "Amount")} ج.م",
                    _ => $"{item.ActionType} دفعة"
                },
                "Expense" => item.ActionType switch
                {
                    "Create" => GetPropBool(root, "IsIncome")
                        ? $"إضافة إيراد: {GetPropString(root, "Title")} بقيمة {GetPropDecimal(root, "Amount")} ج.م"
                        : $"إضافة مصروف: {GetPropString(root, "Title")} بقيمة {GetPropDecimal(root, "Amount")} ج.م",
                    "Update" => GetPropBool(root, "IsVoided")
                        ? $"إلغاء مصروف/إيراد: {GetPropString(root, "Title")} بقيمة {GetPropDecimal(root, "Amount")} ج.م"
                        : $"تعديل مصروف/إيراد: {GetPropString(root, "Title")} بقيمة {GetPropDecimal(root, "Amount")} ج.م",
                    _ => $"{item.ActionType} مصروف/إيراد"
                },
                _ => $"{item.ActionType} {item.EntityType}"
            };
        }
        catch
        {
            return $"عملية {item.ActionType} على {item.EntityType}";
        }
    }

    private static string GetPropString(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var prop) || element.TryGetProperty(JsonNamingPolicy.CamelCase.ConvertName(name), out prop))
        {
            return prop.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static decimal GetPropDecimal(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var prop) || element.TryGetProperty(JsonNamingPolicy.CamelCase.ConvertName(name), out prop))
        {
            if (prop.ValueKind == JsonValueKind.Number)
                return prop.GetDecimal();
            if (prop.ValueKind == JsonValueKind.String && decimal.TryParse(prop.GetString(), out var val))
                return val;
        }
        return 0m;
    }

    private static bool GetPropBool(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var prop) || element.TryGetProperty(JsonNamingPolicy.CamelCase.ConvertName(name), out prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }
        return false;
    }

    public object ConvertBack(object value, System.Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
