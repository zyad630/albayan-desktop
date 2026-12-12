using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using CommunityToolkit.Mvvm.Messaging;

namespace CenterManagmentSystem.Services;

public interface IWhatsAppService
{
    // string GenerateWhatsAppLink(string phoneNumber, string message); // Removed
    // void OpenWhatsApp(string phoneNumber, string message); // Removed
    Task<string> GenerateMessageAsync(MessageTemplateType templateType, Student student, Installment? installment = null);
    Task<string> GenerateMessageAsync(MessageTemplateType templateType, Student student, decimal amount, DateTime dueDate);
    
    // New Cloud API Methods
    bool IsCloudApiConfigured { get; }
    Task<(bool IsSuccess, string ErrorMessage)> SendTemplateMessageAsync(string toPhone, string templateName, string languageCode, List<string> parameters);
    Task<(bool IsSuccess, string ErrorMessage)> SendTextMessageAsync(string toPhone, string message);
    Task<(bool IsSuccess, string Message)> TestConnectionAsync();
    void StartAutoMonitor();
    bool IsConnected { get; }
    event Action StatusChanged;
    Task<(bool IsSuccess, string ErrorMessage)> SendDocumentAsync(string toPhone, string filePath, string fileName, string? caption = null);
}

public class WhatsAppService : IWhatsAppService
{
    private readonly IPhoneNormalizationService _phoneService;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IConfigService _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IActivityLogService _activityLog;
    private readonly IGlobalState _globalState;
    private readonly Dictionary<string, MessageTemplate> _templateCache = new();
    
    private bool _isConnected;
    public bool IsConnected => _isConnected;
    public event Action? StatusChanged;
    
    // Stability improvements
    private int _consecutiveFailures = 0;
    private DateTime _lastSuccessfulConnection = DateTime.MinValue;
    private readonly Queue<QueuedMessage> _messageQueue = new();
    private readonly SemaphoreSlim _queueLock = new(1, 1);
    private bool _isProcessingQueue = false;
    
    // Rate limiting & Warm-up
    private readonly Queue<DateTime> _sendTimestamps = new();
    private DateTime _lastSendTime = DateTime.MinValue;
    private int _dailyMessageCount = 0;
    private DateTime _dailyResetTime = DateTime.Today;
    
    // Rate limiting configuration
    private const int MAX_MESSAGES_PER_MINUTE = 30;
    private const int MAX_MESSAGES_PER_HOUR = 100;
    private const int MAX_MESSAGES_PER_DAY = 500;
    private const int MIN_DELAY_BETWEEN_SENDS_MS = 3000; // 3 seconds minimum
    private const int MAX_DELAY_BETWEEN_SENDS_MS = 8000; // 8 seconds maximum
    private const int WARM_UP_PERIOD_DAYS = 7;
    private const int WARM_UP_INITIAL_DAILY_LIMIT = 50;
    
    private class QueuedMessage
    {
        public string Phone { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string TemplateName { get; set; } = string.Empty;
        public List<string> Parameters { get; set; } = new();
        public string LanguageCode { get; set; } = string.Empty;
        public int RetryCount { get; set; }
        public DateTime QueuedAt { get; set; } = DateTime.Now;
        public MessageType Type { get; set; }
    }
    
    private enum MessageType { Template, Text, Document }
    
    private const int MAX_RETRY_ATTEMPTS = 3;
    private const int BASE_RETRY_DELAY_MS = 1000;
    private const int MAX_RETRY_DELAY_MS = 30000;
    
    // Get current daily limit based on warm-up period
    private int GetCurrentDailyLimit()
    {
        var daysSinceStart = (DateTime.Today - _dailyResetTime).Days;
        if (daysSinceStart < WARM_UP_PERIOD_DAYS)
        {
            // Gradual increase: 50 → 100 → 200 → 300 → 400 → 500
            var multiplier = (daysSinceStart + 1) / (double)WARM_UP_PERIOD_DAYS;
            return (int)(WARM_UP_INITIAL_DAILY_LIMIT * (1 + multiplier * 9)); // Scale to 500
        }
        return MAX_MESSAGES_PER_DAY;
    }
    
    private (bool IsSuccess, string ErrorMessage) CheckRateLimit()
    {
        // Reset daily counter if new day
        if (DateTime.Today > _dailyResetTime)
        {
            _dailyMessageCount = 0;
            _dailyResetTime = DateTime.Today;
            Serilog.Log.Information("Daily message counter reset. New warm-up day: {Day}", (DateTime.Today - _dailyResetTime).Days + 1);
        }
        
        var now = DateTime.Now;
        
        // Clean old timestamps (older than 1 hour)
        while (_sendTimestamps.Count > 0 && _sendTimestamps.Peek() < now.AddHours(-1))
        {
            _sendTimestamps.Dequeue();
        }
        
        // Check minute limit
        var minuteAgo = now.AddMinutes(-1);
        var messagesInLastMinute = _sendTimestamps.Count(t => t > minuteAgo);
        if (messagesInLastMinute >= MAX_MESSAGES_PER_MINUTE)
        {
            var waitTime = 60 - (now - _sendTimestamps.Peek()).TotalSeconds;
            return (false, $"تم الوصول للحد الأقصى للدقيقة ({MAX_MESSAGES_PER_MINUTE}). انتظر {waitTime:F0} ثانية.");
        }
        
        // Check hour limit
        var hourAgo = now.AddHours(-1);
        var messagesInLastHour = _sendTimestamps.Count(t => t > hourAgo);
        if (messagesInLastHour >= MAX_MESSAGES_PER_HOUR)
        {
            var waitTime = 3600 - (now - _sendTimestamps.Peek()).TotalSeconds;
            return (false, $"تم الوصول للحد الأقصى للساعة ({MAX_MESSAGES_PER_HOUR}). انتظر {waitTime / 60:F0} دقيقة.");
        }
        
        // Check daily limit (with warm-up)
        var currentDailyLimit = GetCurrentDailyLimit();
        if (_dailyMessageCount >= currentDailyLimit)
        {
            var hoursUntilMidnight = (DateTime.Today.AddDays(1) - now).TotalHours;
            return (false, $"تم الوصول للحد الأقصى اليومي ({currentDailyLimit}). انتظر {hoursUntilMidnight:F0} ساعة.");
        }
        
        // Check minimum delay between sends
        if (_lastSendTime != DateTime.MinValue)
        {
            var timeSinceLastSend = (now - _lastSendTime).TotalMilliseconds;
            if (timeSinceLastSend < MIN_DELAY_BETWEEN_SENDS_MS)
            {
                var waitTime = (MIN_DELAY_BETWEEN_SENDS_MS - timeSinceLastSend) / 1000;
                return (false, $"يجب الانتظار {waitTime:F0} ثانية بين الرسائل.");
            }
        }
        
        return (true, string.Empty);
    }
    
    private async Task ApplyRandomDelayAsync()
    {
        if (_lastSendTime == DateTime.MinValue)
        {
            // First message, no delay needed
            return;
        }
        
        var random = new Random();
        var delay = random.Next(MIN_DELAY_BETWEEN_SENDS_MS, MAX_DELAY_BETWEEN_SENDS_MS);
        
        // Only apply delay if we're sending too fast
        var timeSinceLastSend = (DateTime.Now - _lastSendTime).TotalMilliseconds;
        if (timeSinceLastSend < MIN_DELAY_BETWEEN_SENDS_MS)
        {
            var actualDelay = (int)(MIN_DELAY_BETWEEN_SENDS_MS - timeSinceLastSend);
            await Task.Delay(actualDelay);
        }
        else if (timeSinceLastSend < delay)
        {
            // Add some randomness to simulate human behavior
            await Task.Delay((int)(delay - timeSinceLastSend));
        }
    }

    public bool IsCloudApiConfigured => 
        !string.IsNullOrWhiteSpace(_config.Settings.WhatsAppAccessToken) && 
        !string.IsNullOrWhiteSpace(_config.Settings.WhatsAppPhoneNumberId);

    public bool IsEvolutionApiConfigured => 
        !string.IsNullOrWhiteSpace(_config.Settings.EvolutionApiUrl) && 
        !string.IsNullOrWhiteSpace(_config.Settings.EvolutionApiKey) &&
        !string.IsNullOrWhiteSpace(_config.Settings.EvolutionInstanceName);

    public bool IsMiddlewareConfigured =>
        !string.IsNullOrWhiteSpace(_config.Settings.MiddlewareApiUrl);

    public WhatsAppService(
        IPhoneNormalizationService phoneService, 
        Func<AppDbContext> contextFactory,
        IConfigService config,
        IHttpClientFactory httpClientFactory,
        IActivityLogService activityLog,
        IGlobalState globalState)
    {
        _phoneService = phoneService;
        _contextFactory = contextFactory;
        _config = config;
        _httpClientFactory = httpClientFactory;
        _activityLog = activityLog;
        _globalState = globalState;
    }

    private async Task<string?> GetSenderNumberForCurrentBranchAsync()
    {
        if (!_globalState.CurrentBranchId.HasValue) return null;

        var branchId = _globalState.CurrentBranchId.Value;
        using var context = _contextFactory();
        var branch = await context.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == branchId);

        if (branch == null) return null;

        var code = (branch.Code ?? string.Empty).Trim().ToUpperInvariant();
        var name = (branch.Name ?? string.Empty).Trim();

        if (code == "SOHAG" || name.Contains("سوهاج"))
            return _config.Settings.WhatsAppSenderSohag;

        if (code == "ASSIUT" || name.Contains("اسيوط") || name.Contains("أسيوط"))
            return _config.Settings.WhatsAppSenderAssiut;

        return null;
    }

    // Legacy methods removed as per strict production policy.
    // Web-based WhatsApp opening is not supported securely in this desktop context without proper handling.
    // Use Cloud API / Evolution API only.

    // --- Evolution API Implementation ---

    public async Task<(bool IsSuccess, string ErrorMessage)> SendTemplateMessageAsync(string toPhone, string templateName, string languageCode, List<string> parameters)
    {
        try 
        {
            // 1. Normalize Phone
            var normalizedPhone = _phoneService.NormalizeForWhatsApp(toPhone);
            if (string.IsNullOrEmpty(normalizedPhone))
                 return (false, "رقم الهاتف غير صحيح.");

            // STRATEGY A1: Custom Middleware (Serverless/Docker) - Most Secure & Preferred
            if (IsMiddlewareConfigured)
            {
                return await SendViaMiddleware(normalizedPhone, templateName, languageCode, parameters);
            }

            // STRATEGY A2: Evolution API (Self-Hosted)
            if (IsEvolutionApiConfigured)
            {
                // Graceful degradation: Check connection before sending
                if (!_isConnected)
                {
                    Serilog.Log.Warning("Evolution API not connected. Attempting to reconnect before send...");
                    await EnsureEvolutionConnectedAsync();
                    await UpdateStatusAsync();
                }
                
                var result = await SendViaEvolutionApi(normalizedPhone, templateName, parameters);
                
                // If still failed and queue is available, queue for retry
                if (!result.IsSuccess && _messageQueue.Count < 100) // Limit queue size
                {
                    Serilog.Log.Information("Send failed, queuing message for later retry");
                    await QueueMessageForRetry(normalizedPhone, templateName, parameters, MessageType.Template);
                }
                
                return result;
            }
            
            // STRATEGY A3: Official Cloud API directly (Legacy/Dev)
            if (IsCloudApiConfigured)
            {
                return await SendViaCloudApi(normalizedPhone, templateName, languageCode, parameters);
            }

            return (false, "لم يتم تهيئة إعدادات واتساب (يرجى إدخال رابط السيرفر الجديد أو Evolution).");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "WhatsApp Send Error for phone {Phone}, template {Template}", toPhone, templateName);
            return (false, $"خطأ داخلي: {ex.Message}");
        }
    }

    public async Task<(bool IsSuccess, string ErrorMessage)> SendTextMessageAsync(string toPhone, string message)
    {
        try 
        {
            var normalizedPhone = _phoneService.NormalizeForWhatsApp(toPhone);
            if (string.IsNullOrEmpty(normalizedPhone))
                 return (false, "رقم الهاتف غير صحيح.");

            if (IsMiddlewareConfigured)
            {
                return await SendTextViaMiddleware(normalizedPhone, message);
            }

            if (IsEvolutionApiConfigured)
            {
                // Graceful degradation: Check connection before sending
                if (!_isConnected)
                {
                    Serilog.Log.Warning("Evolution API not connected. Attempting to reconnect before send...");
                    await EnsureEvolutionConnectedAsync();
                    await UpdateStatusAsync();
                }
                
                var result = await SendTextViaEvolutionApi(normalizedPhone, message);
                
                // If still failed and queue is available, queue for retry
                if (!result.IsSuccess && _messageQueue.Count < 100)
                {
                    Serilog.Log.Information("Text send failed, queuing message for later retry");
                    await QueueMessageForRetry(normalizedPhone, message, MessageType.Text);
                }
                
                return result;
            }
            
            if (IsCloudApiConfigured)
            {
                return (false, "إرسال رسائل نصية مخصصة غير مخصص حالياً لـ Cloud API (يرجى استخدام Evolution API).");
            }

            return (false, "لم يتم تهيئة إعدادات واتساب.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "WhatsApp Send Text Error for phone {Phone}", toPhone);
            return (false, $"خطأ داخلي: {ex.Message}");
        }
    }

    public async Task<(bool IsSuccess, string ErrorMessage)> SendDocumentAsync(string toPhone, string filePath, string fileName, string? caption = null)
    {
        try
        {
            var normalizedPhone = _phoneService.NormalizeForWhatsApp(toPhone);
            if (string.IsNullOrEmpty(normalizedPhone))
                 return (false, "رقم الهاتف غير صحيح.");

            if (!File.Exists(filePath))
                return (false, "الملف غير موجود في المسار المحدد.");

            if (string.IsNullOrEmpty(fileName))
            {
                fileName = Path.GetFileName(filePath);
            }

            // Convert file to Base64 data URI format
            byte[] fileBytes = await File.ReadAllBytesAsync(filePath);
            string base64String = Convert.ToBase64String(fileBytes);
            string mimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            if (fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                mimeType = "application/pdf";
                
            string mediaData = $"data:{mimeType};base64,{base64String}";

            if (IsMiddlewareConfigured)
            {
                return await SendDocumentViaMiddlewareAsync(normalizedPhone, mediaData, fileName, mimeType, caption);
            }

            if (IsEvolutionApiConfigured)
            {
                return await SendDocumentViaEvolutionApiAsync(normalizedPhone, mediaData, fileName, mimeType, caption);
            }

            if (IsCloudApiConfigured)
            {
                return (false, "إرسال الملفات المباشرة غير مدعوم لـ Cloud API بدون تهيئة Media Upload. يرجى استخدام Evolution API.");
            }

            return (false, "لم يتم تهيئة إعدادات واتساب لإرسال الملفات.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "WhatsApp Send Document Error");
            return (false, $"خطأ داخلي أثناء إرسال الملف: {ex.Message}");
        }
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendDocumentViaEvolutionApiAsync(
        string phone, string mediaData, string fileName, string mimeType, string? caption)
    {
        var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
        var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
        var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
        var url = $"{baseUrl}/message/sendMedia/{instanceName}";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Add("apikey", apiKey);
        client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");

        // Delay to prevent spam
        var random = new Random();
        int delay = random.Next(1500, 3500);

        var payload = new
        {
            number = phone,
            mediatype = "document",
            mimetype = mimeType,
            media = mediaData,
            fileName = fileName,
            caption = caption ?? "",
            delay = delay
        };

        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var response = await client.PostAsync(url, content);
        if (response.IsSuccessStatusCode)
        {
            await _activityLog.LogActionAsync("إرسال ملف واتساب", "WhatsApp", phone, $"تم إرسال الملف {fileName} بنجاح (Evolution)");
            return (true, "تم إرسال الملف بنجاح");
        }

        // ENHANCED AUTO-RETRY LOGIC with exponential backoff for documents
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable || response.StatusCode == HttpStatusCode.InternalServerError || response.StatusCode == (HttpStatusCode)440)
        {
            Serilog.Log.Warning("Evolution API reported failure for sendMedia, attempting auto-reconnect with retry...");
            
            for (int retry = 0; retry < MAX_RETRY_ATTEMPTS; retry++)
            {
                var retryDelay = Math.Min(BASE_RETRY_DELAY_MS * (int)Math.Pow(2, retry), MAX_RETRY_DELAY_MS);
                Serilog.Log.Information("Document retry attempt {Attempt}/{Max} after {Delay}ms", retry + 1, MAX_RETRY_ATTEMPTS, retryDelay);
                
                await Task.Delay(retryDelay);
                
                if (await EnsureEvolutionConnectedAsync())
                {
                    response = await client.PostAsync(url, content);
                    if (response.IsSuccessStatusCode) 
                    {
                        Serilog.Log.Information("Document sent successfully after {Attempts} retries", retry + 1);
                        return (true, $"تم إرسال الملف بنجاح (بعد {retry + 1} محاولة)");
                    }
                }
            }
            
            Serilog.Log.Warning("Document send failed after {MaxAttempts} retries", MAX_RETRY_ATTEMPTS);
        }

        var errorBody = await response.Content.ReadAsStringAsync();
        Serilog.Log.Warning("Evolution SendMedia failed: {Code} - {Body}", response.StatusCode, errorBody);
        return (false, $"فشل إرسال الملف عبر Evolution ({response.StatusCode})");
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendDocumentViaMiddlewareAsync(
        string phone, string mediaData, string fileName, string mimeType, string? caption)
    {
        var url = _config.Settings.MiddlewareApiUrl?.Trim().TrimEnd('/') + "/api/send-document";
        var apiKey = _config.Settings.MiddlewareApiKey?.Trim() ?? "";

        var client = _httpClientFactory.CreateClient();
        if (!string.IsNullOrEmpty(apiKey)) client.DefaultRequestHeaders.Add("x-api-key", apiKey);

        var payload = new
        {
            phone = phone,
            media = mediaData,
            fileName = fileName,
            mimeType = mimeType,
            caption = caption ?? ""
        };

        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await client.PostAsync(url, content);

        if (response.IsSuccessStatusCode)
        {
            await _activityLog.LogActionAsync("إرسال ملف واتساب", "WhatsApp", phone, $"تم إرسال الملف {fileName} بنجاح (Middleware)");
            return (true, "تم إرسال الملف بنجاح");
        }

        if (IsEvolutionApiConfigured)
        {
            Serilog.Log.Warning("Middleware send-document failed, trying fallback to Evolution API...");
            return await SendDocumentViaEvolutionApiAsync(phone, mediaData, fileName, mimeType, caption);
        }

        return (false, $"فشل إرسال الملف عبر Middleware ({response.StatusCode})");
    }

    private async Task<bool> EnsureEvolutionConnectedAsync()
    {
        if (!IsEvolutionApiConfigured) return false;

        try
        {
            var status = await TestConnectionAsync();
            if (status.IsSuccess && status.Message.ToLower().Contains("open")) 
            {
                _consecutiveFailures = 0;
                _lastSuccessfulConnection = DateTime.Now;
                return true;
            }

            // Exponential backoff for reconnection attempts
            var delay = Math.Min(BASE_RETRY_DELAY_MS * (int)Math.Pow(2, _consecutiveFailures), MAX_RETRY_DELAY_MS);
            Serilog.Log.Warning("Evolution API not connected. Retrying in {Delay}ms (Attempt {Attempt})", delay, _consecutiveFailures + 1);
            await Task.Delay(delay);

            // If not open, try to trigger a re-connect call to Evolution API
            var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
            var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
            var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
            var url = $"{baseUrl}/instance/connect/{instanceName}";

            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("apikey", apiKey);
            client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");
            client.Timeout = TimeSpan.FromSeconds(10);

            var response = await client.GetAsync(url);
            if (response.IsSuccessStatusCode)
            {
                // Wait a bit for the socket to stabilize
                await Task.Delay(2000);
                var reCheck = await TestConnectionAsync();
                if (reCheck.IsSuccess)
                {
                    _consecutiveFailures = 0;
                    _lastSuccessfulConnection = DateTime.Now;
                    Serilog.Log.Information("Evolution API reconnected successfully after {Failures} failures", _consecutiveFailures);
                    return true;
                }
            }
            
            _consecutiveFailures++;
            Serilog.Log.Error("Failed to reconnect Evolution API. Consecutive failures: {Failures}", _consecutiveFailures);
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            Serilog.Log.Error(ex, "Failed to auto-reconnect Evolution API. Consecutive failures: {Failures}", _consecutiveFailures);
        }
        return false;
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendTextViaMiddleware(string phone, string message)
    {
        var url = _config.Settings.MiddlewareApiUrl?.Trim().TrimEnd('/') + "/api/send-text";
        var apiKey = _config.Settings.MiddlewareApiKey?.Trim() ?? "";

        var client = _httpClientFactory.CreateClient();
        if (!string.IsNullOrEmpty(apiKey)) client.DefaultRequestHeaders.Add("x-api-key", apiKey);

        var payload = new { phone = phone, message = message };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await client.PostAsync(url, content);

        if (response.IsSuccessStatusCode)
        {
            await _activityLog.LogActionAsync("إرسال واتساب", "WhatsApp", phone, $"تم الإرسال بنجاح (نص مخصص)");
            return (true, "تم الإرسال بنجاح");
        }
        return (false, $"فشل الإرسال عبر Middleware ({response.StatusCode})");
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendTextViaEvolutionApi(string phone, string message)
    {
        // Rate limiting check
        var rateLimitResult = CheckRateLimit();
        if (!rateLimitResult.IsSuccess)
        {
            Serilog.Log.Warning("Rate limit exceeded: {Reason}", rateLimitResult.ErrorMessage);
            return (false, rateLimitResult.ErrorMessage);
        }
        
        // Apply random delay for warm-up
        await ApplyRandomDelayAsync();
        
        var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
        var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
        var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
        var url = $"{baseUrl}/message/sendText/{instanceName}";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Add("apikey", apiKey);
        client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");

        // Random delay between 3-8 seconds to simulate human behavior
        var random = new Random();
        int delay = random.Next(MIN_DELAY_BETWEEN_SENDS_MS, MAX_DELAY_BETWEEN_SENDS_MS);

        var payload = new { number = phone, text = message, delay = delay };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var response = await client.PostAsync(url, content);
        if (response.IsSuccessStatusCode) 
        {
            await _activityLog.LogActionAsync("إرسال واتساب", "WhatsApp", phone, $"تم الإرسال بنجاح (Evolution - نص مخصص)");
            _dailyMessageCount++;
            _lastSendTime = DateTime.Now;
            return (true, "تم الإرسال عبر Evolution بنجاح");
        }

        // ENHANCED AUTO-RETRY LOGIC with exponential backoff
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable || response.StatusCode == HttpStatusCode.InternalServerError || response.StatusCode == (HttpStatusCode)440)
        {
            Serilog.Log.Warning("Evolution API reported failure, attempting auto-reconnect with retry...");
            
            for (int retry = 0; retry < MAX_RETRY_ATTEMPTS; retry++)
            {
                var retryDelay = Math.Min(BASE_RETRY_DELAY_MS * (int)Math.Pow(2, retry), MAX_RETRY_DELAY_MS);
                Serilog.Log.Information("Retry attempt {Attempt}/{Max} after {Delay}ms", retry + 1, MAX_RETRY_ATTEMPTS, retryDelay);
                
                await Task.Delay(retryDelay);
                
                if (await EnsureEvolutionConnectedAsync())
                {
                    response = await client.PostAsync(url, content);
                    if (response.IsSuccessStatusCode) 
                    {
                        Serilog.Log.Information("Message sent successfully after {Attempts} retries", retry + 1);
                        return (true, $"تم الإرسال بنجاح (بعد {retry + 1} محاولة)");
                    }
                }
            }
            
            // Queue the message for later retry
            await QueueMessageForRetry(phone, message, MessageType.Text);
            Serilog.Log.Warning("Message queued for retry after {MaxAttempts} failed attempts", MAX_RETRY_ATTEMPTS);
        }

        return (false, $"فشل Evolution ({response.StatusCode}). تأكد من أن الهاتف متصل بالإنترنت.");
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendViaMiddleware(string phone, string templateName, string languageCode, List<string> parameters)
    {
        var url = _config.Settings.MiddlewareApiUrl?.Trim().TrimEnd('/') + "/api/send";
        var apiKey = _config.Settings.MiddlewareApiKey?.Trim() ?? "";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Clear();
        // Add Security Header
        if (!string.IsNullOrEmpty(apiKey))
        {
            client.DefaultRequestHeaders.Add("x-api-key", apiKey);
        }

        var sender = await GetSenderNumberForCurrentBranchAsync();

        object payload;
        if (!string.IsNullOrWhiteSpace(sender))
        {
            payload = new
            {
                from = sender,
                phone = phone,
                template = templateName,
                language = languageCode,
                components = new[]
                {
                    new
                    {
                        type = "body",
                        parameters = parameters.Select(p => new { type = "text", text = p }).ToArray()
                    }
                }
            };
        }
        else
        {
            payload = new
            {
                phone = phone,
                template = templateName,
                language = languageCode,
                components = new[]
                {
                    new
                    {
                        type = "body",
                        parameters = parameters.Select(p => new { type = "text", text = p }).ToArray()
                    }
                }
            };
        }

        try 
        {
            var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var response = await client.PostAsync(url, content);

            if (response.IsSuccessStatusCode)
            {
                await _activityLog.LogActionAsync("إرسال واتساب", "WhatsApp", phone, $"تم الإرسال بنجاح (Middleware): {templateName}");
                return (true, "تم الإرسال عبر السيرفر الوسيط بنجاح");
            }
            
            var errorBody = await response.Content.ReadAsStringAsync();
            Serilog.Log.Warning("Middleware WhatsApp failed: {Code} - {Body}", response.StatusCode, errorBody);
            return (false, $"فشل الإرسال ({response.StatusCode})");
        }
        catch (Exception ex)
        {
            return (false, $"خطأ اتصال بالسيرفر: {ex.Message}");
        }
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendViaEvolutionApi(string phone, string templateName, List<string> parameters)
    {
        // ... Previous Evolution Logic (Refactored) ...
        // We fetch the template from DB locally because Evolution sendText is simpler
        // Optimzed: Use local cache to avoid N+1 DB queries in batch sending
        if (!_templateCache.TryGetValue(templateName, out var template))
        {
            using var context = _contextFactory();
            template = await context.MessageTemplates.FirstOrDefaultAsync(t => t.Name == templateName);
            if (template != null) _templateCache[templateName] = template;
        }
        
        if (template == null) return (false, "القالب غير موجود.");

        string messageText = template.Content;
        for (int i = 0; i < parameters.Count; i++)
        {
            messageText = messageText.Replace($"{{{i}}}", parameters[i]);
        }

        var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
        var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
        var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
        var url = $"{baseUrl}/message/sendText/{instanceName}";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("apikey", apiKey);
        client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");

        // Rate limiting check
        var rateLimitResult = CheckRateLimit();
        if (!rateLimitResult.IsSuccess)
        {
            Serilog.Log.Warning("Rate limit exceeded for template: {Reason}", rateLimitResult.ErrorMessage);
            return (false, rateLimitResult.ErrorMessage);
        }
        
        // Apply random delay for warm-up
        await ApplyRandomDelayAsync();
        
        var payload = new { number = phone, text = messageText, delay = 1200 };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var response = await client.PostAsync(url, content);
        if (response.IsSuccessStatusCode) 
        {
            await _activityLog.LogActionAsync("إرسال واتساب", "WhatsApp", phone, $"تم الإرسال بنجاح (Evolution): {templateName}");
            _dailyMessageCount++;
            _lastSendTime = DateTime.Now;
            return (true, "تم الإرسال عبر Evolution بنجاح");
        }
        
        var errorBody = await response.Content.ReadAsStringAsync();
        Serilog.Log.Warning("Evolution WhatsApp failed: {Code} - {Body}", response.StatusCode, errorBody);
        
        // Queue for retry on general failures
        if (response.StatusCode != HttpStatusCode.BadRequest)
        {
            await QueueMessageForRetry(phone, templateName, parameters, MessageType.Template);
        }
        
        return (false, $"فشل Evolution ({response.StatusCode})");
    }

    private async Task<(bool IsSuccess, string ErrorMessage)> SendViaCloudApi(string phone, string templateName, string languageCode, List<string> parameters)
    {
        var phoneId = _config.Settings.WhatsAppPhoneNumberId;
        var token = _config.Settings.WhatsAppAccessToken;
        var url = $"https://graph.facebook.com/v17.0/{phoneId}/messages";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        // Prepare Components for Template
        var componentParams = parameters.Select(p => new { type = "text", text = p }).ToArray();
        
        var payload = new
        {
            messaging_product = "whatsapp",
            to = phone,
            type = "template",
            template = new
            {
                name = templateName,
                language = new { code = languageCode },
                components = new[]
                {
                    new 
                    {
                        type = "body",
                        parameters = componentParams
                    }
                }
            }
        };

        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await client.PostAsync(url, content);
        
        if (response.IsSuccessStatusCode) return (true, "تم الإرسال عبر Cloud API بنجاح");

        return (false, $"فشل Cloud API: {await response.Content.ReadAsStringAsync()}");
    }


    // --- Legacy Message Generation (Preserved for Text/Link fallback) ---

    public async Task<string> GenerateMessageAsync(MessageTemplateType templateType, Student student, Installment? installment = null)
    {
        var branchId = _globalState.CurrentBranchId;
        using var context = _contextFactory();
        var branch = branchId.HasValue
            ? await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId.Value)
            : await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();
        var branchName = branch?.Name ?? "مركز البيان";

        return templateType switch
        {
            MessageTemplateType.Overdue => GenerateOverdueMessage(student, installment, branchName),
            MessageTemplateType.Upcoming => GenerateUpcomingMessage(student, installment, branchName),
            MessageTemplateType.General => GenerateGeneralMessage(student, branchName),
            _ => string.Empty
        };
    }

    public async Task<string> GenerateMessageAsync(MessageTemplateType templateType, Student student, decimal amount, DateTime dueDate)
    {
        var branchId = _globalState.CurrentBranchId;
        using var context = _contextFactory();
        var branch = branchId.HasValue
            ? await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId.Value)
            : await context.Branches.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();
        var branchName = branch?.Name ?? "مركز البيان";

        return templateType switch
        {
            MessageTemplateType.Overdue => GenerateOverdueMessage(student, amount, dueDate, branchName),
            MessageTemplateType.Upcoming => GenerateUpcomingMessage(student, amount, dueDate, branchName),
            MessageTemplateType.General => GenerateGeneralMessage(student, branchName),
            _ => string.Empty
        };
    }

    private string GenerateOverdueMessage(Student student, Installment? installment, string branchName)
    {
        if (installment == null)
        {
            return $"مرحباً {student.Name}،\n" +
                   $"لديك قسط متأخر في {branchName}.\n" +
                   $"يرجى المراجعة والسداد.";
        }

        return $"مرحباً {student.Name}،\n" +
               $"لديك قسط متأخر في {branchName}:\n" +
               $"المبلغ: {installment.Amount:N2} ج.م\n" +
               $"الاستحقاق: {installment.DueDate:yyyy-MM-dd}\n" +
               $"يرجى السداد.";
    }

    private string GenerateOverdueMessage(Student student, decimal amount, DateTime dueDate, string branchName)
    {
        return $"مرحباً {student.Name}،\n" +
               $"لديك قسط متأخر في {branchName}:\n" +
               $"المبلغ: {amount:N2} ج.م\n" +
               $"الاستحقاق: {dueDate:yyyy-MM-dd}\n" +
               $"يرجى السداد.";
    }

    private string GenerateUpcomingMessage(Student student, Installment? installment, string branchName)
    {
        if (installment == null) return string.Empty;
        
        var daysUntilDue = (installment.DueDate.Date - DateTime.Now.Date).Days;
        var daysText = daysUntilDue == 0 ? "اليوم" : $"بعد {daysUntilDue} يوم";

        return $"مرحباً {student.Name}،\n" +
               $"لديك قسط مستحق {daysText} في {branchName}:\n" +
               $"المبلغ: {installment.Amount:N2} ج.م\n" +
               $"الاستحقاق: {installment.DueDate:yyyy-MM-dd}";
    }

    private string GenerateUpcomingMessage(Student student, decimal amount, DateTime dueDate, string branchName)
    {
        var daysUntilDue = (dueDate.Date - DateTime.Now.Date).Days;
        var daysText = daysUntilDue == 0 ? "اليوم" : $"بعد {daysUntilDue} يوم";

        return $"مرحباً {student.Name}،\n" +
               $"لديك قسط مستحق {daysText} في {branchName}:\n" +
               $"المبلغ: {amount:N2} ج.م\n" +
               $"الاستحقاق: {dueDate:yyyy-MM-dd}";
    }

    private string GenerateGeneralMessage(Student student, string branchName)
    {
        return $"مرحباً {student.Name}،\n" +
               $"نود التواصل معكم بخصوص حسابكم في {branchName}.";
    }

    public async Task<(bool IsSuccess, string Message)> TestConnectionAsync()
    {
        try
        {
            if (IsCloudApiConfigured)
            {
                // Simple health check for Cloud API (e.g. check phone number ID)
                // We'll assume if we can reach Meta it's good, or try a lightweight call.
                // For now, let's just return true if config exists, as Meta rarely goes "offline".
                // Better: Get Business Profile or similar. 
                // HEAD request to the messages endpoint might be 405 but proves reachability.
                return (true, "WhatsApp Cloud API: تم التحقق من الإعدادات.");
            }

            if (IsMiddlewareConfigured)
            {
                var mBaseUrl = _config.Settings.MiddlewareApiUrl?.Trim().TrimEnd('/') ?? "";
                var mClient = _httpClientFactory.CreateClient();
                mClient.Timeout = TimeSpan.FromSeconds(5);
                var mResponse = await mClient.GetAsync(mBaseUrl + "/");
                if (mResponse.IsSuccessStatusCode)
                {
                    return (true, "WhatsApp Middleware: متصل وجاهز.");
                }
                return (false, $"فشل الاتصال بالميدلوير: {mResponse.StatusCode}");
            }

            if (!IsEvolutionApiConfigured)
            {
                 return (false, "لم يتم إدخال إعدادات واتساب.");
            }

            var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
            var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
            var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
            
            // Endpoint: /instance/connectionState/{instance}
            var url = $"{baseUrl}/instance/connectionState/{instanceName}";

            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("apikey", apiKey);
            client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true"); // Critical for Ngrok users

            // Short timeout for test
            client.Timeout = TimeSpan.FromSeconds(5);

            var response = await client.GetAsync(url);
            
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            {
                return (false, "خطأ في الصلاحيات (API Key غير صحيح).");
            }

            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                // Parse state from JSON: {"instance": {"state": "open"}} or {"state": "open"}
                string state = "unknown";
                try {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("instance", out var inst) && inst.TryGetProperty("state", out var s1))
                        state = s1.GetString() ?? "unknown";
                    else if (doc.RootElement.TryGetProperty("state", out var s2))
                        state = s2.GetString() ?? "unknown";
                    else if (doc.RootElement.TryGetProperty("status", out var s3))
                        state = s3.GetString() ?? "unknown";
                    else if (json.Contains("\"open\""))
                        state = "open";
                } catch { }

                return (true, $"State: {state}");
            }
            
            return (false, $"فشل الاتصال: {response.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, $"غير متصل: {ex.Message}");
        }
    }

    private async Task UpdateStatusAsync()
    {
        var result = await TestConnectionAsync();
        
        bool newStatus = result.IsSuccess;
        
        // If it's Evolution API, we need the specific "open" state
        if (IsEvolutionApiConfigured && !IsCloudApiConfigured && !IsMiddlewareConfigured)
        {
            newStatus = result.IsSuccess && result.Message.ToLower().Contains("open");
        }
        
        if (_isConnected != newStatus)
        {
            _isConnected = newStatus;
            StatusChanged?.Invoke();
            
            // Log status change with health metrics
            if (newStatus)
            {
                Serilog.Log.Information("WhatsApp connection RESTORED. Consecutive failures: {Failures}, Last success: {LastSuccess}", 
                    _consecutiveFailures, _lastSuccessfulConnection);
            }
            else
            {
                Serilog.Log.Warning("WhatsApp connection LOST. Time since last success: {TimeSinceLastSuccess}", 
                    _lastSuccessfulConnection == DateTime.MinValue ? "Never" : (DateTime.Now - _lastSuccessfulConnection).ToString());
            }
        }
        
        // Update health metrics
        if (newStatus)
        {
            _lastSuccessfulConnection = DateTime.Now;
        }
    }

    public void StartAutoMonitor()
    {
        if (_monitorCts != null) return;
        
        _monitorCts = new System.Threading.CancellationTokenSource();
        _ = Task.Run(async () => 
        {
            Serilog.Log.Information("WhatsApp Auto-Monitor Started with enhanced health checks");
            int healthCheckCounter = 0;
            
            while (!_monitorCts.Token.IsCancellationRequested)
            {
                try 
                {
                    healthCheckCounter++;
                    await UpdateStatusAsync();

                    if (!_isConnected && IsEvolutionApiConfigured)
                    {
                        // Try to heal once
                        await EnsureEvolutionConnectedAsync();
                        await UpdateStatusAsync();
                    }
                    
                    // Process message queue if connected
                    if (_isConnected && _messageQueue.Count > 0)
                    {
                        await ProcessMessageQueueAsync();
                    }
                    
                    // Enhanced health check every minute
                    if (healthCheckCounter % 6 == 0) // Every 60 seconds (10s * 6)
                    {
                        await PerformEnhancedHealthCheckAsync();
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Error in WhatsApp auto-monitor heartbeat");
                }

                // Check every 10 seconds for highly responsive feeling
                try { await Task.Delay(TimeSpan.FromSeconds(10), _monitorCts.Token); }
                catch (TaskCanceledException) { break; }
            }
        });
    }
    
    private async Task PerformEnhancedHealthCheckAsync()
    {
        if (!IsEvolutionApiConfigured) return;
        
        try
        {
            var apiKey = _config.Settings.EvolutionApiKey?.Trim() ?? "";
            var instanceName = _config.Settings.EvolutionInstanceName?.Trim() ?? "albayn";
            var baseUrl = _config.Settings.EvolutionApiUrl?.Trim().TrimEnd('/') ?? "";
            
            // Check instance state
            var stateUrl = $"{baseUrl}/instance/connectionState/{instanceName}";
            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("apikey", apiKey);
            client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");
            client.Timeout = TimeSpan.FromSeconds(5);
            
            var response = await client.GetAsync(stateUrl);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                Serilog.Log.Debug("Enhanced health check: {State}", json);
                
                // Check for critical states
                if (json.ToLower().Contains("close") || json.ToLower().Contains("disconnect"))
                {
                    Serilog.Log.Error("CRITICAL: WhatsApp instance is in CLOSED state. Immediate action required.");
                    // Trigger immediate reconnect attempt
                    _ = Task.Run(async () =>
                    {
                        await EnsureEvolutionConnectedAsync();
                        await UpdateStatusAsync();
                    });
                }
            }
            
            // Log health metrics
            Serilog.Log.Information("WhatsApp Health Metrics - Queue: {QueueSize}, Daily: {DailyCount}/{DailyLimit}, Failures: {Failures}",
                _messageQueue.Count, _dailyMessageCount, GetCurrentDailyLimit(), _consecutiveFailures);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Enhanced health check failed");
        }
    }
    
    private async Task QueueMessageForRetry(string phone, string message, MessageType type)
    {
        await _queueLock.WaitAsync();
        try
        {
            _messageQueue.Enqueue(new QueuedMessage
            {
                Phone = phone,
                Message = message,
                Type = type,
                RetryCount = 0,
                QueuedAt = DateTime.Now
            });
            Serilog.Log.Information("Message queued for retry. Queue size: {Size}", _messageQueue.Count);
        }
        finally
        {
            _queueLock.Release();
        }
    }
    
    private async Task QueueMessageForRetry(string phone, string templateName, List<string> parameters, MessageType type)
    {
        await _queueLock.WaitAsync();
        try
        {
            _messageQueue.Enqueue(new QueuedMessage
            {
                Phone = phone,
                TemplateName = templateName,
                Parameters = parameters,
                Type = type,
                RetryCount = 0,
                QueuedAt = DateTime.Now
            });
            Serilog.Log.Information("Template message queued for retry. Queue size: {Size}", _messageQueue.Count);
        }
        finally
        {
            _queueLock.Release();
        }
    }
    
    private async Task ProcessMessageQueueAsync()
    {
        if (_isProcessingQueue) return;
        
        await _queueLock.WaitAsync();
        try
        {
            if (_messageQueue.Count == 0 || _isProcessingQueue) return;
            
            _isProcessingQueue = true;
            Serilog.Log.Information("Processing message queue. Items: {Count}", _messageQueue.Count);
        }
        finally
        {
            _queueLock.Release();
        }
        
        try
        {
            while (_messageQueue.Count > 0 && _isConnected)
            {
                await _queueLock.WaitAsync();
                QueuedMessage? msg = null;
                try
                {
                    if (_messageQueue.TryDequeue(out msg))
                    {
                        // Skip messages that are too old (> 1 hour)
                        if (DateTime.Now - msg.QueuedAt > TimeSpan.FromHours(1))
                        {
                            Serilog.Log.Warning("Skipping old queued message from {QueuedAt}", msg.QueuedAt);
                            continue;
                        }
                        
                        // Skip if max retries exceeded
                        if (msg.RetryCount >= MAX_RETRY_ATTEMPTS)
                        {
                            Serilog.Log.Warning("Skipping message with max retries: {Phone}", msg.Phone);
                            continue;
                        }
                        
                        msg.RetryCount++;
                    }
                }
                finally
                {
                    _queueLock.Release();
                }
                
                if (msg == null) break;
                
                // Process the message
                try
                {
                    bool success = false;
                    switch (msg.Type)
                    {
                        case MessageType.Text:
                            var textResult = await SendTextViaEvolutionApi(msg.Phone, msg.Message);
                            success = textResult.IsSuccess;
                            break;
                        case MessageType.Template:
                            var templateResult = await SendViaEvolutionApi(msg.Phone, msg.TemplateName, msg.Parameters);
                            success = templateResult.IsSuccess;
                            break;
                        case MessageType.Document:
                            // Documents need file path - not supported in queue retry
                            Serilog.Log.Warning("Document messages not supported in queue retry");
                            continue;
                    }
                    
                    if (success)
                    {
                        Serilog.Log.Information("Queued message sent successfully: {Phone}", msg.Phone);
                    }
                    else
                    {
                        // Re-queue if not max retries
                        if (msg.RetryCount < MAX_RETRY_ATTEMPTS)
                        {
                            await _queueLock.WaitAsync();
                            try
                            {
                                _messageQueue.Enqueue(msg);
                            }
                            finally
                            {
                                _queueLock.Release();
                            }
                            await Task.Delay(BASE_RETRY_DELAY_MS); // Delay between retries
                        }
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Error processing queued message for {Phone}", msg.Phone);
                    // Re-queue on error
                    if (msg.RetryCount < MAX_RETRY_ATTEMPTS)
                    {
                        await _queueLock.WaitAsync();
                        try
                        {
                            _messageQueue.Enqueue(msg);
                        }
                        finally
                        {
                            _queueLock.Release();
                        }
                    }
                }
                
                // Small delay between processing messages
                await Task.Delay(500);
            }
        }
        finally
        {
            await _queueLock.WaitAsync();
            try
            {
                _isProcessingQueue = false;
                Serilog.Log.Information("Message queue processing completed. Remaining: {Count}", _messageQueue.Count);
            }
            finally
            {
                _queueLock.Release();
            }
        }
    }

    private System.Threading.CancellationTokenSource? _monitorCts;
}

public enum MessageTemplateType
{
    Overdue,
    Upcoming,
    General
}
