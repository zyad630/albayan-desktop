using System.Text.Json.Serialization;

namespace CenterManagmentSystem.Models;

public class AppSettings
{
    public string ServerName { get; set; } = @"100.93.203.29,1433";
    public string DatabaseName { get; set; } = "CenterDB";

    public string? DeviceId { get; set; }
    public string? CenterName { get; set; } = "مركز البيان للتدريب";
    
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AuthMode AuthenticationMode { get; set; } = AuthMode.SQL;
    
    public string? DbUsername { get; set; } // Will be stored encrypted in a real scenario or separate secure storage
    public string? DbPassword { get; set; } // Will be stored encrypted in a real scenario or separate secure storage
    
    public bool IsFirstRun { get; set; } = true;

    // Phase 2: Offline/Network settings
    public int AutoRefreshIntervalSeconds { get; set; } = 30;

    // WhatsApp Cloud API Settings (Legacy)
    public string? WhatsAppPhoneNumberId { get; set; }
    public string? WhatsAppAccessToken { get; set; } // Encrypted
    public string? WhatsAppBusinessAccountId { get; set; }

    // Evolution API Settings
    public string? EvolutionApiUrl { get; set; }
    public string? EvolutionApiKey { get; set; }
    public string? EvolutionInstanceName { get; set; } = "albayn";

    // Custom Middleware Settings (Preferred)
    public string? MiddlewareApiUrl { get; set; }
    public string? MiddlewareApiKey { get; set; }

    // WhatsApp Sender Per Branch (Mobile Numbers)
    public string? WhatsAppSenderSohag { get; set; } = "01055995861";
    public string? WhatsAppSenderAssiut { get; set; } = "01044226720";

    public bool EnableAutoBackup { get; set; } = false;
    public bool AutoBackupRunOnThisMachine { get; set; } = false;
    public int AutoBackupIntervalDays { get; set; } = 1;
    public int AutoBackupRetentionCount { get; set; } = 15;
    public string? AutoBackupDirectory { get; set; }

    // Student Document Storage (مجلد حفظ مستندات الطلاب)
    // إذا كان فارغاً يستخدم AppData\Roaming\AlBayanTrainingSystem\StudentDocuments (آمن ضد التحديثات)
    // يمكن تحديده كمجلد مشترك على الشبكة لمشاركة المستندات بين الأجهزة
    public string? DocumentStoragePath { get; set; }

    // Daily Treasury Report Settings (تقارير الخزنة التلقائية)
    public bool EnableDailyTreasuryReport { get; set; } = false;
    public string DailyReportTime { get; set; } = "19:00"; // الساعة 7 مساءً
    public string? DailyReportRecipientPhone { get; set; }
    public bool DailyReportRunOnThisMachine { get; set; } = false;

    // Velopack Auto-Update Settings
    public bool EnableAutoUpdate { get; set; } = true;
    public string UpdateUrl { get; set; } = "https://raw.githubusercontent.com/zyad/CenterManagmentSystem-Releases/main";
    public string? LastSkippedVersion { get; set; }

    // Backup Settings
    public string? DefaultBackupPath { get; set; } = @"C:\Users\zyad\Desktop\CenterDB_Final.bak";
}

public enum AuthMode
{
    Windows,
    SQL
}
