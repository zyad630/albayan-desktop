using System.Text.Json;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using Serilog;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

/// <summary>يُرمى عندما لا يمكن إكمال المزامنة بسبب اعتماديات لم تُحل بعد (مثل طالب لم يُزامَن بعد).</summary>
public class SyncDependencyException : Exception
{
    public SyncDependencyException(string message) : base(message) { }
}

/// <summary>يُرمى عند اكتشاف تعارض حقيقي في التحديث (RowVersion مختلف بين العميل والسيرفر).</summary>
public class SyncConflictException : Exception
{
    public string EntityType { get; }
    public int ServerId { get; }
    public SyncConflictException(string entityType, int serverId, string message) : base(message)
    {
        EntityType = entityType;
        ServerId = serverId;
    }
}

public interface ISyncEngineService
{
    /// <summary>تشغيل عملية المزامنة عند عودة الاتصال</summary>
    Task ProcessSyncQueueAsync(CancellationToken ct = default);

    /// <summary>إضافة عنصر لطابور المزامنة</summary>
    Task EnqueueAsync(string entityType, string actionType, string tempEntityId, object payload, CancellationToken ct = default);

    /// <summary>عدد العناصر المعلقة في الطابور</summary>
    Task<int> GetPendingCountAsync();

    /// <summary>عدد العناصر التي فشلت في المزامنة</summary>
    Task<int> GetFailedCountAsync();

    /// <summary>تحديث الكاش المحلي من السيرفر (عند بدء التطبيق وهو متصل)</summary>
    Task RefreshLocalCacheAsync(CancellationToken ct = default);
}

public class SyncEngineService : ISyncEngineService
{
    private readonly IConfigService _configService;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService _activityLog;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    // JSON serialization options
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles
    };

    public SyncEngineService(
        IConfigService configService,
        IGlobalState globalState,
        IActivityLogService activityLog)
    {
        _configService = configService;
        _globalState = globalState;
        _activityLog = activityLog;
    }

    /// <summary>Always targets SQL Server — never the local SQLite cache used for offline work.</summary>
    private AppDbContext CreateServerContext()
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseSqlServer(_configService.GetConnectionString(), sqlOptions =>
        {
            // RECOVERY FIX: SyncEngine handles its own loop and retries per item.
            // Using EnableRetryOnFailure here just multiplies the wait time and causes the "max retries" error.
            sqlOptions.CommandTimeout(20);
        });

        return new AppDbContext(optionsBuilder.Options, _globalState, _configService);
    }

    public async Task EnqueueAsync(string entityType, string actionType, string tempEntityId, object payload, CancellationToken ct = default)
    {
        try
        {
            using var localDb = new LocalDbContext();
            var item = new SyncQueueItem
            {
                EntityType = entityType,
                ActionType = actionType,
                TempEntityId = tempEntityId,
                PayloadJson = JsonSerializer.Serialize(payload, JsonOptions),
                Timestamp = DateTime.UtcNow,
                Username = _globalState.CurrentUser?.Username ?? "unknown",
                BranchId = _globalState.CurrentBranchId ?? 0
            };

            localDb.SyncQueue.Add(item);
            await localDb.SaveChangesAsync(ct);

            // Update pending count on UI
            _globalState.PendingSyncCount = await GetPendingCountAsync();
            _globalState.FailedSyncCount = await GetFailedCountAsync();

            Log.Information("SyncEngine: Enqueued {Action} for {Entity} (TempId: {TempId})",
                actionType, entityType, tempEntityId);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SyncEngine: Failed to enqueue {Entity}/{Action}", entityType, actionType);
        }
    }

    public async Task<int> GetPendingCountAsync()
    {
        try
        {
            using var localDb = new LocalDbContext();
            return await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount);
        }
        catch
        {
            return 0;
        }
    }

    public async Task<int> GetFailedCountAsync()
    {
        try
        {
            using var localDb = new LocalDbContext();
            return await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount >= SyncConstants.MaxSyncRetryCount);
        }
        catch
        {
            return 0;
        }
    }

    public async Task ProcessSyncQueueAsync(CancellationToken ct = default)
    {
        if (!await _syncLock.WaitAsync(0, ct))
        {
            Log.Information("SyncEngine: Already syncing, skipping...");
            return;
        }

        try
        {
            if (!await _configService.ValidateConnectionAsync(timeoutSeconds: 1))
            {
                Log.Information("SyncEngine: Server unavailable, skipping sync.");
                return;
            }

            // CLOCK SKEW DETECTION: Verify local clock matches the server clock within 5 minutes
            var serverTime = await _configService.GetServerDateTimeAsync();
            if (serverTime.HasValue)
            {
                var diff = (DateTime.UtcNow - serverTime.Value).Duration();
                if (diff.TotalMinutes > 5)
                {
                    Log.Warning("SyncEngine: Clock skew detected. Client (UTC): {ClientTime}, Server (UTC): {ServerTime}. Difference: {Diff} minutes.",
                        DateTime.UtcNow, serverTime.Value, diff.TotalMinutes);

                    WeakReferenceMessenger.Default.Send(new ClockSkewDetectedMessage(diff));
                }
            }

            _globalState.IsSyncing = true;

            using var localDb = new LocalDbContext();
            var pendingItems = await localDb.SyncQueue
                .Where(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount)
                .OrderBy(q => q.Timestamp)
                .ThenBy(q => q.Id)
                .ToListAsync(ct);

            if (pendingItems.Count == 0)
            {
                Log.Information("SyncEngine: No pending items to sync");
                await RefreshLocalCacheAsync(ct);
                return;
            }

            Log.Information("SyncEngine: Starting sync of {Count} pending items...", pendingItems.Count);

            // CRITICAL SYNC FIX: Load persisted idMap from SQLite for cross-run retry support
            // This allows sync to continue after app restarts without losing entity ID mappings
            var idMap = new Dictionary<string, int>();
            var persistedMappingsKeys = new HashSet<string>();
            
            try
            {
                var persistedMappings = await localDb.SyncIdMappings.ToListAsync(ct);
                idMap = persistedMappings.ToDictionary(m => m.TempEntityId, m => m.ServerId);
                persistedMappingsKeys = persistedMappings.Select(m => m.TempEntityId).ToHashSet();
                Log.Information("SyncEngine: Loaded {Count} persisted ID mappings from previous sync runs", idMap.Count);
            }
            catch (Microsoft.Data.Sqlite.SqliteException sqliteEx) when (sqliteEx.Message.Contains("no such table"))
            {
                Log.Warning(sqliteEx, "SyncEngine: SyncIdMappings table does not exist yet. Recreating schema...");
                try
                {
                    await localDb.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""SyncIdMappings"" (
                            ""TempEntityId"" TEXT NOT NULL CONSTRAINT ""PK_SyncIdMappings"" PRIMARY KEY,
                            ""ServerId"" INTEGER NOT NULL,
                            ""EntityType"" TEXT NOT NULL,
                            ""MappedAt"" TEXT NOT NULL
                        );
                        CREATE INDEX IF NOT EXISTS ""IX_SyncIdMappings_EntityType"" ON ""SyncIdMappings"" (""EntityType"");
                    ", ct);
                    Log.Information("SyncEngine: SyncIdMappings table recreated successfully.");
                }
                catch (Exception recreateEx)
                {
                    Log.Error(recreateEx, "SyncEngine: Failed to recreate SyncIdMappings table. Continuing with empty idMap.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load persisted ID mappings. Continuing with empty idMap.");
            }

            int successCount = 0;
            int failCount = 0;

            foreach (var item in pendingItems)
            {
                if (ct.IsCancellationRequested) break;

                try
                {
                    await ProcessSingleItemAsync(item, idMap, ct);
                    item.IsProcessed = true;
                    successCount++;

                    Log.Information("SyncEngine: ✅ Synced {Entity}/{Action} (TempId: {TempId})",
                        item.EntityType, item.ActionType, item.TempEntityId);
                }
                catch (SyncConflictException ex)
                {
                    // تعارض حقيقي في المزامنة — يُبقى في القائمة (IsProcessed=false) حتى يتدخل المستخدم
                    item.RetryCount = SyncConstants.MaxSyncRetryCount;
                    item.IsProcessed = false;
                    item.ErrorMessage = $"⚠️ تعارض بيانات: {ex.Message}";
                    failCount++;

                    Log.Warning("SyncEngine: ⚠️ Concurrency conflict for {Entity} ServerId {ServerId}. Kept in queue for user review.",
                        ex.EntityType, ex.ServerId);

                    await _activityLog.LogActionAsync(
                        "تعارض مزامنة",
                        "SyncEngine",
                        ex.EntityType,
                        ex.Message);
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    // تعارض في التحديث — يُبقى في القائمة (IsProcessed=false) حتى يتدخل المستخدم
                    item.RetryCount = SyncConstants.MaxSyncRetryCount;
                    item.IsProcessed = false;
                    item.ErrorMessage = $"⚠️ {GetArabicErrorMessage(ex)}";
                    failCount++;

                    Log.Warning(ex, "SyncEngine: ⚠️ Concurrency conflict for {Entity} {TempId}. Kept in queue for user review.",
                        item.EntityType, item.TempEntityId);

                    await _activityLog.LogActionAsync(
                        "تعارض مزامنة",
                        "SyncEngine",
                        item.EntityType,
                        $"تعذر مزامنة {item.EntityType} ({item.TempEntityId}): تعارض مع تعديل آخر على السيرفر. يرجى المراجعة يدوياً.");
                }
                catch (OperationCanceledException)
                {
                    Log.Information("SyncEngine: Sync queue processing was canceled.");
                    break;
                }
                catch (Exception ex)
                {
                    item.RetryCount++;
                    item.ErrorMessage = GetArabicErrorMessage(ex);
                    failCount++;

                    Log.Error(ex, "SyncEngine: ❌ Failed to sync {Entity}/{Action} (attempt {Retry})",
                        item.EntityType, item.ActionType, item.RetryCount);

                    if (item.RetryCount >= SyncConstants.MaxSyncRetryCount)
                    {
                        // Mark as processed with failure status so it doesn't block the queue forever
                        item.IsProcessed = true;
                        Log.Warning("SyncEngine: Item {Id} reached max retry limit. Marked as permanently failed to avoid blocking the queue.", item.Id);

                        await _activityLog.LogActionAsync(
                            "فشل مزامنة دائم",
                            "SyncEngine",
                            item.EntityType,
                            $"فشل مزامنة {item.EntityType} ({item.TempEntityId}) بشكل دائم بعد 3 محاولات. الخطأ: {item.ErrorMessage}");
                    }

                    // CRITICAL: Even on failure, persist any NEW idMap entries that were added during
                    // this (partial) attempt so they survive for the next retry run.
                    // E.g. if Enrollment synced OK but Payment failed, we must keep Enrollment's mapping.
                    await PersistNewIdMappingsAsync(localDb, idMap, persistedMappingsKeys, ct);
                    await localDb.SaveChangesAsync(ct);
                    continue;
                }

                // Persist idMap entries for all newly-resolved IDs
                await PersistNewIdMappingsAsync(localDb, idMap, persistedMappingsKeys, ct);
                await localDb.SaveChangesAsync(ct);
            }


            // Clean up old mappings (older than 30 days) to prevent database bloat
            var cutoffDate = DateTime.UtcNow.AddDays(-30);
            var oldMappings = localDb.SyncIdMappings.Where(m => m.MappedAt < cutoffDate).ToList();
            if (oldMappings.Count > 0)
            {
                localDb.SyncIdMappings.RemoveRange(oldMappings);
                await localDb.SaveChangesAsync(ct);
                Log.Information("SyncEngine: Cleaned up {Count} old ID mappings", oldMappings.Count);
            }

            // Clean up processed SyncQueue items (older than 30 days) to prevent unbounded table growth
            var processedCutoff = DateTime.UtcNow.AddDays(-30);
            var oldProcessedItems = localDb.SyncQueue
                .Where(q => q.IsProcessed && q.Timestamp < processedCutoff)
                .ToList();
            if (oldProcessedItems.Count > 0)
            {
                localDb.SyncQueue.RemoveRange(oldProcessedItems);
                await localDb.SaveChangesAsync(ct);
                Log.Information("SyncEngine: Cleaned up {Count} old processed SyncQueue items", oldProcessedItems.Count);
            }

            // Update pending count (exclude permanently failed items)
            var remainingCount = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount, ct);
            _globalState.PendingSyncCount = remainingCount;
            _globalState.FailedSyncCount = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount >= SyncConstants.MaxSyncRetryCount, ct);

            Log.Information("SyncEngine: Sync complete. Success: {Success}, Failed: {Failed}, Remaining: {Remaining}",
                successCount, failCount, remainingCount);

            if (_globalState.IsLocalCacheStale)
            {
                Log.Warning("SyncEngine: Local cache is flagged as stale. Executing recovery cache refresh...");
                var checkPending = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount && q.Timestamp < DateTime.UtcNow.AddMinutes(-1), ct);
                if (checkPending == 0)
                {
                    await RefreshLocalCacheAsync(ct);
                    _globalState.IsLocalCacheStale = false;
                    Log.Information("SyncEngine: Recovery cache refresh completed. Cleared stale flag.");
                }
                else
                {
                    Log.Warning("SyncEngine: Cannot clear stale cache flag because there are pending items older than 1 minute.");
                }
            }
            else if (successCount > 0)
            {
                await _activityLog.LogActionAsync(
                    "مزامنة بيانات",
                    "SyncEngine",
                    "Sync",
                    $"تم ترحيل {successCount} عملية بنجاح للسيرفر المركزي. {(failCount > 0 ? $"فشل {failCount} عملية." : "")}");

                // RECOVERY FIX: Always attempt to refresh cache if at least one item was synced, 
                // to keep the offline dashboard in sync with the online one.
                Log.Information("SyncEngine: Sync successful, refreshing local cache to update dashboard...");
                await RefreshLocalCacheAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SyncEngine: Critical error during sync process");
        }
        finally
        {
            _globalState.IsSyncing = false;
            _syncLock.Release();
        }
    }

    private async Task ProcessSingleItemAsync(SyncQueueItem item, Dictionary<string, int> idMap, CancellationToken ct)
    {
        using var serverContext = CreateServerContext();

        switch (item.EntityType)
        {
            case "Student":
                await SyncStudentAsync(serverContext, item, idMap, ct);
                break;
            case "Enrollment":
                await SyncEnrollmentAsync(serverContext, item, idMap, ct);
                break;
            case "Payment":
                await SyncPaymentAsync(serverContext, item, idMap, ct);
                break;
            case "Expense":
                await SyncExpenseAsync(serverContext, item, idMap, ct);
                break;
            default:
                Log.Warning("SyncEngine: Unknown entity type: {EntityType}", item.EntityType);
                item.IsProcessed = true; // Skip unknown types
                break;
        }
    }

    #region Entity-Specific Sync Methods

    private async Task SyncStudentAsync(AppDbContext ctx, SyncQueueItem item, Dictionary<string, int> idMap, CancellationToken ct)
    {
        if (item.ActionType == "Create")
        {
            var studentData = JsonSerializer.Deserialize<StudentSyncPayload>(item.PayloadJson, JsonOptions);
            if (studentData == null) throw new InvalidOperationException("بيانات الطالب غير صالحة أو تالفة");

            // CRITICAL FIX: Check idMap FIRST to prevent re-processing students already synced
            if (idMap.TryGetValue(item.TempEntityId, out var alreadySyncedId) && alreadySyncedId > 0)
            {
                var stillExists = await ctx.Students.IgnoreQueryFilters().AnyAsync(s => s.Id == alreadySyncedId, ct);
                if (stillExists)
                {
                    Log.Information("SyncEngine: Student already synced via idMap (TempId: {TempId} → ServerId: {ServerId}), skipping Create",
                        item.TempEntityId, alreadySyncedId);
                    return;
                }
            }

            // Check if student already exists (prevent duplicates)
            Student? existing = null;
            if (!string.IsNullOrEmpty(studentData.Code))
            {
                existing = await ctx.Students.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Code == studentData.Code, ct);
            }

            if (existing == null && !string.IsNullOrWhiteSpace(studentData.NormalizedPhone))
            {
                existing = await ctx.Students.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.NormalizedPhone == studentData.NormalizedPhone
                        && s.NormalizedName == studentData.NormalizedName
                        && s.BranchId == studentData.BranchId, ct);
            }

            if (existing != null)
            {
                // Student already exists on server, map the temp ID
                idMap[item.TempEntityId] = existing.Id;
                Log.Information("SyncEngine: Student already exists on server (Id: {Id}), skipping create", existing.Id);
                return;
            }

            var student = new Student
            {
                Name = studentData.Name,
                Phone = studentData.Phone ?? string.Empty,
                ParentPhone = studentData.ParentPhone ?? string.Empty,
                NationalId = studentData.NationalId ?? string.Empty,
                NormalizedName = studentData.NormalizedName ?? string.Empty,
                NormalizedPhone = studentData.NormalizedPhone ?? string.Empty,
                Notes = studentData.Notes,
                BranchId = studentData.BranchId,
                Address = studentData.Address,
                CallCenter = studentData.CallCenter,
                Receptionist = studentData.Receptionist,
                Details = studentData.Details,
                RegistrationDate = studentData.CreatedAt
            };

            // Use the offline-assigned code if it does not conflict on the server. Otherwise, generate a new one.
            if (!string.IsNullOrEmpty(studentData.Code) && 
                !await ctx.Students.IgnoreQueryFilters().AnyAsync(s => s.Code == studentData.Code, ct))
            {
                student.Code = studentData.Code;
            }
            else
            {
                // Concurrency-safe fallback next code generator on server
                var lastCode = await ctx.Students.IgnoreQueryFilters()
                    .Where(s => s.BranchId == student.BranchId)
                    .OrderByDescending(s => s.Id)
                    .Select(s => s.Code)
                    .FirstOrDefaultAsync(ct);

                int nextNum = 1;
                if (!string.IsNullOrEmpty(lastCode) && int.TryParse(lastCode, out int parsed))
                    nextNum = parsed + 1;

                student.Code = nextNum.ToString();
            }

            ctx.Students.Add(student);
            await ctx.SaveChangesAsync(ct);

            idMap[item.TempEntityId] = student.Id;
        }
        else if (item.ActionType == "Update")
        {
            var studentData = JsonSerializer.Deserialize<StudentSyncPayload>(item.PayloadJson, JsonOptions);
            if (studentData == null)
                throw new SyncDependencyException("بيانات تعديل الطالب غير صالحة أو تالفة");

            var serverId = ResolveServerId(item.TempEntityId, idMap, studentData.ServerId);
            if (serverId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف الطالب على السيرفر لتعديله (المعرف المؤقت: {item.TempEntityId})");

            var student = await ctx.Students.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == serverId, ct);
            if (student == null)
                throw new SyncDependencyException($"الطالب رقم {serverId} غير موجود على السيرفر لتعديله");

            // CONFLICT DETECTION: Compare offline RowVersion with server's current RowVersion
            if (studentData.OriginalRowVersion != null && studentData.OriginalRowVersion.Length > 0
                && student.RowVersion != null && student.RowVersion.Length > 0
                && !studentData.OriginalRowVersion.SequenceEqual(student.RowVersion))
            {
                throw new SyncConflictException("Student", serverId,
                    $"تعارض مزامنة: الطالب '{student.Name}' (رقم {serverId}) تم تعديله على السيرفر بواسطة جهاز آخر منذ آخر قراءة أوفلاين. يرجى المراجعة يدوياً.");
            }

            // Apply offline changes to server copy
            student.Name = studentData.Name;
            student.Phone = studentData.Phone ?? student.Phone;
            student.ParentPhone = studentData.ParentPhone ?? student.ParentPhone;
            student.NationalId = studentData.NationalId ?? student.NationalId;
            student.NormalizedName = studentData.NormalizedName;
            student.NormalizedPhone = studentData.NormalizedPhone;
            student.Notes = studentData.Notes;
            student.Address = studentData.Address;
            student.CallCenter = studentData.CallCenter;
            student.Receptionist = studentData.Receptionist;
            student.Details = studentData.Details;
            student.IsDeleted = studentData.IsDeleted;

            await ctx.SaveChangesAsync(ct);
        }
        else if (item.ActionType == "Delete")
        {
            var studentData = JsonSerializer.Deserialize<StudentSyncPayload>(item.PayloadJson, JsonOptions);
            if (studentData == null)
                throw new SyncDependencyException("بيانات حذف الطالب غير صالحة أو تالفة");

            var serverId = ResolveServerId(item.TempEntityId, idMap, studentData.ServerId);
            if (serverId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف الطالب على السيرفر لحذفه (المعرف المؤقت: {item.TempEntityId})");

            var student = await ctx.Students.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == serverId, ct);
            if (student == null)
            {
                Log.Information("SyncEngine: Student {Id} already deleted on server", serverId);
                return;
            }

            ctx.Students.Remove(student);
            await ctx.SaveChangesAsync(ct);
        }
    }

    private async Task SyncEnrollmentAsync(AppDbContext ctx, SyncQueueItem item, Dictionary<string, int> idMap, CancellationToken ct)
    {
        if (item.ActionType == "Create")
        {
            var data = JsonSerializer.Deserialize<EnrollmentSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات إنشاء الاشتراك غير صالحة أو تالفة");

            // CRITICAL FIX: Check idMap FIRST to prevent re-processing enrollments already synced
            if (idMap.TryGetValue($"Enrollment_Temp_{data.TempEnrollmentId}", out var alreadySyncedId) && alreadySyncedId > 0)
            {
                var stillExists = await ctx.Enrollments.IgnoreQueryFilters().AnyAsync(e => e.Id == alreadySyncedId, ct);
                if (stillExists)
                {
                    Log.Information("SyncEngine: Enrollment already synced via idMap (TempId: {TempId} → ServerId: {ServerId}), skipping Create",
                        data.TempEnrollmentId, alreadySyncedId);
                    return;
                }
            }

            // Resolve student ID from temp map, then fall back to known server id for cached students
            var studentId = ResolveServerId($"Student_Temp_{data.TempStudentId}", idMap, 0);
            if (studentId <= 0 && data.StudentServerId > 0)
            {
                var studentExistsOnServer = await ctx.Students.IgnoreQueryFilters()
                    .AnyAsync(s => s.Id == data.StudentServerId && s.BranchId == data.BranchId, ct);
                if (studentExistsOnServer)
                    studentId = data.StudentServerId;
            }
            if (studentId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف الطالب لربط الاشتراك به (المعرف المؤقت للطالب: {data.TempStudentId})");

            // Check for duplicate enrollment
            // P1-3: Dropped !IsArchived — the DB unique index on (StudentId, CourseId) prevents
            // coexistence of two rows for the same pair, and re-enrollment flips IsArchived on the existing row.
            var exists = await ctx.Enrollments.IgnoreQueryFilters()
                .AnyAsync(e => e.StudentId == studentId && e.CourseId == data.CourseId, ct);

            if (exists)
            {
                // CRITICAL: Still need to populate idMap so downstream Payments can resolve
                var existingEnrollment = await ctx.Enrollments.IgnoreQueryFilters()
                    .Include(e => e.Installments)
                    .FirstAsync(e => e.StudentId == studentId && e.CourseId == data.CourseId, ct);
                
                idMap[$"Enrollment_Temp_{data.TempEnrollmentId}"] = existingEnrollment.Id;

                // Map existing installments by SequenceIndex for identity-based matching
                var serverInstallments = existingEnrollment.Installments.OrderBy(i => i.SequenceIndex).ThenBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
                var localInstallments = data.Installments.OrderBy(i => i.SequenceIndex).ThenBy(i => i.DueDate).ToList();
                for (int i = 0; i < Math.Min(serverInstallments.Count, localInstallments.Count); i++)
                {
                    idMap[$"Installment_Temp_{localInstallments[i].Id}"] = serverInstallments[i].Id;
                }

                Log.Information("SyncEngine: Enrollment already exists (Id: {Id}), mapped and skipping", existingEnrollment.Id);
                return;
            }

            var enrollment = new Enrollment
            {
                StudentId = studentId,
                CourseId = data.CourseId,
                TotalAgreedPrice = data.TotalAgreedPrice,
                BranchId = data.BranchId,
                StartDate = data.StartDate,
                StudentSerial = data.StudentSerial,
                Installments = data.Installments.Select((i, idx) => new Installment
                {
                    Amount = i.Amount,
                    OriginalPlannedAmount = i.OriginalPlannedAmount,
                    DueDate = i.DueDate,
                    IsPaid = false, // Always start as false on server; payments sync will mark them paid
                    IsDownPayment = i.IsDownPayment,
                    PaymentMethod = i.PaymentMethod,
                    BranchId = data.BranchId,
                    SequenceIndex = idx
                }).ToList()
            };

            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync(ct);

            // Populate mapping for installments using SequenceIndex for robust alignment
            var savedInstallments = enrollment.Installments.OrderBy(i => i.SequenceIndex).ThenBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
            var localInstsForMapping = data.Installments.OrderBy(i => i.SequenceIndex).ThenBy(i => i.DueDate).ToList();
            for (int i = 0; i < Math.Min(savedInstallments.Count, localInstsForMapping.Count); i++)
            {
                var localId = localInstsForMapping[i].Id;
                var serverId = savedInstallments[i].Id;
                idMap[$"Installment_Temp_{localId}"] = serverId;
            }

            idMap[$"Enrollment_Temp_{data.TempEnrollmentId}"] = enrollment.Id;
        }
        else if (item.ActionType == "Update")
        {
            var data = JsonSerializer.Deserialize<EnrollmentSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات تعديل الاشتراك غير صالحة أو تالفة");

            var enrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, data.ServerId);
            if (enrollmentId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف الاشتراك على السيرفر لتعديله (المعرف المؤقت: {data.TempEnrollmentId})");

            var enrollment = await ctx.Enrollments
                .IgnoreQueryFilters()
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .Include(e => e.Payments)
                .FirstOrDefaultAsync(e => e.Id == enrollmentId, ct);

            if (enrollment == null)
                throw new SyncDependencyException($"الاشتراك رقم {enrollmentId} غير موجود على السيرفر لتعديله");

            // CONFLICT DETECTION: Compare offline RowVersion with server's current RowVersion
            if (data.OriginalRowVersion != null && data.OriginalRowVersion.Length > 0
                && enrollment.RowVersion != null && enrollment.RowVersion.Length > 0
                && !data.OriginalRowVersion.SequenceEqual(enrollment.RowVersion))
            {
                throw new SyncConflictException("Enrollment", enrollmentId,
                    $"تعارض مزامنة: الاشتراك رقم {enrollmentId} تم تعديله على السيرفر بواسطة جهاز آخر منذ آخر قراءة أوفلاين. يرجى المراجعة يدوياً.");
            }

            // Update simple properties
            enrollment.TotalAgreedPrice = data.TotalAgreedPrice;
            enrollment.IsArchived = data.IsArchived;
            enrollment.ArchivedDate = data.ArchivedDate;
            enrollment.ArchivedReason = data.ArchivedReason;
            enrollment.RestorationHistory = data.RestorationHistory;
            enrollment.Grade = data.Grade;

            if (data.Installments != null && data.Installments.Any())
            {
                // Align with the server's paid installments (which are preserved and not deleted)
                var paidInstallments = enrollment.Installments
                    .Where(i => i.IsPaid)
                    .OrderBy(i => i.SequenceIndex)
                    .ThenBy(i => i.DueDate)
                    .ThenBy(i => i.Id)
                    .ToList();
                int k = paidInstallments.Count;

                var unpaidInstallments = enrollment.Installments.Where(i => !i.IsPaid).ToList();
                var paymentsToRelink = unpaidInstallments.SelectMany(i => i.Payments).ToList();
                
                // Break foreign key relationships immediately to prevent DELETE constraint failures
                foreach (var p in paymentsToRelink)
                {
                    p.InstallmentId = null;
                    p.Installment = null;
                }
                
                ctx.Installments.RemoveRange(unpaidInstallments);
                
                var localInstallments = data.Installments.OrderBy(i => i.SequenceIndex).ThenBy(i => i.DueDate).ToList();
                
                var newInstallments = new List<Installment>();
                // Only create the remaining installments that are not already covered by the server's paid ones
                for (int i = k; i < localInstallments.Count; i++)
                {
                    var itemPayload = localInstallments[i];
                    var inst = new Installment
                    {
                        EnrollmentId = enrollment.Id,
                        Amount = Math.Round(itemPayload.Amount, 2),
                        OriginalPlannedAmount = Math.Round(itemPayload.OriginalPlannedAmount ?? itemPayload.Amount, 2),
                        DueDate = itemPayload.DueDate,
                        IsPaid = false,
                        BranchId = enrollment.BranchId,
                        SequenceIndex = itemPayload.SequenceIndex
                    };
                    enrollment.Installments.Add(inst);
                    newInstallments.Add(inst);
                }
                
                // Relink the payments to a valid installment under this enrollment
                var relinkTarget = newInstallments.FirstOrDefault() ?? enrollment.Installments.FirstOrDefault();
                if (paymentsToRelink.Any() && relinkTarget != null)
                {
                    foreach (var p in paymentsToRelink)
                    {
                        p.Installment = relinkTarget;
                        p.EnrollmentId = enrollment.Id;
                    }
                }
                
                await ctx.SaveChangesAsync(ct);
                
                // Map all installments by due date / index to ensure correct temp-to-server ID mapping
                // 1. Map the preserved paid ones
                for (int i = 0; i < Math.Min(k, localInstallments.Count); i++)
                {
                    var localId = localInstallments[i].Id;
                    var serverId = paidInstallments[i].Id;
                    idMap[$"Installment_Temp_{localId}"] = serverId;
                }

                // 2. Map the newly created ones
                var savedInstallments = newInstallments.OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
                int savedIndex = 0;
                for (int i = k; i < localInstallments.Count; i++)
                {
                    if (savedIndex < savedInstallments.Count)
                    {
                        var localId = localInstallments[i].Id;
                        var serverId = savedInstallments[savedIndex++].Id;
                        idMap[$"Installment_Temp_{localId}"] = serverId;
                    }
                }
            }
            else
            {
                await ctx.SaveChangesAsync(ct);
            }

            await RedistributeRemainingBalanceAsync(ctx, enrollment.Id);
        }
    }

    private async Task SyncPaymentAsync(AppDbContext ctx, SyncQueueItem item, Dictionary<string, int> idMap, CancellationToken ct)
    {
        if (item.ActionType == "Create")
        {
            var data = JsonSerializer.Deserialize<PaymentSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات إنشاء الدفعة غير صالحة أو تالفة");

            // CRITICAL FIX: Check idMap FIRST to prevent re-processing payments already synced in a previous run
            // Without this, the loose duplicate detection below could match a DIFFERENT payment of the same amount
            if (idMap.TryGetValue($"Payment_Temp_{data.TempPaymentId}", out var alreadySyncedId) && alreadySyncedId > 0)
            {
                var stillExists = await ctx.Payments.IgnoreQueryFilters().AnyAsync(p => p.Id == alreadySyncedId, ct);
                if (stillExists)
                {
                    Log.Information("SyncEngine: Payment already synced via idMap (TempId: {TempId} → ServerId: {ServerId}), skipping Create",
                        data.TempPaymentId, alreadySyncedId);
                    return;
                }
                // If it doesn't exist anymore (e.g. was deleted), remove stale mapping and proceed
                Log.Warning("SyncEngine: idMap has stale Payment mapping (TempId: {TempId} → ServerId: {ServerId}), payment not found on server. Re-creating.",
                    data.TempPaymentId, alreadySyncedId);
            }

            // Resolve enrollment ID from temp map, then fall back to known server id for cached enrollments
            var enrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, 0);
            if (enrollmentId <= 0 && data.EnrollmentServerId > 0)
            {
                var enrollmentExistsOnServer = await ctx.Enrollments.IgnoreQueryFilters()
                    .AnyAsync(e => e.Id == data.EnrollmentServerId, ct);
                if (enrollmentExistsOnServer)
                    enrollmentId = data.EnrollmentServerId;
            }
            var resolvedEnrollmentId = enrollmentId > 0 ? enrollmentId : data.EnrollmentServerId;
            if (resolvedEnrollmentId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف الاشتراك لربط الدفعة به (المعرف المؤقت للاشتراك: {data.TempEnrollmentId})");

            // CRITICAL SYNC FIX: Verify the enrollment actually exists on the server to prevent FK conflicts
            var enrollmentExists = await ctx.Enrollments.IgnoreQueryFilters().AnyAsync(e => e.Id == resolvedEnrollmentId, ct);
            if (!enrollmentExists)
                throw new SyncDependencyException($"تعذر تحديد معرف الاشتراك لربط الدفعة به (الاشتراك {resolvedEnrollmentId} غير موجود على السيرفر)");

            int? resolvedInstallmentId = null;
            if (data.InstallmentId.HasValue)
            {
                if (idMap.TryGetValue($"Installment_Temp_{data.InstallmentId.Value}", out var serverId))
                {
                    // CRITICAL SYNC FIX: Validate mapped installment ID exists on the server and belongs to the resolved enrollment
                    var exists = await ctx.Installments.AnyAsync(i => i.Id == serverId && i.EnrollmentId == resolvedEnrollmentId, ct);
                    if (exists)
                    {
                        resolvedInstallmentId = serverId;
                    }
                }

                if (!resolvedInstallmentId.HasValue)
                {
                    // Check if the Installment ID already exists on the server (i.e. it was cached from the server)
                    var exists = await ctx.Installments.AnyAsync(i => i.Id == data.InstallmentId.Value && i.EnrollmentId == resolvedEnrollmentId, ct);
                    if (exists)
                    {
                        resolvedInstallmentId = data.InstallmentId.Value;
                    }
                    else
                    {
                        // Fallback matching: find an installment in the resolved enrollment on server
                        var serverInstallments = await ctx.Installments
                            .Where(i => i.EnrollmentId == resolvedEnrollmentId)
                            .OrderBy(i => i.DueDate)
                            .ThenBy(i => i.Id)
                            .ToListAsync(ct);

                        if (serverInstallments.Any())
                        {
                            // Try matching by index of local installment list
                            int localIndex = -1;
                            try
                            {
                                using var localCtx = AppDbContext.CreateSqliteContext();
                                localCtx.SuppressSyncQueue = true;
                                
                                if (int.TryParse(data.TempEnrollmentId, out int localEnrollmentId))
                                {
                                    var localInstallments = await localCtx.Installments
                                        .Where(i => i.EnrollmentId == localEnrollmentId)
                                        .OrderBy(i => i.DueDate)
                                        .ThenBy(i => i.Id)
                                        .ToListAsync(ct);

                                    localIndex = localInstallments.FindIndex(i => i.Id == data.InstallmentId.Value);
                                }
                            }
                            catch (Exception ex)
                            {
                                Log.Warning(ex, "SyncEngine: Failed to fetch local installments for index matching");
                            }

                            if (localIndex >= 0 && localIndex < serverInstallments.Count)
                            {
                                resolvedInstallmentId = serverInstallments[localIndex].Id;
                            }
                            else
                            {
                                // Fallback: Try matching by SequenceIndex if available
                                var matchBySeq = serverInstallments.FirstOrDefault(si => si.SequenceIndex == localIndex && localIndex >= 0);
                                if (matchBySeq != null)
                                {
                                    resolvedInstallmentId = matchBySeq.Id;
                                }
                                else
                                {
                                    var firstUnpaid = serverInstallments.FirstOrDefault(i => !i.IsPaid);
                                    resolvedInstallmentId = firstUnpaid?.Id ?? serverInstallments.First().Id;
                                }
                            }
                        }
                    }
                }
            }

            // Check duplicate by ReceiptNumber or by Enrollment, Amount, and Date tolerance to prevent duplicate payments on sync
            Payment? existing = null;
            if (!string.IsNullOrEmpty(data.ReceiptNumber))
            {
                if (!data.ReceiptNumber.Contains("TEMP") && !data.ReceiptNumber.Contains("PENDING"))
                {
                    existing = await ctx.Payments.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(p => p.ReceiptNumber == data.ReceiptNumber, ct);
                }
                else
                {
                    // For TEMP/PENDING receipts, check if a payment with the same temp receipt token exists in the Note.
                    // This is 100% accurate and avoids the false duplicate matches caused by date-tolerance windows.
                    var syncToken = $"[Sync: {data.ReceiptNumber}]";
                    existing = await ctx.Payments.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(p => p.EnrollmentId == resolvedEnrollmentId
                            && p.Note != null
                            && p.Note.Contains(syncToken), ct);
                }
            }
            else
            {
                // Fallback ONLY when there is no receipt number
                var startDate = data.PaymentDate.AddSeconds(-3);
                var endDate = data.PaymentDate.AddSeconds(3);
                existing = await ctx.Payments.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(p => p.EnrollmentId == resolvedEnrollmentId 
                        && p.Amount == data.Amount 
                        && p.PaymentDate >= startDate
                        && p.PaymentDate <= endDate
                        && p.Method == data.Method, ct);
            }

            if (existing != null)
            {
                idMap[$"Payment_Temp_{data.TempPaymentId}"] = existing.Id;
                Log.Information("SyncEngine: Payment duplicate detected - skipping Create. " +
                    "TempPaymentId: {TempId}, MatchedServerId: {ServerId}, " +
                    "Amount: {Amount}, EnrollmentId: {EnrollmentId}, " +
                    "OfflineDate: {OfflineDate}, ServerDate: {ServerDate}, " +
                    "Receipt: {Receipt}",
                    data.TempPaymentId, existing.Id,
                    data.Amount, resolvedEnrollmentId,
                    data.PaymentDate, existing.PaymentDate,
                    data.ReceiptNumber);
                return;
            }

            Log.Information("SyncEngine: Creating new payment on server. " +
                "TempPaymentId: {TempId}, Amount: {Amount}, EnrollmentId: {EnrollmentId}, " +
                "InstallmentId: {InstallmentId}, Date: {Date}, Receipt: {Receipt}",
                data.TempPaymentId, data.Amount, resolvedEnrollmentId,
                resolvedInstallmentId, data.PaymentDate, data.ReceiptNumber);

            // CRITICAL SYNC FIX: Generate server-side receipt number for TEMP receipts.
            // TEMP receipts use local SQLite IDs which don't exist on the server, causing conflicts.
            // Only use the original receipt number if it's not a TEMP/PENDING receipt.
            string serverReceiptNumber;
            int nextNum = 1;
            if (!string.IsNullOrEmpty(data.ReceiptNumber) && !data.ReceiptNumber.Contains("TEMP") && !data.ReceiptNumber.Contains("PENDING"))
            {
                serverReceiptNumber = data.ReceiptNumber;
                var parts = serverReceiptNumber.Split('-');
                if (parts.Length >= 3 && int.TryParse(parts[2], out int parsed))
                {
                    nextNum = parsed;
                }
            }
            else
            {
                // Generate proper server-side receipt number using server sequence
                string receiptPrefix = $"REC-{DateTime.Now.Year}-";
                var lastReceipt = await ctx.Payments.IgnoreQueryFilters()
                    .Where(p => p.ReceiptNumber != null && p.ReceiptNumber.StartsWith(receiptPrefix))
                    .OrderByDescending(p => p.Id)
                    .Select(p => p.ReceiptNumber)
                    .FirstOrDefaultAsync(ct);

                if (!string.IsNullOrEmpty(lastReceipt))
                {
                    var parts = lastReceipt.Split('-');
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int parsed))
                        nextNum = parsed + 1;
                }

                serverReceiptNumber = $"REC-{DateTime.Now.Year}-{nextNum:D5}";
            }

            // Append the unique offline receipt number as a sync token in the note so we can trace/deduplicate it reliably.
            string finalNote = data.Note ?? "";
            if (!string.IsNullOrEmpty(data.ReceiptNumber))
            {
                string syncToken = $"[Sync: {data.ReceiptNumber}]";
                finalNote = string.IsNullOrEmpty(finalNote) ? syncToken : $"{finalNote} {syncToken}";
            }

            var payment = new Payment
            {
                Amount = data.Amount,
                PaymentDate = data.PaymentDate,
                Method = data.Method,
                Note = finalNote,
                BranchId = data.BranchId,
                EnrollmentId = resolvedEnrollmentId,
                InstallmentId = resolvedInstallmentId,
                UserId = data.UserId,
                ReceiptNumber = serverReceiptNumber
            };

            ctx.Payments.Add(payment);

            int attempts = 0;
            bool saved = false;
            while (!saved && attempts < 15)
            {
                attempts++;
                try
                {
                    await ctx.SaveChangesAsync(ct);
                    saved = true;
                }
                catch (DbUpdateException dbEx) when (dbEx.InnerException is Microsoft.Data.SqlClient.SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
                {
                    Log.Warning("SyncEngine: Duplicate receipt number detected: {Receipt}. Checking for match on server...", serverReceiptNumber);
                    
                    // Check if the existing payment with this receipt number matches our payment
                    var existingPayment = await ctx.Payments.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(p => p.ReceiptNumber == serverReceiptNumber, ct);
                    
                    if (existingPayment != null && existingPayment.EnrollmentId == resolvedEnrollmentId && Math.Abs(existingPayment.Amount - data.Amount) < 0.01m)
                    {
                        payment = existingPayment;
                        idMap[$"Payment_Temp_{data.TempPaymentId}"] = existingPayment.Id;
                        Log.Information("SyncEngine: Payment with receipt {Receipt} already exists on server and matches. Mapped to Id {Id}.", serverReceiptNumber, existingPayment.Id);
                        saved = true;
                        break;
                    }
                    
                    // Otherwise, the receipt number is taken by a different payment. Try the next number.
                    nextNum++;
                    serverReceiptNumber = $"REC-{DateTime.Now.Year}-{nextNum:D5}";
                    payment.ReceiptNumber = serverReceiptNumber;
                    
                    // Detach the previously failed entity state so we can retry saving
                    ctx.Entry(payment).State = EntityState.Detached;
                    ctx.Payments.Add(payment);
                }
            }

            if (!saved)
            {
                throw new Exception($"Failed to save payment with receipt {serverReceiptNumber} after 15 attempts due to duplicate key conflicts.");
            }

            // Recalculate server-side installment states (IsPaid, AllocatedAmount)
            await RedistributeRemainingBalanceAsync(ctx, resolvedEnrollmentId);

            idMap[$"Payment_Temp_{data.TempPaymentId}"] = payment.Id;

            Log.Information("SyncEngine: ✅ Payment synced successfully. " +
                "TempPaymentId: {TempId} → ServerId: {ServerId}, " +
                "Receipt: {Receipt}, Amount: {Amount}, EnrollmentId: {EnrollmentId}",
                data.TempPaymentId, payment.Id,
                payment.ReceiptNumber, payment.Amount, resolvedEnrollmentId);
        }
        else if (item.ActionType == "Update")
        {
            var data = JsonSerializer.Deserialize<PaymentSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات تعديل الدفعة غير صالحة أو تالفة");

            var paymentId = ResolveServerId(item.TempEntityId, idMap, data.ServerId);
            string syncToken = !string.IsNullOrEmpty(data.ReceiptNumber) ? $"[Sync: {data.ReceiptNumber}]" : "";

            Payment? payment = null;

            // Primary lookup: by resolved ID
            if (paymentId > 0)
            {
                payment = await ctx.Payments
                    .Include(p => p.Installment)
                    .FirstOrDefaultAsync(p => p.Id == paymentId, ct);
            }

            // Fallback: search by receipt number (handles lost idMap between retry runs)
            if (payment == null && !string.IsNullOrEmpty(data.ReceiptNumber) 
                && !data.ReceiptNumber.Contains("TEMP") && !data.ReceiptNumber.Contains("PENDING"))
            {
                payment = await ctx.Payments
                    .Include(p => p.Installment)
                    .FirstOrDefaultAsync(p => p.ReceiptNumber == data.ReceiptNumber, ct);
                
                if (payment != null)
                    Log.Information("SyncEngine: Payment found by receipt number fallback: {Receipt}", data.ReceiptNumber);
            }

            // Fallback: search by temp receipt token in Note (handles lost idMap between retry runs for TEMP receipts)
            if (payment == null && !string.IsNullOrEmpty(data.ReceiptNumber) && (data.ReceiptNumber.Contains("TEMP") || data.ReceiptNumber.Contains("PENDING")))
            {
                var resolvedEnrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, data.EnrollmentServerId);
                if (resolvedEnrollmentId > 0)
                {
                    payment = await ctx.Payments
                        .Include(p => p.Installment)
                        .FirstOrDefaultAsync(p => p.EnrollmentId == resolvedEnrollmentId
                            && p.Note != null
                            && p.Note.Contains(syncToken), ct);

                    if (payment != null)
                    {
                        Log.Information("SyncEngine: Payment found by temp receipt token fallback: {Receipt}", data.ReceiptNumber);
                        idMap[$"Payment_Temp_{data.TempPaymentId}"] = payment.Id;
                    }
                }
            }

            // Fallback: search by enrollment + amount + date (for payments without receipt or legacy items)
            if (payment == null && data.EnrollmentServerId > 0)
            {
                var resolvedEnrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, data.EnrollmentServerId);
                if (resolvedEnrollmentId > 0)
                {
                    var startDate = data.PaymentDate.AddMinutes(-2);
                    var endDate = data.PaymentDate.AddMinutes(2);
                    payment = await ctx.Payments
                        .Include(p => p.Installment)
                        .FirstOrDefaultAsync(p => p.EnrollmentId == resolvedEnrollmentId
                            && p.Amount == data.Amount
                            && p.PaymentDate >= startDate
                            && p.PaymentDate <= endDate, ct);
                    
                    if (payment != null)
                        Log.Information("SyncEngine: Payment found by enrollment+amount+date fallback");
                }
            }

            if (payment == null)
            {
                // CRITICAL SYNC FIX: Check if this Update item is for a TEMP receipt that was already synced via Create
                // If the Create succeeded, this Update is redundant (likely from the old double-save bug)
                // Skip gracefully instead of failing
                if (!string.IsNullOrEmpty(data.ReceiptNumber) && (data.ReceiptNumber.Contains("TEMP") || data.ReceiptNumber.Contains("PENDING")))
                {
                    var resolvedEnrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, data.EnrollmentServerId);
                    if (resolvedEnrollmentId > 0)
                    {
                        var recentlyCreated = await ctx.Payments
                            .IgnoreQueryFilters()
                            .Where(p => p.EnrollmentId == resolvedEnrollmentId
                                && p.Note != null
                                && p.Note.Contains(syncToken))
                            .FirstOrDefaultAsync(ct);

                        if (recentlyCreated != null)
                        {
                            Log.Information("SyncEngine: Skipping redundant Payment/Update for TEMP receipt - payment already synced via Create (ServerId: {ServerId})", recentlyCreated.Id);
                            idMap[$"Payment_Temp_{data.TempPaymentId}"] = recentlyCreated.Id;
                            return;
                        }
                    }
                }

                // RESILIENCE: If this update is a no-op (not voiding, just a relink from installment rescheduling),
                // skip it gracefully instead of blocking the queue
                if (!data.IsVoided && string.IsNullOrEmpty(data.VoidReason))
                {
                    Log.Warning("SyncEngine: تخطي تعديل دفعة غير موجودة (لا يوجد تغيير جوهري) - المعرف المؤقت: {TempId}", item.TempEntityId);
                    return;
                }

                // Last resort: search by enrollment + amount + date across ALL enrollments
                if (data.EnrollmentServerId > 0)
                {
                    var fallbackEnrollmentId = ResolveServerId($"Enrollment_Temp_{data.TempEnrollmentId}", idMap, data.EnrollmentServerId);
                    if (fallbackEnrollmentId > 0)
                    {
                        // SYNC FIX: Tightened from ±5 minutes to ±2 minutes to reduce risk of
                        // matching the wrong payment during void operations
                        var startDate = data.PaymentDate.AddMinutes(-2);
                        var endDate = data.PaymentDate.AddMinutes(2);
                        var fallbackPayment = await ctx.Payments
                            .IgnoreQueryFilters()
                            .FirstOrDefaultAsync(p => p.EnrollmentId == fallbackEnrollmentId
                                && p.Amount == data.Amount
                                && p.PaymentDate >= startDate
                                && p.PaymentDate <= endDate
                                && p.Method == data.Method, ct);
                        if (fallbackPayment != null)
                        {
                            Log.Information("SyncEngine: Found payment via last-resort enrollment+amount+date lookup (Id: {Id})", fallbackPayment.Id);
                            payment = fallbackPayment;
                            idMap[$"Payment_Temp_{data.TempPaymentId}"] = fallbackPayment.Id;
                        }
                    }
                }

                if (payment == null)
                    throw new SyncDependencyException($"تعذر العثور على الدفعة على السيرفر لتعديلها (المعرف المؤقت: {item.TempEntityId})");
            }

            // CONFLICT DETECTION: Compare offline RowVersion with server's current RowVersion
            if (data.OriginalRowVersion != null && data.OriginalRowVersion.Length > 0
                && payment.RowVersion != null && payment.RowVersion.Length > 0
                && !data.OriginalRowVersion.SequenceEqual(payment.RowVersion))
            {
                throw new SyncConflictException("Payment", payment.Id,
                    $"تعارض مزامنة: الدفعة رقم {payment.Id} تم تعديلها على السيرفر بواسطة جهاز آخر منذ آخر قراءة أوفلاين. يرجى المراجعة يدوياً.");
            }

            payment.IsVoided = data.IsVoided;
            payment.VoidedAt = data.VoidedAt;
            payment.VoidedByUserId = data.VoidedByUserId;
            payment.VoidReason = data.VoidReason;

            // Preserve the unique sync token in the note if it exists
            string newNote = data.Note ?? "";
            if (!string.IsNullOrEmpty(syncToken) && !newNote.Contains(syncToken))
            {
                newNote = string.IsNullOrEmpty(newNote)
                    ? syncToken
                    : $"{newNote} {syncToken}";
            }
            payment.Note = newNote;

            // CRITICAL SYNC FIX: Only update receipt number if the new value is a real server receipt.
            // TEMP-xxxx receipts use local SQLite IDs which cause duplicate key violations on the server.
            if (!string.IsNullOrEmpty(data.ReceiptNumber)
                && !data.ReceiptNumber.Contains("TEMP")
                && !data.ReceiptNumber.Contains("PENDING"))
            {
                payment.ReceiptNumber = data.ReceiptNumber;
            }

            await ctx.SaveChangesAsync(ct);

            var enrollmentIdToUpdate = payment.Installment?.EnrollmentId ?? payment.EnrollmentId;
            if (enrollmentIdToUpdate > 0)
            {
                await RedistributeRemainingBalanceAsync(ctx, enrollmentIdToUpdate);
            }
        }
    }

    private async Task SyncExpenseAsync(AppDbContext ctx, SyncQueueItem item, Dictionary<string, int> idMap, CancellationToken ct)
    {
        if (item.ActionType == "Create")
        {
            var data = JsonSerializer.Deserialize<ExpenseSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات إنشاء المصروف/الإيراد غير صالحة أو تالفة");

            // CRITICAL FIX: Check idMap FIRST to prevent re-processing expenses already synced
            if (idMap.TryGetValue(item.TempEntityId, out var alreadySyncedId) && alreadySyncedId > 0)
            {
                var stillExists = await ctx.Expenses.IgnoreQueryFilters().AnyAsync(e => e.Id == alreadySyncedId, ct);
                if (stillExists)
                {
                    Log.Information("SyncEngine: Expense already synced via idMap (TempId: {TempId} → ServerId: {ServerId}), skipping Create",
                        item.TempEntityId, alreadySyncedId);
                    return;
                }
            }

            // CRITICAL FIX: Tightened from ±1 minute to ±3 seconds.
            // The 1-minute window was causing false-positive duplicate detection:
            // If a user recorded 2 identical expenses offline within 1 minute,
            // the second expense would match the first one and get silently SKIPPED.
            // 3 seconds is enough to catch genuine retries while keeping separate expenses.
            var startDate = data.Date.AddSeconds(-3);
            var endDate = data.Date.AddSeconds(3);
            var existing = await ctx.Expenses.IgnoreQueryFilters()
                .FirstOrDefaultAsync(e => e.Title == data.Title
                    && e.Amount == data.Amount
                    && e.BranchId == data.BranchId
                    && e.IsIncome == data.IsIncome
                    && e.Date >= startDate
                    && e.Date <= endDate, ct);

            if (existing != null)
            {
                idMap[item.TempEntityId] = existing.Id;
                Log.Information("SyncEngine: Expense already exists on server (Id: {Id}), mapping and skipping", existing.Id);
                return;
            }

            var expense = new Expense
            {
                Title = data.Title,
                Amount = data.Amount,
                Date = data.Date,
                Method = data.Method,
                IsIncome = data.IsIncome,
                Description = data.Description,
                BranchId = data.BranchId,
                UserId = data.UserId,
                CourseId = data.CourseId
            };

            ctx.Expenses.Add(expense);
            await ctx.SaveChangesAsync(ct);
            idMap[item.TempEntityId] = expense.Id;
        }
        else if (item.ActionType == "Update")
        {
            var data = JsonSerializer.Deserialize<ExpenseSyncPayload>(item.PayloadJson, JsonOptions);
            if (data == null)
                throw new SyncDependencyException("بيانات تعديل المصروف/الإيراد غير صالحة أو تالفة");

            var expenseId = ResolveServerId(item.TempEntityId, idMap, data.ServerId);
            if (expenseId <= 0)
                throw new SyncDependencyException($"تعذر تحديد معرف المصروف/الإيراد على السيرفر لتعديله (المعرف المؤقت: {item.TempEntityId})");

            var expense = await ctx.Expenses.FirstOrDefaultAsync(e => e.Id == expenseId, ct);
            if (expense == null)
                throw new SyncDependencyException($"المصروف/الإيراد رقم {expenseId} غير موجود على السيرفر لتعديله");

            expense.Title = data.Title;
            expense.Amount = data.Amount;
            expense.Date = data.Date;
            expense.Method = data.Method;
            expense.IsIncome = data.IsIncome;
            expense.Description = data.Description;
            expense.IsVoided = data.IsVoided;
            expense.VoidedAt = data.VoidedAt;
            expense.VoidedByUserId = data.VoidedByUserId;
            expense.VoidReason = data.VoidReason;

            await ctx.SaveChangesAsync(ct);
        }
    }

    private async Task RedistributeRemainingBalanceAsync(AppDbContext context, int enrollmentId)
    {
        var enrollment = await context.Enrollments
            .IgnoreQueryFilters()
            .Include(e => e.Installments)
                .ThenInclude(i => i.Payments)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId);

        if (enrollment == null) return;
        
        // CRITICAL FIX: Must use IgnoreQueryFilters() here because the enrollment was loaded with
        // IgnoreQueryFilters() above. Without it, the BranchId query filter could exclude payments,
        // making totalPaid lower than actual and causing installments to be incorrectly marked as unpaid.
        decimal totalPaid = await context.Payments
            .IgnoreQueryFilters()
            .Where(p => !p.IsVoided && p.EnrollmentId == enrollmentId)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        Log.Information("SyncEngine: Redistribute for EnrollmentId {EnrollmentId} - TotalPaid: {TotalPaid}, TotalAgreed: {TotalAgreed}, Installments: {Count}",
            enrollmentId, totalPaid, enrollment.TotalAgreedPrice, enrollment.Installments.Count);

        RedistributeInternalAsync(context, enrollment, totalPaid);
        await context.SaveChangesAsync();

        var paidCount = enrollment.Installments.Count(i => i.IsPaid);
        Log.Information("SyncEngine: Redistribute complete for EnrollmentId {EnrollmentId} - PaidInstallments: {Paid}/{Total}",
            enrollmentId, paidCount, enrollment.Installments.Count);
    }

    private void RedistributeInternalAsync(AppDbContext context, Enrollment enrollment, decimal totalPaid)
    {
        FinancialCalculator.Redistribute(enrollment, totalPaid, autoAdjustDrift: false);
    }

    #endregion

    #region Local Cache Refresh

    public async Task RefreshLocalCacheAsync(CancellationToken ct = default)
    {
        if (!_globalState.IsConnected) return;

        try
        {
            using var serverCtx = CreateServerContext();
            using var localDb = new LocalDbContext();

            // 1. Only refresh cache if the sync queue has no pending items to prevent overwriting unsynced offline edits
            // RECOVERY FIX: Allow refresh if pending items are very recent (last 1 min) to allow dashboard to update
            // after successful sync even if new items were just added.
            var oneMinuteAgo = DateTime.UtcNow.AddMinutes(-1);
            var pendingCount = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount && q.Timestamp < oneMinuteAgo, ct);
            if (pendingCount > 0)
            {
                Log.Warning("SyncEngine: Cannot refresh local cache because there are {Count} pending items in the sync queue that are older than 1 minute", pendingCount);
                return;
            }

            // Retrieve data from server with individual error handling
            List<Branch> branchesList = new();
            List<User> usersList = new();
            List<PrintingConfig> printingConfigsList = new();
            List<MessageTemplate> templatesList = new();
            List<Course> coursesList = new();
            List<Student> studentsList = new();
            List<Enrollment> enrollmentsList = new();
            List<Installment> installmentsList = new();
            List<Payment> paymentsList = new();
            List<Expense> expensesList = new();
            List<Subject> subjectsList = new();
            List<EnrollmentSubjectGrade> enrollmentSubjectGradesList = new();

            // 1. Branches
            try
            {
                branchesList = await serverCtx.Branches.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
                Log.Information("SyncEngine: Loaded {Count} branches from server", branchesList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load branches from server");
                throw;
            }

            // 2. Users (active only)
            try
            {
                usersList = await serverCtx.Users.IgnoreQueryFilters().AsNoTracking().Where(u => !u.IsDeleted).ToListAsync(ct);
                Log.Information("SyncEngine: Loaded {Count} users from server", usersList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load users from server");
                throw;
            }

            // 3. PrintingConfigs
            try
            {
                printingConfigsList = await serverCtx.PrintingConfigs.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
                Log.Information("SyncEngine: Loaded {Count} printing configs from server", printingConfigsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load printing configs from server");
                throw;
            }

            // 4. MessageTemplates
            try
            {
                templatesList = await serverCtx.MessageTemplates.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
                Log.Information("SyncEngine: Loaded {Count} message templates from server", templatesList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load message templates from server");
                throw;
            }

            // 5. Courses (filtered by branch if branch is set)
            try
            {
                var coursesQuery = serverCtx.Courses.IgnoreQueryFilters().AsNoTracking();
                if (_globalState.CurrentBranchId.HasValue)
                {
                    var bid = _globalState.CurrentBranchId.Value;
                    coursesQuery = coursesQuery.Where(c => c.BranchId == bid);
                }
                coursesList = await coursesQuery.ToListAsync(ct);

                // CRITICAL FIX: Convert any Double values to Decimal for Courses
                foreach (var course in coursesList)
                {
                    if (course.DefaultPrice != null && course.DefaultPrice.GetType() == typeof(double))
                        course.DefaultPrice = Convert.ToDecimal(course.DefaultPrice);
                }
                Log.Information("SyncEngine: Loaded {Count} courses from server", coursesList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load courses from server");
                throw;
            }

            // 6. Students (filtered by branch if branch is set)
            try
            {
                var studentsQuery = serverCtx.Students.IgnoreQueryFilters().AsNoTracking().Where(s => !s.IsDeleted);
                if (_globalState.CurrentBranchId.HasValue)
                {
                    var bid = _globalState.CurrentBranchId.Value;
                    studentsQuery = studentsQuery.Where(s => s.BranchId == bid);
                }
                studentsList = await studentsQuery.ToListAsync(ct);
                Log.Information("SyncEngine: Loaded {Count} students from server", studentsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load students from server");
                throw;
            }

            // 7. Enrollments
            try
            {
                var studentIds = studentsList.Select(s => s.Id).ToList();
                enrollmentsList = await serverCtx.Enrollments.IgnoreQueryFilters().AsNoTracking()
                    .Where(e => studentIds.Contains(e.StudentId))
                    .ToListAsync(ct);

                // CRITICAL FIX: Convert any Double values to Decimal for Enrollments
                foreach (var enrollment in enrollmentsList)
                {
                    if (enrollment.TotalAgreedPrice != null && enrollment.TotalAgreedPrice.GetType() == typeof(double))
                        enrollment.TotalAgreedPrice = Convert.ToDecimal(enrollment.TotalAgreedPrice);
                }
                Log.Information("SyncEngine: Loaded {Count} enrollments from server", enrollmentsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load enrollments from server");
                throw;
            }

            // 8. Installments
            try
            {
                var enrollmentIds = enrollmentsList.Select(e => e.Id).ToList();
                installmentsList = await serverCtx.Installments.IgnoreQueryFilters().AsNoTracking()
                    .Where(i => enrollmentIds.Contains(i.EnrollmentId))
                    .ToListAsync(ct);

                // CRITICAL FIX: Convert any Double values to Decimal for Installments
                foreach (var installment in installmentsList)
                {
                    if (installment.Amount != null && installment.Amount.GetType() == typeof(double))
                        installment.Amount = Convert.ToDecimal(installment.Amount);
                    if (installment.OriginalPlannedAmount != null && installment.OriginalPlannedAmount.GetType() == typeof(double))
                        installment.OriginalPlannedAmount = Convert.ToDecimal(installment.OriginalPlannedAmount);
                    if (installment.PenaltyAmount != null && installment.PenaltyAmount.GetType() == typeof(double))
                        installment.PenaltyAmount = Convert.ToDecimal(installment.PenaltyAmount);
                }
                Log.Information("SyncEngine: Loaded {Count} installments from server", installmentsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load installments from server");
                throw;
            }

            // 9. Payments
            try
            {
                var enrollmentIds = enrollmentsList.Select(e => e.Id).ToList();
                paymentsList = await serverCtx.Payments.IgnoreQueryFilters().AsNoTracking()
                    .Where(p => enrollmentIds.Contains(p.EnrollmentId))
                    .ToListAsync(ct);

                // CRITICAL FIX: Convert any Double values to Decimal to prevent SQLite casting errors
                // SQL Server may return Double for some financial calculations, but SQLite expects Decimal
                foreach (var payment in paymentsList)
                {
                    if (payment.Amount != null && payment.Amount.GetType() == typeof(double))
                        payment.Amount = Convert.ToDecimal(payment.Amount);
                }
                Log.Information("SyncEngine: Loaded {Count} payments from server", paymentsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load payments from server");
                throw;
            }

            // 10. Expenses
            try
            {
                var expensesQuery = serverCtx.Expenses.IgnoreQueryFilters().AsNoTracking().Where(e => !e.IsVoided);
                if (_globalState.CurrentBranchId.HasValue)
                {
                    var bid = _globalState.CurrentBranchId.Value;
                    expensesQuery = expensesQuery.Where(e => e.BranchId == bid);
                }
                expensesList = await expensesQuery.ToListAsync(ct);

                // CRITICAL FIX: Convert any Double values to Decimal for Expenses
                foreach (var expense in expensesList)
                {
                    if (expense.Amount != null && expense.Amount.GetType() == typeof(double))
                        expense.Amount = Convert.ToDecimal(expense.Amount);
                }
                Log.Information("SyncEngine: Loaded {Count} expenses from server", expensesList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load expenses from server");
                throw;
            }

            // 11. Subjects (child of Course)
            try
            {
                var courseIds = coursesList.Select(c => c.Id).ToList();
                if (courseIds.Count == 0)
                {
                    subjectsList = new List<Subject>();
                }
                else
                {
                    var conn = serverCtx.Database.GetDbConnection();
                    bool opened = false;
                    if (conn.State != System.Data.ConnectionState.Open)
                    {
                        await conn.OpenAsync(ct);
                        opened = true;
                    }
                    try
                    {
                        using var cmd = conn.CreateCommand();
                        var courseIdsStr = string.Join(",", courseIds);
                        cmd.CommandText = $"SELECT [Id], [Name], [CourseId], [MaxGrade] FROM [Subjects] WHERE [CourseId] IN ({courseIdsStr})";
                        using var reader = await cmd.ExecuteReaderAsync(ct);
                        subjectsList = new List<Subject>();
                        while (await reader.ReadAsync(ct))
                        {
                            subjectsList.Add(new Subject
                            {
                                Id = reader.GetInt32(0),
                                Name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                                CourseId = reader.GetInt32(2),
                                MaxGrade = reader.IsDBNull(3) ? 0m : Convert.ToDecimal(reader.GetValue(3))
                            });
                        }
                    }
                    finally
                    {
                        if (opened) await conn.CloseAsync();
                    }
                }
                Log.Information("SyncEngine: Loaded {Count} subjects from server via ADO.NET", subjectsList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load subjects from server");
                // Don't throw - allow partial cache refresh to continue
                subjectsList = new List<Subject>();
            }

            // 12. EnrollmentSubjectGrades (child of Enrollment and Subject)
            try
            {
                var enrollmentIds = enrollmentsList.Select(e => e.Id).ToList();
                if (enrollmentIds.Count == 0)
                {
                    enrollmentSubjectGradesList = new List<EnrollmentSubjectGrade>();
                }
                else
                {
                    var conn = serverCtx.Database.GetDbConnection();
                    bool opened = false;
                    if (conn.State != System.Data.ConnectionState.Open)
                    {
                        await conn.OpenAsync(ct);
                        opened = true;
                    }
                    try
                    {
                        using var cmd = conn.CreateCommand();
                        enrollmentSubjectGradesList = new List<EnrollmentSubjectGrade>();
                        const int batchSize = 1000;
                        for (int i = 0; i < enrollmentIds.Count; i += batchSize)
                        {
                            var batchIds = enrollmentIds.Skip(i).Take(batchSize).ToList();
                            var enrollmentIdsStr = string.Join(",", batchIds);
                            cmd.CommandText = $"SELECT [Id], [EnrollmentId], [SubjectId], [GradeValue] FROM [EnrollmentSubjectGrades] WHERE [EnrollmentId] IN ({enrollmentIdsStr})";
                            using var reader = await cmd.ExecuteReaderAsync(ct);
                            while (await reader.ReadAsync(ct))
                            {
                                enrollmentSubjectGradesList.Add(new EnrollmentSubjectGrade
                                {
                                    Id = reader.GetInt32(0),
                                    EnrollmentId = reader.GetInt32(1),
                                    SubjectId = reader.GetInt32(2),
                                    GradeValue = reader.IsDBNull(3) ? 0m : Convert.ToDecimal(reader.GetValue(3))
                                });
                            }
                        }
                    }
                    finally
                    {
                        if (opened) await conn.CloseAsync();
                    }
                }
                Log.Information("SyncEngine: Loaded {Count} enrollment subject grades from server via ADO.NET", enrollmentSubjectGradesList.Count);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "SyncEngine: Failed to load enrollment subject grades from server");
                throw;
            }

            // Populate the relational SQLite tables (with sync queue suppressed to prevent re-queuing)
            using var localAppDb = AppDbContext.CreateSqliteContext();
            localAppDb.SuppressSyncQueue = true;
            await localAppDb.Database.EnsureCreatedAsync(ct);
            
            var connection = localAppDb.Database.GetDbConnection() as Microsoft.Data.Sqlite.SqliteConnection;
            if (connection != null)
            {
                if (connection.State != System.Data.ConnectionState.Open)
                    await connection.OpenAsync(ct);
                LocalDbContext.ApplyPragmaSettings(connection);
            }

            // Disable foreign key constraints temporarily during bulk reload - MUST be done outside transaction
            await localAppDb.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;", ct);

            using (var transaction = await localAppDb.Database.BeginTransactionAsync(ct))
            {
                try
                {
                    // Clear tables (child tables first to avoid FK constraint violations)
                    // CRITICAL SYNC FIX: Do NOT delete SyncIdMappings - they are in LocalDbContext, not AppDbContext
                    // SyncIdMappings are stored in the sync queue database (offline_cache.db) separately
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM EnrollmentSubjectGrades;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Subjects;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Payments;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Installments;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Enrollments;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Students;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Courses;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Expenses;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Users;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM Branches;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM PrintingConfigs;", ct);
                    await localAppDb.Database.ExecuteSqlRawAsync("DELETE FROM MessageTemplates;", ct);
                    
                    // Add ranges (parent tables first)
                    localAppDb.Branches.AddRange(branchesList);
                    localAppDb.Users.AddRange(usersList);
                    localAppDb.PrintingConfigs.AddRange(printingConfigsList);
                    localAppDb.MessageTemplates.AddRange(templatesList);
                    localAppDb.Courses.AddRange(coursesList);
                    localAppDb.Students.AddRange(studentsList);
                    localAppDb.Enrollments.AddRange(enrollmentsList);
                    localAppDb.Installments.AddRange(installmentsList);
                    localAppDb.Payments.AddRange(paymentsList);
                    localAppDb.Expenses.AddRange(expensesList);
                    localAppDb.Subjects.AddRange(subjectsList);
                    localAppDb.EnrollmentSubjectGrades.AddRange(enrollmentSubjectGradesList);
                    
                    await localAppDb.SaveChangesAsync(ct);
                    
                    await transaction.CommitAsync(ct);
                }
                catch
                {
                    await transaction.RollbackAsync(ct);
                    throw;
                }
                finally
                {
                    // Re-enable foreign key constraints
                    await localAppDb.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", ct);
                }
            }

            // Populate the legacy cache tables in LocalDbContext (used for offline login etc.)
            var cachedStudents = studentsList.Select(s => new CachedStudent
            {
                ServerId = s.Id,
                Code = s.Code,
                Name = s.Name,
                Phone = s.Phone,
                BranchId = s.BranchId,
                LastSyncedAt = DateTime.UtcNow
            }).ToList();
            localDb.CachedStudents.RemoveRange(localDb.CachedStudents);
            localDb.CachedStudents.AddRange(cachedStudents);

            var cachedCourses = coursesList.Select(c => new CachedCourse
            {
                ServerId = c.Id,
                Name = c.Name,
                Price = c.DefaultPrice,
                BranchId = c.BranchId,
                LastSyncedAt = DateTime.UtcNow
            }).ToList();
            localDb.CachedCourses.RemoveRange(localDb.CachedCourses);
            localDb.CachedCourses.AddRange(cachedCourses);

            var cachedBranches = branchesList.Select(b => new CachedBranch
            {
                ServerId = b.Id,
                Name = b.Name,
                Code = b.Code,
                LastSyncedAt = DateTime.UtcNow
            }).ToList();
            localDb.CachedBranches.RemoveRange(localDb.CachedBranches);
            localDb.CachedBranches.AddRange(cachedBranches);

            var cachedUsers = usersList.Select(u => new CachedUser
            {
                ServerId = u.Id,
                Username = u.Username,
                PasswordHash = u.PasswordHash,
                Role = (int)u.Role,
                BranchId = u.BranchId,
                CanManageStudents = u.CanManageStudents,
                CanManageCourses = u.CanManageCourses,
                CanManageEnrollments = u.CanManageEnrollments,
                CanManagePayments = u.CanManagePayments,
                CanViewReports = u.CanViewReports,
                CanViewFinancialReports = u.CanViewFinancialReports,
                CanManageSettings = u.CanManageSettings,
                CanManageUsers = u.CanManageUsers,
                CanViewActivityLog = u.CanViewActivityLog,
                CanManageCash = u.CanManageCash,
                CanManageMessageTemplates = u.CanManageMessageTemplates,
                LastSyncedAt = DateTime.UtcNow
            }).ToList();
            localDb.CachedUsers.RemoveRange(localDb.CachedUsers);
            localDb.CachedUsers.AddRange(cachedUsers);

            await localDb.SaveChangesAsync(ct);

            Log.Information("SyncEngine: Local cache and relational tables successfully refreshed from server.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SyncEngine: Failed to refresh local cache");
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Safely persists any new idMap entries to SQLite SyncIdMappings table.
    /// Uses upsert pattern to prevent UNIQUE constraint violations on retry runs.
    /// Updates persistedMappingsKeys in-place to track what has been written.
    /// </summary>
    private static async Task PersistNewIdMappingsAsync(
        LocalDbContext localDb,
        Dictionary<string, int> idMap,
        HashSet<string> persistedMappingsKeys,
        CancellationToken ct)
    {
        var newMappings = idMap.Where(kvp => !persistedMappingsKeys.Contains(kvp.Key)).ToList();
        if (newMappings.Count == 0) return;

        // Check which of these new keys already exist in the DB (e.g. from a previous app session
        // that was killed before saving persistedMappingsKeys to memory, but did write to SQLite).
        var newKeys = newMappings.Select(m => m.Key).ToList();
        var alreadyInDb = (await localDb.SyncIdMappings
            .Where(m => newKeys.Contains(m.TempEntityId))
            .Select(m => m.TempEntityId)
            .ToListAsync(ct))
            .ToHashSet();

        foreach (var (tempId, serverId) in newMappings)
        {
            persistedMappingsKeys.Add(tempId); // Always mark as known to avoid re-checking

            if (alreadyInDb.Contains(tempId))
            {
                // Update in place (ServerId may have changed if payment was deleted & re-created)
                var existing = await localDb.SyncIdMappings.FirstAsync(m => m.TempEntityId == tempId, ct);
                existing.ServerId = serverId;
                existing.MappedAt = DateTime.UtcNow;
            }
            else
            {
                var entityType = tempId.Split('_')[0]; // e.g. "Payment" from "Payment_Temp_5"
                localDb.SyncIdMappings.Add(new SyncIdMapping
                {
                    TempEntityId = tempId,
                    ServerId = serverId,
                    EntityType = entityType,
                    MappedAt = DateTime.UtcNow
                });
            }
        }
    }

    private static int ResolveServerId(string tempKey, Dictionary<string, int> idMap, int fallbackServerId)
    {
        if (idMap.TryGetValue(tempKey, out var resolvedId))
            return resolvedId;
        return fallbackServerId;
    }

    private static string GetArabicErrorMessage(Exception ex)
    {
        if (ex is SyncDependencyException)
        {
            return ex.Message; // Already localized
        }
        if (ex is DbUpdateConcurrencyException)
        {
            return "تعارض بيانات: تم تعديل هذا السجل من جهاز آخر أو مستخدم آخر على السيرفر في نفس الوقت.";
        }
        
        var message = ex.Message;
        
        // Check for specific database constraints/errors
        if (message.Contains("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("The DELETE statement conflicted with the REFERENCE constraint", StringComparison.OrdinalIgnoreCase))
        {
            return "فشل التحقق من قيود قاعدة البيانات: لا يمكن إتمام العملية بسبب وجود سجلات مرتبطة بها (قيد مفتاح خارجي).";
        }
        if (message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Cannot insert duplicate key row", StringComparison.OrdinalIgnoreCase))
        {
            return "فشل العملية: هذا السجل (أو الكود/رقم الهاتف) موجود بالفعل على السيرفر (قيد فريد).";
        }
        if (message.Contains("network-related", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("connection was successfully established", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("A transport-level error occurred", StringComparison.OrdinalIgnoreCase))
        {
            return "فشل الاتصال بالسيرفر المركزي أثناء العملية. سيتم إعادة المحاولة تلقائياً عند استقرار الشبكة.";
        }
        if (message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return "انتهت مهلة طلب المزامنة بالسيرفر. سيتم إعادة المحاولة لاحقاً.";
        }
        if (ex.InnerException != null)
        {
            return GetArabicErrorMessage(ex.InnerException);
        }
        
        return $"فشل غير معروف أثناء المزامنة: {message}";
    }

    #endregion
}

#region Sync Payload DTOs (Lightweight serializable objects)

public class StudentSyncPayload
{
    public int ServerId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? ParentPhone { get; set; }
    public string? NationalId { get; set; }
    public string NormalizedName { get; set; } = string.Empty;
    public string NormalizedPhone { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? Address { get; set; }
    public string? CallCenter { get; set; }
    public string? Receptionist { get; set; }
    public string? Details { get; set; }
    public int BranchId { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsDeleted { get; set; }
    /// <summary>قيمة RowVersion وقت القراءة أوفلاين لكشف التعارضات</summary>
    public byte[]? OriginalRowVersion { get; set; }
}

public class InstallmentSyncPayload
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public decimal? OriginalPlannedAmount { get; set; }
    public DateTime DueDate { get; set; }
    public bool IsPaid { get; set; }
    public bool IsDownPayment { get; set; }
    public PaymentMethod PaymentMethod { get; set; }
    public int SequenceIndex { get; set; }
}

public class EnrollmentSyncPayload
{
    public int ServerId { get; set; }
    public string TempEnrollmentId { get; set; } = string.Empty;
    public string TempStudentId { get; set; } = string.Empty;
    public int StudentServerId { get; set; }
    public int CourseId { get; set; }
    public decimal TotalAgreedPrice { get; set; }
    public int BranchId { get; set; }
    public DateTime StartDate { get; set; }
    public int? StudentSerial { get; set; }
    public bool IsArchived { get; set; }
    public DateTime? ArchivedDate { get; set; }
    public string? ArchivedReason { get; set; }
    public string? RestorationHistory { get; set; }
    public string? Grade { get; set; }
    public List<InstallmentSyncPayload> Installments { get; set; } = new();
    /// <summary>قيمة RowVersion وقت القراءة أوفلاين لكشف التعارضات</summary>
    public byte[]? OriginalRowVersion { get; set; }
}

public class PaymentSyncPayload
{
    public int ServerId { get; set; }
    public string TempPaymentId { get; set; } = string.Empty;
    public string TempEnrollmentId { get; set; } = string.Empty;
    public int EnrollmentServerId { get; set; }
    public int? InstallmentId { get; set; }
    public decimal Amount { get; set; }
    public DateTime PaymentDate { get; set; }
    public PaymentMethod Method { get; set; }
    public string? Note { get; set; }
    public int BranchId { get; set; }
    public int? UserId { get; set; }
    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }
    public string? ReceiptNumber { get; set; }
    /// <summary>قيمة RowVersion وقت القراءة أوفلاين لكشف التعارضات</summary>
    public byte[]? OriginalRowVersion { get; set; }
}

public class ExpenseSyncPayload
{
    public int ServerId { get; set; }
    public string Title { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public PaymentMethod Method { get; set; }
    public bool IsIncome { get; set; }
    public string? Description { get; set; }
    public int BranchId { get; set; }
    public int? UserId { get; set; }
    public int? CourseId { get; set; }
    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }
    /// <summary>قيمة RowVersion وقت القراءة أوفلاين لكشف التعارضات</summary>
    public byte[]? OriginalRowVersion { get; set; }
}

#endregion
