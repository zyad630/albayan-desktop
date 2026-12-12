using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace CenterManagmentSystem.Services;

public interface IDailyReportSchedulerService
{
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync();

    /// <summary>
    /// إرسال التقارير فوراً (يدوي) — بدون انتظار الوقت المحدد
    /// </summary>
    Task<(int Sent, int Failed, string Summary)> SendNowAsync(string? overridePhone = null);
}

public sealed class DailyReportSchedulerService : IDailyReportSchedulerService
{
    private readonly IConfigService _config;
    private readonly ITreasuryReportService _reportService;
    private readonly IWhatsAppService _whatsApp;
    private readonly IActivityLogService _activityLog;

    private CancellationTokenSource? _cts;
    private Task? _runner;

    // Retry settings
    private const int MaxRetries = 3;
    private static readonly int[] RetryDelaysMs = { 3000, 8000, 15000 }; // 3s, 8s, 15s

    // Stamp file to prevent duplicate sends
    private static readonly string StampFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ".daily_report_last_sent.txt");

    // Fallback directory for failed reports
    private static readonly string FallbackReportDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlBayanTrainingSystem", "DailyReports");

    public DailyReportSchedulerService(
        IConfigService config,
        ITreasuryReportService reportService,
        IWhatsAppService whatsApp,
        IActivityLogService activityLog)
    {
        _config = config;
        _reportService = reportService;
        _whatsApp = whatsApp;
        _activityLog = activityLog;
    }

    #region Scheduled (Automatic)

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        var settings = _config.Settings;

        if (!settings.EnableDailyTreasuryReport)
        {
            Log.Information("DailyReport: disabled in settings");
            return Task.CompletedTask;
        }

        if (!settings.DailyReportRunOnThisMachine)
        {
            Log.Information("DailyReport: not enabled for this machine");
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(settings.DailyReportRecipientPhone))
        {
            Log.Warning("DailyReport: no recipient phone number configured");
            return Task.CompletedTask;
        }

        if (_runner != null)
            return Task.CompletedTask;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runner = Task.Run(() => RunAsync(_cts.Token), _cts.Token);

        Log.Information("DailyReport: scheduler started. Report time: {Time}, Recipient: {Phone}",
            settings.DailyReportTime, settings.DailyReportRecipientPhone);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        try
        {
            if (_cts == null || _runner == null)
                return;

            _cts.Cancel();
            await _runner.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error(ex, "DailyReport: failed to stop scheduler");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _runner = null;
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        // Delay startup to let app initialize fully
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }

        Log.Information("DailyReport: monitoring loop active");

        while (!token.IsCancellationRequested)
        {
            try
            {
                await CheckAndSendIfDueAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Log.Error(ex, "DailyReport: unexpected error in cycle");
            }

            // Check every 60 seconds
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task CheckAndSendIfDueAsync(CancellationToken token)
    {
        var settings = _config.Settings;

        if (!settings.EnableDailyTreasuryReport || !settings.DailyReportRunOnThisMachine)
            return;

        if (string.IsNullOrWhiteSpace(settings.DailyReportRecipientPhone))
            return;

        // Parse configured time (e.g., "19:00")
        if (!TimeSpan.TryParse(settings.DailyReportTime, out var targetTime))
        {
            targetTime = new TimeSpan(19, 0, 0); // Default 7 PM
        }

        var now = DateTime.Now;
        var currentTime = now.TimeOfDay;

        // Check if we are past the target time today
        if (currentTime < targetTime)
            return;

        // Check stamp file to prevent duplicate sends today
        var today = now.Date;
        if (TryReadLastSentDate(out var lastSent) && lastSent.Date == today)
            return;

        Log.Information("DailyReport: Time reached ({Time}). Sending reports...", now.ToString("HH:mm"));

        var phone = settings.DailyReportRecipientPhone!.Trim();
        await SendReportsAsync(phone, today, token);
    }

    #endregion

    #region Manual Send (SendNowAsync)

    /// <summary>
    /// إرسال التقارير فوراً — للاستخدام اليدوي أو للتجربة
    /// </summary>
    public async Task<(int Sent, int Failed, string Summary)> SendNowAsync(string? overridePhone = null)
    {
        var phone = overridePhone?.Trim() 
                    ?? _config.Settings.DailyReportRecipientPhone?.Trim() 
                    ?? string.Empty;

        if (string.IsNullOrWhiteSpace(phone))
            return (0, 0, "لم يتم تحديد رقم المستلم");

        var today = DateTime.Today;
        return await SendReportsAsync(phone, today, CancellationToken.None);
    }

    #endregion

    #region Core Send Logic (with Retry + Fallback)

    private async Task<(int Sent, int Failed, string Summary)> SendReportsAsync(
        string phone, DateTime date, CancellationToken token)
    {
        // Generate reports for all branches
        var reports = await _reportService.GenerateAllBranchesReportAsync(date, token);

        if (reports.Count == 0)
        {
            Log.Warning("DailyReport: No branches found, skipping");
            return (0, 0, "لا توجد فروع في قاعدة البيانات");
        }

        int successCount = 0;
        int failCount = 0;
        var failedBranches = new List<string>();

        // Ensure fallback directory exists
        Directory.CreateDirectory(FallbackReportDir);

        foreach (var report in reports)
        {
            if (token.IsCancellationRequested) break;

            // Generate detailed Excel file
            string? excelPath = null;
            try
            {
                excelPath = await _reportService.GenerateDetailedExcelReportAsync(report.BranchId, date, FallbackReportDir, token);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "DailyReport: Failed to generate Excel report for branch {Branch}", report.BranchName);
            }

            var message = _reportService.FormatBranchWhatsAppMessage(report, date);

            // === ALWAYS save report locally as backup ===
            SaveReportLocally(report.BranchName, date, message);

            // === Try sending via WhatsApp with retries ===
            bool sent = await SendBranchReportWithRetryAsync(phone, message, excelPath, report.BranchName, token);

            if (sent)
            {
                successCount++;
                Log.Information("DailyReport: ✅ Sent report for {Branch} to {Phone}",
                    report.BranchName, phone);

                try
                {
                    await _activityLog.LogActionAsync(
                        "تقرير خزنة تلقائي",
                        "DailyReport",
                        report.BranchName,
                        $"تم إرسال تقرير خزنة فرع {report.BranchName} — صافي: {report.NetBalance:N0} ج.م — إلى {phone}");
                }
                catch { /* Don't fail the send for logging issues */ }
            }
            else
            {
                failCount++;
                failedBranches.Add(report.BranchName);
                Log.Warning("DailyReport: ❌ All retries failed for {Branch}", report.BranchName);
            }

            // Delay between branch reports (3-5 seconds) to avoid spam/ban
            if (reports.IndexOf(report) < reports.Count - 1)
            {
                var random = new Random();
                try
                {
                    await Task.Delay(random.Next(3000, 5000), token);
                }
                catch (OperationCanceledException) { break; }
            }
        }

        // Mark today as sent if at least one succeeded
        if (successCount > 0)
        {
            TryWriteLastSentDate(DateTime.Now);
        }

        // Build summary
        string summary;
        if (failCount == 0)
        {
            summary = $"✅ تم إرسال تقارير كل الفروع بنجاح ({successCount} فرع)";
        }
        else if (successCount == 0)
        {
            summary = $"❌ فشل إرسال كل التقارير ({failCount} فرع). التقارير محفوظة محلياً في:\n{FallbackReportDir}";
        }
        else
        {
            summary = $"⚠️ تم إرسال {successCount} فرع، فشل {failCount} فرع ({string.Join(", ", failedBranches)}). الفروع الفاشلة محفوظة محلياً.";
        }

        Log.Information("DailyReport: {Summary}", summary);
        return (successCount, failCount, summary);
    }

    /// <summary>
    /// إرسال تقرير فرع واحد (نص + ملف إكسيل) مع إعادة المحاولة
    /// </summary>
    private async Task<bool> SendBranchReportWithRetryAsync(
        string phone, string message, string? excelPath, string branchName, CancellationToken token)
    {
        bool textSent = false;

        // 1. إرسال ملخص النص أولاً
        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            if (token.IsCancellationRequested) return false;

            try
            {
                Log.Information("DailyReport: Sending {Branch} summary (attempt {Attempt}/{Max})...",
                    branchName, attempt, MaxRetries);

                var (isSuccess, errorMessage) = await _whatsApp.SendTextMessageAsync(phone, message);

                if (isSuccess)
                {
                    textSent = true;
                    break;
                }

                Log.Warning("DailyReport: Attempt {Attempt} failed for {Branch} summary: {Error}",
                    attempt, branchName, errorMessage);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "DailyReport: Exception on attempt {Attempt} for {Branch} summary",
                    attempt, branchName);
            }

            if (attempt < MaxRetries)
            {
                var delay = RetryDelaysMs[Math.Min(attempt - 1, RetryDelaysMs.Length - 1)];
                Log.Information("DailyReport: Waiting {Delay}ms before retry...", delay);
                try { await Task.Delay(delay, token); }
                catch (OperationCanceledException) { return false; }
            }
        }

        if (!textSent)
        {
            return false; // فشل إرسال النص، يعتبر فشل للفرع بأكمله
        }

        // 2. إرسال ملف الإكسيل كملف مرفق
        if (!string.IsNullOrEmpty(excelPath) && File.Exists(excelPath))
        {
            var fileName = Path.GetFileName(excelPath);
            bool docSent = false;

            // انتظار بسيط للتأكد من وصول الرسالة النصية قبل الملف
            try { await Task.Delay(1000, token); } catch { }

            for (int attempt = 1; attempt <= MaxRetries; attempt++)
            {
                if (token.IsCancellationRequested) break;

                try
                {
                    Log.Information("DailyReport: Sending {Branch} Excel document {FileName} (attempt {Attempt}/{Max})...",
                        branchName, fileName, attempt, MaxRetries);

                    var (isSuccess, errorMessage) = await _whatsApp.SendDocumentAsync(
                        phone, excelPath, fileName, $"تقرير خزنة فرع {branchName} بالتفصيل");

                    if (isSuccess)
                    {
                        docSent = true;
                        break;
                    }

                    Log.Warning("DailyReport: Attempt {Attempt} failed for {Branch} document: {Error}",
                        attempt, branchName, errorMessage);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "DailyReport: Exception on attempt {Attempt} for {Branch} document",
                        attempt, branchName);
                }

                if (attempt < MaxRetries)
                {
                    var delay = RetryDelaysMs[Math.Min(attempt - 1, RetryDelaysMs.Length - 1)];
                    try { await Task.Delay(delay, token); }
                    catch (OperationCanceledException) { break; }
                }
            }

            if (docSent)
            {
                Log.Information("DailyReport: Excel document sent successfully for branch {Branch}", branchName);
            }
            else
            {
                Log.Warning("DailyReport: Failed to send Excel document for branch {Branch} after all retries", branchName);
            }
        }

        return true;
    }

    #endregion

    #region Local Fallback (Save Reports as .txt)

    /// <summary>
    /// يحفظ التقرير كملف نصي محلي — حتى لو الواتساب شغال، بيحفظ نسخة احتياطية
    /// </summary>
    private void SaveReportLocally(string branchName, DateTime date, string content)
    {
        try
        {
            var safeBranchName = string.Join("_", branchName.Split(Path.GetInvalidFileNameChars()));
            var fileName = $"{date:yyyy-MM-dd}_{safeBranchName}.txt";
            var filePath = Path.Combine(FallbackReportDir, fileName);

            File.WriteAllText(filePath, content, System.Text.Encoding.UTF8);
            Log.Information("DailyReport: Saved local backup: {Path}", filePath);

            // Cleanup old reports (keep last 30 days)
            CleanupOldReports(30);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "DailyReport: Failed to save local backup for {Branch}", branchName);
        }
    }

    private void CleanupOldReports(int keepDays)
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-keepDays);
            foreach (var file in Directory.EnumerateFiles(FallbackReportDir))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext == ".txt" || ext == ".xlsx")
                {
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTime < cutoff)
                    {
                        try { fi.Delete(); } catch { }
                    }
                }
            }
        }
        catch { }
    }

    #endregion

    #region Stamp File (Prevent Duplicate Sends)

    private static bool TryReadLastSentDate(out DateTime lastSent)
    {
        lastSent = default;
        try
        {
            if (!File.Exists(StampFilePath))
                return false;

            var text = File.ReadAllText(StampFilePath).Trim();
            if (DateTime.TryParseExact(text, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var dt))
            {
                lastSent = dt.ToLocalTime();
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteLastSentDate(DateTime sent)
    {
        try
        {
            File.WriteAllText(StampFilePath, sent.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "DailyReport: Failed to write stamp file");
        }
    }

    #endregion
}
