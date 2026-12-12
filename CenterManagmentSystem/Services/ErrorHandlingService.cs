using System;
using System.Linq;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

namespace CenterManagmentSystem.Services;

public interface IErrorHandlingService
{
    void HandleDatabaseError(Exception ex, string context);
    void HandleNetworkError(Exception ex);
    void HandleConcurrencyError(DbUpdateConcurrencyException ex, string entityName);
    bool ShouldRetry(Exception ex);
}

public class ErrorHandlingService : IErrorHandlingService
{
    private readonly IConfigService? _configService;
    private readonly IGlobalState? _globalState;

    public ErrorHandlingService(IConfigService? configService = null, IGlobalState? globalState = null)
    {
        _configService = configService;
        _globalState = globalState;
    }

    public void HandleDatabaseError(Exception ex, string context)
    {
        if (ex is OperationCanceledException)
        {
            return;
        }

        // Check if this is a network/connection error (offline scenario)
        if (IsNetworkConnectionError(ex))
        {
            HandleNetworkError(ex);
            return;
        }

        string message = $"خطأ في قاعدة البيانات ({context}):\n{ex.Message}";
        
        if (ex is SqlException sqlEx)
        {
            if (sqlEx.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase) ||
                sqlEx.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase) ||
                sqlEx.Message.Contains("A severe error occurred on the current command", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            message += $"\n\nكود الخطأ: {sqlEx.Number}";
            
            // Common SQL Server error codes
            switch (sqlEx.Number)
            {
                case -1: // Connection timeout
                    message += "\n\nالسبب: انتهت مهلة الاتصال. تحقق من:\n- السيرفر يعمل\n- الشبكة متصلة\n- Firewall يسمح بالاتصال";
                    break;
                case 2: // Connection failure
                    message += "\n\nالسبب: فشل الاتصال بالسيرفر. تحقق من:\n- اسم السيرفر/IP صحيح\n- SQL Server Express يعمل\n- Port 1433 مفتوح";
                    break;
                case 18456: // Login failed
                    message += "\n\nالسبب: فشل تسجيل الدخول. تحقق من:\n- اسم المستخدم وكلمة المرور صحيحة\n- الصلاحيات كافية";
                    break;
            }
        }

        MessageBox.Show(message, "خطأ في قاعدة البيانات", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private bool IsNetworkConnectionError(Exception ex)
    {
        if (ex is SqlException sqlEx)
        {
            // Error codes indicating network/connection issues
            int[] networkErrorCodes = { -1, 2, 53, 121, 233, 10053, 10054, 10060, 11001 };
            if (networkErrorCodes.Contains(sqlEx.Number))
                return true;
        }

        // Check inner exceptions too (EF Core wraps SQL exceptions)
        var inner = ex.InnerException;
        while (inner != null)
        {
            if (inner is SqlException innerSql)
            {
                int[] networkErrorCodes = { -1, 2, 53, 121, 233, 10053, 10054, 10060, 11001 };
                if (networkErrorCodes.Contains(innerSql.Number)) return true;
            }
            inner = inner.InnerException;
        }

        // Check error message for network-related keywords
        string message = ex.Message.ToLower();
        return message.Contains("network") ||
               message.Contains("network-related") ||
               message.Contains("server was not found") ||
               message.Contains("server not found") ||
               message.Contains("not accessible") ||
               message.Contains("named pipes provider") ||
               message.Contains("error 40") ||
               message.Contains("network path was not found") ||
               message.Contains("journal mode");
    }

    public void HandleNetworkError(Exception ex)
    {
        // IMPORTANT: Do NOT show a blocking MessageBox here.
        // A blocking dialog from a background thread causes the app to appear frozen.
        // The UI banner (top of MainWindow) already reacts to IsConnected=false via binding.
        Serilog.Log.Warning(ex, "Network/connection error detected. Switching to offline mode.");

        if (_globalState != null && _globalState.IsConnected)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.InvokeAsync(() => _globalState.IsConnected = false);
            }
            else
            {
                _globalState.IsConnected = false;
            }
        }
    }

    public void HandleConcurrencyError(DbUpdateConcurrencyException ex, string entityName)
    {
        string message = $"تم تعديل {entityName} من مستخدم آخر.\n\n" +
                        "يرجى تحديث البيانات والمحاولة مرة أخرى.";

        MessageBox.Show(message, "تعارض في التحديث", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public bool ShouldRetry(Exception ex)
    {
        // Retry for transient errors
        if (ex is SqlException sqlEx)
        {
            // Transient error numbers that can be retried
            int[] transientErrors = { -1, 2, 53, 121, 233, 10053, 10054, 10060, 40197, 40501, 40613 };
            return transientErrors.Contains(sqlEx.Number);
        }

        // Network errors
        if (ex.Message.Contains("network", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}

