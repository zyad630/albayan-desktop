using Microsoft.EntityFrameworkCore;
using System.Windows;

namespace CenterManagmentSystem.Services;

public interface IConcurrencyService
{
    bool HandleConcurrencyException(DbUpdateConcurrencyException ex, string entityName);
    Task<bool> RefreshEntityAsync<T>(DbContext context, T entity) where T : class;
}

public class ConcurrencyService : IConcurrencyService
{
    public bool HandleConcurrencyException(DbUpdateConcurrencyException ex, string entityName)
    {
        var result = MessageBox.Show(
            $"تم تعديل {entityName} من مستخدم آخر.\n\n" +
            "هل تريد تحديث البيانات من السيرفر؟\n" +
            "(نعم = تحديث من السيرفر، لا = إلغاء التعديل)",
            "تعارض في التحديث",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        return result == MessageBoxResult.Yes;
    }

    public async Task<bool> RefreshEntityAsync<T>(DbContext context, T entity) where T : class
    {
        try
        {
            var entry = context.Entry(entity);
            await entry.ReloadAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

