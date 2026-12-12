using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IConfigService
{
    AppSettings Settings { get; }
    string CenterName { get; }
    void Save();
    string GetConnectionString();
    bool ValidateConnection(out string errorMessage);
    Task<bool> ValidateConnectionAsync(int timeoutSeconds = 1);
    Task<DateTime?> GetServerDateTimeAsync();
}

public class ConfigService : IConfigService
{
    private readonly string _configPath;
    private AppSettings _settings;
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes("CenterSystem_Entropy_2025"); // Additional entropy for DPAPI

    public AppSettings Settings => _settings;
     public string CenterName => _settings.CenterName ?? "مركز البيان للتدريب";

    public ConfigService()
    {
        var folder = Environment.SpecialFolder.LocalApplicationData;
        var path = Environment.GetFolderPath(folder);
        _configPath = Path.Combine(path, "appsettings.json");
        _settings = Load();
    }

    private AppSettings Load()
    {
        if (!File.Exists(_configPath))
        {
            // Default to CenterDB
            return new AppSettings { DatabaseName = "CenterDB" };
        }

        try
        {
            var json = File.ReadAllText(_configPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            
            // Decrypt sensitive data if present
            if (settings.AuthenticationMode == AuthMode.SQL)
            {
                settings.DbPassword = Unprotect(settings.DbPassword);
            }

            settings.WhatsAppAccessToken = Unprotect(settings.WhatsAppAccessToken);
            settings.EvolutionApiKey = Unprotect(settings.EvolutionApiKey);

            if (string.IsNullOrWhiteSpace(settings.EvolutionInstanceName))
            {
                settings.EvolutionInstanceName = "albayn";
            }

            return settings;
        }
        catch
        {
            // If config is corrupted, return default
            return new AppSettings { DatabaseName = "CenterDB" };
        }
    }

    public void Save()
    {
        try
        {
            // Create a copy to encrypt sensitive data before saving
            var settingsToSave = new AppSettings
            {
                ServerName = _settings.ServerName,
                DatabaseName = _settings.DatabaseName,

                DeviceId = _settings.DeviceId,
                CenterName = _settings.CenterName,
                AuthenticationMode = _settings.AuthenticationMode,
                DbUsername = _settings.DbUsername,
                IsFirstRun = _settings.IsFirstRun,
                AutoRefreshIntervalSeconds = _settings.AutoRefreshIntervalSeconds,
                DbPassword = _settings.AuthenticationMode == AuthMode.SQL ? Protect(_settings.DbPassword) : null,
                
                WhatsAppPhoneNumberId = _settings.WhatsAppPhoneNumberId,
                WhatsAppBusinessAccountId = _settings.WhatsAppBusinessAccountId,
                WhatsAppAccessToken = Protect(_settings.WhatsAppAccessToken),
                
                EvolutionApiUrl = _settings.EvolutionApiUrl,
                EvolutionApiKey = Protect(_settings.EvolutionApiKey),
                EvolutionInstanceName = _settings.EvolutionInstanceName,

                MiddlewareApiUrl = _settings.MiddlewareApiUrl,
                MiddlewareApiKey = _settings.MiddlewareApiKey,

                WhatsAppSenderSohag = _settings.WhatsAppSenderSohag,
                WhatsAppSenderAssiut = _settings.WhatsAppSenderAssiut,

                EnableAutoBackup = _settings.EnableAutoBackup,
                AutoBackupRunOnThisMachine = _settings.AutoBackupRunOnThisMachine,
                AutoBackupIntervalDays = _settings.AutoBackupIntervalDays,
                AutoBackupRetentionCount = _settings.AutoBackupRetentionCount,
                AutoBackupDirectory = _settings.AutoBackupDirectory,
                DocumentStoragePath = _settings.DocumentStoragePath,

                // Daily Treasury Report
                EnableDailyTreasuryReport = _settings.EnableDailyTreasuryReport,
                DailyReportTime = _settings.DailyReportTime,
                DailyReportRecipientPhone = _settings.DailyReportRecipientPhone,
                DailyReportRunOnThisMachine = _settings.DailyReportRunOnThisMachine,

                // Velopack Auto-Update Settings
                EnableAutoUpdate = _settings.EnableAutoUpdate,
                UpdateUrl = _settings.UpdateUrl,
                LastSkippedVersion = _settings.LastSkippedVersion
            };

            var json = JsonSerializer.Serialize(settingsToSave, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configPath, json);
        }
        catch (Exception ex)
        {
            // Log or handle save error
            System.Diagnostics.Debug.WriteLine($"Error saving config: {ex.Message}");
        }
    }

    public string GetConnectionString()
    {
        var activeSettings = _settings;

        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder();
        builder.DataSource = activeSettings.ServerName;
        builder.InitialCatalog = activeSettings.DatabaseName;
        
        // SECURITY UPGRADE: Enforce encryption and allow trust ONLY if specifically needed or in express mode
        builder.Encrypt = true; 
        builder.TrustServerCertificate = true; // Still true for local SQL Express, but with encryption enabled
        
        // FAST FAILOVER: Detect network disconnects quickly to switch to offline mode
        // Old values (15s timeout, 3 retries, 5s interval) caused 45+ second freezes
        // CRITICAL RECOVERY: Ultra-fast failover for unstable networks.
        // 2s timeout with 0 retries ensures the app switches to offline mode 
        // INSTANTLY instead of hanging for 10-30 seconds.
        builder.ConnectTimeout = 2;
        builder.ConnectRetryCount = 0;
        builder.ConnectRetryInterval = 1;
        builder.MultiSubnetFailover = false;

        if (activeSettings.AuthenticationMode == AuthMode.Windows)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.IntegratedSecurity = false;
            builder.UserID = activeSettings.DbUsername ?? string.Empty;
            builder.Password = activeSettings.DbPassword ?? string.Empty;
        }

        return builder.ConnectionString;
    }

    public bool ValidateConnection(out string errorMessage)
    {
        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(GetConnectionString());
            builder.ConnectTimeout = 1; // Very short timeout for fast offline detection
            builder.ConnectRetryCount = 0; // Disable retries for fast connection validation

            using var conn = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
            conn.Open();
            errorMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public async Task<bool> ValidateConnectionAsync(int timeoutSeconds = 1)
    {
        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(GetConnectionString());
            builder.ConnectTimeout = timeoutSeconds;
            builder.ConnectRetryCount = 0; // Disable retries for fast connection validation

            using var conn = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
            await conn.OpenAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<DateTime?> GetServerDateTimeAsync()
    {
        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(GetConnectionString());
            builder.ConnectTimeout = 3;
            builder.ConnectRetryCount = 0;

            using var conn = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT GETUTCDATE();";
            var result = await cmd.ExecuteScalarAsync();
            if (result is DateTime serverTime)
            {
                return DateTime.SpecifyKind(serverTime, DateTimeKind.Utc);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    // DPAPI Protection wrappers
    private string? Protect(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        try
        {
            var encryptedData = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(data),
                _entropy,
                DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encryptedData);
        }
        catch
        {
            return null;
        }
    }

    private string? Unprotect(string? encryptedData)
    {
        if (string.IsNullOrEmpty(encryptedData)) return null;
        try
        {
            var decryptedData = ProtectedData.Unprotect(
                Convert.FromBase64String(encryptedData),
                _entropy,
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decryptedData);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to decrypt sensitive config data. This usually happens if the appsettings.json was copied from another machine or user account.");
            return null;
        }
    }
}
