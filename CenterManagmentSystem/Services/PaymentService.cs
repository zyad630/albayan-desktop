using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

public class PaymentService : IPaymentService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly ICourseContext _courseContext;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService _activityLogService;
    private readonly IConcurrencyService? _concurrencyService;

    private static readonly ConcurrentDictionary<int, (System.Threading.SemaphoreSlim Lock, DateTime LastUsed)> _enrollmentLocks = new();
    private const decimal MIN_INSTALLMENT_AMOUNT = 1.00m;
    
    // CRITICAL: Cleanup threshold to prevent memory leak
    private static readonly TimeSpan LOCK_CLEANUP_THRESHOLD = TimeSpan.FromHours(24);
    private static DateTime _lastCleanup = DateTime.Now;

    public PaymentService(Func<AppDbContext> contextFactory, IGlobalState globalState, ICourseContext courseContext, IActivityLogService activityLogService, IConcurrencyService? concurrencyService = null)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _courseContext = courseContext;
        _activityLogService = activityLogService;
        _concurrencyService = concurrencyService;
    }

    public async Task<(bool Success, string Message)> UpdatePaymentNoteAsync(int paymentId, string? note)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManagePayments)
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");



        try
        {
            using var context = _contextFactory();

            var payment = await context.Payments
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null) return (false, "لم يتم العثور على الدفعة المطلوبة.");
            if (payment.IsVoided) return (false, "لا يمكن تعديل ملاحظة دفعة ملغية.");

            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue || payment.BranchId != _globalState.CurrentBranchId.Value)
                    return (false, "غير مسموح بتعديل ملاحظة دفعة من فرع آخر.");
            }

            // CRITICAL SYNC FIX: Preserve the [Sync: TEMP-xxxx] token if present in the existing note.
            // If the user edits the note while offline, the sync token must survive to allow
            // the sync engine to find this payment on the server without date-window collisions.
            string newNote = string.IsNullOrWhiteSpace(note) ? "" : note.Trim();
            if (!string.IsNullOrEmpty(payment.Note))
            {
                // Extract any sync tokens from the existing note and append to the new note
                var syncTokenParts = payment.Note.Split(' ')
                    .Where(p => p.StartsWith("[Sync:") && p.EndsWith("]"))
                    .ToList();
                foreach (var token in syncTokenParts)
                {
                    if (!newNote.Contains(token))
                        newNote = string.IsNullOrEmpty(newNote) ? token : $"{newNote} {token}";
                }
            }
            payment.Note = string.IsNullOrWhiteSpace(newNote) ? null : newNote;
            await context.SaveChangesAsync();

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "تعديل ملاحظة دفعة",
                    "Payment",
                    payment.ReceiptNumber,
                    "تم تعديل ملاحظة الدفعة.",
                    _courseContext.CurrentCourse?.Id);
            }

            return (true, "تم حفظ الملاحظة.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to update note for payment {PaymentId}", paymentId);
            return (false, $"خطأ أثناء حفظ الملاحظة: {ex.Message}");
        }
    }

    /// <summary>
    /// CRITICAL: Cleanup old semaphore locks to prevent memory leak
    /// Called on every payment to ensure dictionary doesn't grow unbounded
    /// </summary>
    private static void CleanupOldLocks()
    {
        // Only cleanup once per hour to avoid overhead
        if (DateTime.Now - _lastCleanup < TimeSpan.FromHours(1))
            return;

        _lastCleanup = DateTime.Now;

        try
        {
            var cutoff = DateTime.Now - LOCK_CLEANUP_THRESHOLD;
            var toRemove = _enrollmentLocks
                .Where(kvp => kvp.Value.LastUsed < cutoff)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in toRemove)
            {
                if (_enrollmentLocks.TryRemove(key, out var entry))
                {
                    // IMPORTANT:
                    // Do NOT dispose SemaphoreSlim here.
                    // A removed lock may still be referenced by an in-flight operation
                    // (waiting or holding the semaphore). Disposing can crash the app with:
                    // ObjectDisposedException: System.Threading.SemaphoreSlim.
                }
            }

            if (toRemove.Count > 0)
            {
                Serilog.Log.Information($"Cleaned up {toRemove.Count} old enrollment locks from memory");
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to cleanup old enrollment locks");
        }
    }

    public async Task<IEnumerable<Payment>> GetDailyPaymentsAsync(DateTime date, int? courseId = null, System.Threading.CancellationToken ct = default)
    {
        var start = date.Date;
        var end = start.AddDays(1);

        using var context = _contextFactory();

        var query = context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.PaymentDate >= start && p.PaymentDate < end && !p.IsVoided)
            .AsQueryable();

        if (_globalState.CurrentBranchId.HasValue)
        {
            var bid = _globalState.CurrentBranchId.Value;
            query = query.Where(p => p.BranchId == bid);
        }

        // PERFORMANCE: Use Installment-based path only (avoids legacy dual-path JOINs)
        if (courseId.HasValue && courseId.Value > 0)
        {
            var cid = courseId.Value;
            query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.CourseId == cid);
        }

        // PERFORMANCE: Simplified projection using Installment→Enrollment path only
        // Eliminates the massive conditional dual-path block (50+ lines of null checks)
        return await query
            .OrderByDescending(p => p.PaymentDate)
            .Select(p => new Payment
            {
                Id = p.Id,
                InstallmentId = p.InstallmentId,
                EnrollmentId = p.EnrollmentId,
                Amount = p.Amount,
                PaymentDate = p.PaymentDate,
                ReceiptNumber = p.ReceiptNumber,
                Method = p.Method,
                Note = p.Note,
                BranchId = p.BranchId,
                UserId = p.UserId,
                IsVoided = p.IsVoided,
                VoidedAt = p.VoidedAt,
                VoidReason = p.VoidReason,
                VoidedByUserId = p.VoidedByUserId,

                User = p.User == null
                    ? null
                    : new User
                    {
                        Id = p.User.Id,
                        Username = p.User.Username
                    },

                Enrollment = p.Installment != null && p.Installment.Enrollment != null
                    ? new Enrollment
                    {
                        Id = p.Installment.Enrollment.Id,
                        CourseId = p.Installment.Enrollment.CourseId,
                        Course = p.Installment.Enrollment.Course != null
                            ? new Course { Id = p.Installment.Enrollment.Course.Id, Name = p.Installment.Enrollment.Course.Name }
                            : null!,
                        StudentId = p.Installment.Enrollment.StudentId,
                        Student = p.Installment.Enrollment.Student != null
                            ? new Student { Id = p.Installment.Enrollment.Student.Id, Name = p.Installment.Enrollment.Student.Name }
                            : null!
                    }
                    : null!,

                Installment = p.InstallmentId == null
                    ? null
                    : new Installment
                    {
                        Id = p.Installment!.Id,
                        EnrollmentId = p.Installment.EnrollmentId
                    }
            })
            .ToListAsync(ct);
    }

    public async Task<List<DailyPaymentRow>> GetDailyPaymentRowsAsync(DateTime date, int? courseId = null, System.Threading.CancellationToken ct = default)
    {
        return await GetPaymentRowsByPeriodAsync(date.Date, date.Date.AddDays(1), courseId, false, ct);
    }

    public async Task<List<DailyPaymentRow>> GetPaymentRowsByPeriodAsync(DateTime start, DateTime end, int? courseId = null, bool includeVoided = false, System.Threading.CancellationToken ct = default)
    {
        using var context = _contextFactory();

        var query = context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.PaymentDate >= start && p.PaymentDate < end);

        if (!includeVoided)
        {
            query = query.Where(p => !p.IsVoided);
        }

        if (courseId.HasValue && courseId.Value > 0)
        {
            var cid = courseId.Value;
            query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.CourseId == cid);
        }

        if (_globalState.CurrentBranchId.HasValue)
        {
            var bid = _globalState.CurrentBranchId.Value;
            query = query.Where(p => p.BranchId == bid);
        }

        return await query
            .OrderByDescending(p => p.PaymentDate)
            .Select(p => new DailyPaymentRow
            {
                Id = p.Id,
                Amount = p.Amount,
                PaymentDate = p.PaymentDate,
                Method = p.Method,
                ReceiptNumber = p.ReceiptNumber ?? "-",
                StudentName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Student != null
                    ? p.Installment.Enrollment.Student.Name
                    : "Unknown",
                CourseName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Course != null
                    ? p.Installment.Enrollment.Course.Name
                    : "-",
                Username = p.User != null ? p.User.Username : "System",
                InstallmentNumber = p.Installment != null 
                    ? (p.Installment.IsDownPayment 
                        ? -1 
                        : (context.Installments.Count(i => i.EnrollmentId == p.Installment.EnrollmentId && !i.IsDownPayment && (i.DueDate < p.Installment.DueDate || (i.DueDate == p.Installment.DueDate && i.Id <= p.Installment.Id)))))
                    : 0,
                StudentRemaining = p.Installment != null && p.Installment.Enrollment != null
                    ? Math.Max(0, 
                        // Penalties disabled: remaining = agreed price - paid
                        (p.Installment.Enrollment.TotalAgreedPrice)
                      - (context.Payments.IgnoreQueryFilters()
                          .Where(py => !py.IsVoided && 
                                py.EnrollmentId == p.EnrollmentId
                                && (py.PaymentDate < p.PaymentDate || (py.PaymentDate == p.PaymentDate && py.Id <= p.Id)))
                          .Sum(py => (decimal?)py.Amount) ?? 0))
                    : 0,
                StudentPaidBefore = p.Installment != null && p.Installment.Enrollment != null
                    ? (context.Payments.IgnoreQueryFilters()
                          .Where(py => !py.IsVoided && 
                                py.EnrollmentId == p.EnrollmentId
                                && (py.PaymentDate < p.PaymentDate || (py.PaymentDate == p.PaymentDate && py.Id < p.Id)))
                          .Sum(py => (decimal?)py.Amount) ?? 0)
                    : 0,
                IsPenalty = false,
                PenaltyAmount = 0,
                IsVoided = p.IsVoided
            })
            .ToListAsync(ct);
    }

    public async Task<decimal> GetTotalSumByPeriodAsync(DateTime start, DateTime end, PaymentMethod? method = null, int? courseId = null, bool includeVoided = false, CancellationToken ct = default)
    {
        using var context = _contextFactory();
        var query = context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.PaymentDate >= start && p.PaymentDate < end);

        if (!includeVoided)
        {
            query = query.Where(p => !p.IsVoided);
        }

        if (method.HasValue)
            query = query.Where(p => p.Method == method.Value);

        if (courseId.HasValue && courseId.Value > 0)
            query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.CourseId == courseId.Value);

        if (_globalState.CurrentBranchId.HasValue)
            query = query.Where(p => p.BranchId == _globalState.CurrentBranchId.Value);

        return await query.Select(p => (decimal?)p.Amount).SumAsync(ct) ?? 0m;
    }

    public async Task<IEnumerable<Installment>> GetInstallmentsByEnrollmentAsync(int enrollmentId)
    {
        using var context = _contextFactory();
        return await context.Installments
            .AsNoTracking() // Performance: Read-only for display
            .Where(i => i.EnrollmentId == enrollmentId)
            .ToListAsync();
    }

    public async Task<int> BackfillMissingDownPaymentPaymentsAsync(int take = 200)
    {
        if (take <= 0) return 0;

        // CRITICAL: Skip backfilling if there are pending items in the local sync queue.
        // This avoids race conditions where a payment sync item is processed after its installment is synced.
        // CRITICAL SYNC FIX: Use threshold 3 to match the unified failure threshold
        try
        {
            using var localDb = new LocalDbContext();
            if (await localDb.SyncQueue.AnyAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount))
            {
                Serilog.Log.Information("Backfill: Skipping because there are pending items in the sync queue.");
                return 0;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Backfill: Failed to verify sync queue state");
        }

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            return await BackfillCoreAsync(context, take);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                return await BackfillCoreAsync(context, take);
            });
        }
    }

    private async Task<int> BackfillCoreAsync(AppDbContext context, int take)
    {
        // Find down-payment installments that are marked paid but have no non-voided payments.
        // Keep this query small and efficient (batch).
        var q = context.Installments
            .IgnoreQueryFilters()
            .Include(i => i.Enrollment)
            .Include(i => i.Payments)
            .Where(i => i.IsDownPayment && i.IsPaid);

        // If the app is operating inside a branch, keep it branch-scoped.
        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            q = q.Where(i => i.BranchId == branchId);
        }

        var candidates = await q
            .Where(i => i.Payments == null || !i.Payments.Any(p => !p.IsVoided))
            .OrderBy(i => i.Id)
            .Take(take)
            .ToListAsync();

        if (candidates.Count == 0) return 0;

        int created = 0;
        foreach (var inst in candidates)
        {
            var amount = Math.Max(0, Math.Round(inst.Amount, 2));
            if (amount <= 0) continue;

            // Double-check idempotency even after Include
            if (inst.Payments != null && inst.Payments.Any(p => !p.IsVoided))
                continue;

            var payment = new Payment
            {
                InstallmentId = inst.Id,
                EnrollmentId = inst.EnrollmentId,
                Amount = amount,
                PaymentDate = DateTime.Now,
                Method = PaymentMethod.Cash,
                Note = "مقدم (إصلاح تلقائي)",
                ReceiptNumber = $"REC-MOK-{DateTime.Now.Year}-{Guid.NewGuid().ToString().Substring(0, 8).ToUpper()}",
                BranchId = inst.BranchId,
                UserId = _globalState.CurrentUser?.Id
            };

            context.Payments.Add(payment);
            inst.Payments ??= new List<Payment>();
            inst.Payments.Add(payment);
            created++;
        }

        if (created > 0)
        {
            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "إصلاح تلقائي للمقدم",
                    "System",
                    "0",
                    $"Auto backfilled {created} missing down-payment payments (batch size {take}).",
                    _courseContext.CurrentCourse?.Id);
            }

            // Single SaveChangesAsync to avoid creating duplicate sync queue items
            await context.SaveChangesAsync();
        }

        return created;
    }

    public async Task<IEnumerable<Enrollment>> GetEnrollmentsByStudentAsync(int studentId)
    {
        using var context = _contextFactory();

        // PERFORMANCE: Do NOT load installments/payments graph for the sidebar list.
        // We only need summary totals and status flags.
        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);

        var rows = await context.Enrollments
            .AsNoTracking()
            .Include(e => e.Course)
            .Where(e => e.StudentId == studentId && !e.IsArchived)
            .Select(e => new
            {
                EnrollmentId = e.Id,
                e.StudentId,
                e.CourseId,
                e.Course,
                e.TotalAgreedPrice,
                e.StartDate,
                e.BranchId,

                TotalPaid = context.Payments
                    .IgnoreQueryFilters()
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,

                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd)
            })
            .OrderByDescending(e => e.StartDate)
            .ToListAsync();

        var list = new List<Enrollment>(rows.Count);
        foreach (var r in rows)
        {
            var enrollment = new Enrollment
            {
                Id = r.EnrollmentId,
                StudentId = r.StudentId,
                CourseId = r.CourseId,
                Course = r.Course,
                TotalAgreedPrice = Math.Round(r.TotalAgreedPrice, 2),
                StartDate = r.StartDate,
                BranchId = r.BranchId,
                IsArchived = false,
                Installments = new List<Installment>() // Load on demand
            };

            enrollment.ApplyFinancialSnapshot(r.TotalPaid, r.HasOverdue, r.HasUpcoming);
            list.Add(enrollment);
        }

        return list;
    }

    public async Task<Enrollment?> GetEnrollmentWithPaymentsAsync(int enrollmentId)
    {
        using var context = _contextFactory();
        var query = context.Enrollments
            .IgnoreQueryFilters() // CRITICAL: UI must see exactly what the database has, regardless of filters
            .Include(e => e.Course)
            .Where(e => e.Id == enrollmentId)
            .AsQueryable();

        // Branch isolation for non-admin users
        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
            if (!_globalState.CurrentBranchId.HasValue) return null;
            var branchId = _globalState.CurrentBranchId.Value;
            query = query.Where(e => e.BranchId == branchId);
        }

        var enr = await query.FirstOrDefaultAsync();

        if (enr != null)
        {
            // Explicitly load installments and payments ignoring filters
            var instQuery = context.Installments
                .IgnoreQueryFilters()
                .Include(i => i.Payments)
                .Where(i => i.EnrollmentId == enr.Id)
                .AsQueryable();

            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue) return null;
                var branchId = _globalState.CurrentBranchId.Value;
                instQuery = instQuery.Where(i => i.BranchId == branchId);
            }

            var installments = await instQuery.ToListAsync();

            enr.Installments = installments;

            // SMART SUM: Capture both direct enrollment payments and legacy installment-linked payments
            decimal totalPaid = await context.Payments
                .IgnoreQueryFilters()
                .Where(p => !p.IsVoided && (p.EnrollmentId == enr.Id || (p.Installment != null && p.Installment.EnrollmentId == enr.Id)))
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            RedistributeInternalAsync(context, enr, totalPaid);
        }

        return enr;
    }

    public async Task<(bool Success, string Message, Payment? Payment)> ProcessPaymentAsync(int installmentId, decimal amount, PaymentMethod method, string note, byte[]? expectedRowVersion = null)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManagePayments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Payment", installmentId.ToString(), $"محاولة غير مصرح بها لتحصيل دفعة بواسطة: {_globalState.CurrentUser?.Username} (Role: {_globalState.CurrentUser?.Role})", _courseContext.CurrentCourse?.Id);
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.", (Payment?)null);
        }



        // Multi-device safety: serialize operations per enrollment, not globally.
        int enrollmentId;
        using (var lookupContext = _contextFactory())
        {
            enrollmentId = await lookupContext.Installments
                .AsNoTracking()
                .Where(i => i.Id == installmentId)
                .Select(i => i.EnrollmentId)
                .FirstOrDefaultAsync();
        }

        if (enrollmentId == 0) return (false, "لم يتم العثور على القسط المحدد.", (Payment?)null);

        // CRITICAL: Perform cleanup periodically to prevent memory leak
        CleanupOldLocks();

        var lockEntry = _enrollmentLocks.GetOrAdd(enrollmentId, _ => (new System.Threading.SemaphoreSlim(1, 1), DateTime.Now));
        var sem = lockEntry.Lock;
        
        // Update last used timestamp
        _enrollmentLocks[enrollmentId] = (sem, DateTime.Now);

        await sem.WaitAsync();
        try
        {
            using var context = _contextFactory();
            bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

            // CRITICAL FIX: SQLite does NOT support SqlServer's ExecutionStrategy retry logic.
            // Using CreateExecutionStrategy().ExecuteAsync() with BeginTransactionAsync on SQLite
            // causes deadlocks/hangs because SQLite is single-writer and the retry strategy
            // tries to re-execute the entire operation including the transaction.
            // For SQLite (offline mode): run directly without strategy wrapper or explicit transaction.
            // For SQL Server (online mode): use the original strategy + transaction pattern.
            if (isSqlite)
            {
                return await ProcessPaymentCoreAsync(context, installmentId, amount, method, note, expectedRowVersion, useTransaction: false);
            }
            else
            {
                var strategy = context.Database.CreateExecutionStrategy();
                return await strategy.ExecuteAsync(async () =>
                {
                    return await ProcessPaymentCoreAsync(context, installmentId, amount, method, note, expectedRowVersion, useTransaction: true);
                });
            }
        }
        finally
        {
            sem.Release();
        }
    }

    /// <summary>
    /// Core payment processing logic extracted to support both SQL Server (with transaction) 
    /// and SQLite/offline (without transaction) modes.
    /// </summary>
    private async Task<(bool Success, string Message, Payment? Payment)> ProcessPaymentCoreAsync(
        AppDbContext context, int installmentId, decimal amount, PaymentMethod method, string note, 
        byte[]? expectedRowVersion, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            if (useTransaction)
                transaction = await context.Database.BeginTransactionAsync();

            // OPTIMIZATION: Single query to get enrollment with minimal data
            var enrollmentData = await context.Installments
                .AsNoTracking()
                .Where(i => i.Id == installmentId)
                .Select(i => new { i.EnrollmentId, i.IsPaid, i.RowVersion, i.PenaltyAmount, i.AllocatedAmount, i.Amount })
                .FirstOrDefaultAsync();

            if (enrollmentData == null) return (false, "لم يتم العثور على القسط المحدد.", (Payment?)null);

            // Concurrency Check (Safety first) - Skip for SQLite (RowVersion disabled)
            if (useTransaction && expectedRowVersion != null && enrollmentData.RowVersion != null && !enrollmentData.RowVersion.SequenceEqual(expectedRowVersion))
            {
                return (false, "تم تحديث البيانات من قبل مستخدم آخر. يرجى إعادة تحميل الصفحة.", (Payment?)null);
            }

            // SMART SUM: Capture both direct enrollment payments and legacy installment-linked payments
            decimal totalPaidForEnrollment = await context.Payments
                .IgnoreQueryFilters()
                .Where(p => !p.IsVoided && p.EnrollmentId == enrollmentData.EnrollmentId)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;
            
            // Step 2: Get total required for this enrollment
            var allInstData = await context.Installments
                .Where(i => i.EnrollmentId == enrollmentData.EnrollmentId)
                .Select(i => new { Baseline = i.Amount })
                .ToListAsync();
            decimal totalRequired = allInstData.Sum(i => i.Baseline);
            
            // Step 3: If everything is paid, reject
            bool isFullyPaid = totalPaidForEnrollment >= (totalRequired - 0.05m);
            if (isFullyPaid) return (false, "هذا الاشتراك مدفوع بالكامل بالفعل.", (Payment?)null);
            
            // Step 4: Check if THIS specific installment is truly paid
            if (enrollmentData.IsPaid)
            {
                return (false, "هذا القسط مدفوع بالكامل بالفعل.", (Payment?)null);
            }
            
            // SECURITY: Validate amount is positive and within reasonable limits
            if (amount <= 0)
            {
                Serilog.Log.Warning("Invalid payment amount attempted: {Amount} for installment {InstallmentId}", amount, installmentId);
                return (false, "المبلغ يجب أن يكون أكبر من صفر.", (Payment?)null);
            }
            
            if (amount > 1_000_000) // Reasonable upper limit in EGP
            {
                Serilog.Log.Warning("Suspiciously large payment amount attempted: {Amount} for installment {InstallmentId}", amount, installmentId);
                return (false, "المبلغ يتجاوز الحد المسموح (1,000,000 ج.م).", (Payment?)null);
            }

            // 1. AUTHORITATIVE DATA LOAD (Total Financial View)
            var enrollment = await context.Enrollments
                .IgnoreQueryFilters() 
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .FirstOrDefaultAsync(e => e.Id == enrollmentData.EnrollmentId);

            if (enrollment == null) return (false, "لم يتم العثور على بيانات الاشتراك.", (Payment?)null);

            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue || enrollment.BranchId != _globalState.CurrentBranchId.Value)
                {
                    return (false, "غير مسموح بتحصيل دفعة من فرع آخر.", (Payment?)null);
                }
            }

            var installment = enrollment.Installments.FirstOrDefault(i => i.Id == installmentId);
            if (installment == null) return (false, "لم يتم العثور على القسط المحدد.", (Payment?)null);

            // 2. FINANCIAL SELF-HEALING
            decimal sumOfPlanned = enrollment.Installments.Sum(i => i.Amount);
            if (enrollment.TotalAgreedPrice <= 0 && sumOfPlanned > 0)
            {
                enrollment.TotalAgreedPrice = sumOfPlanned;
                Serilog.Log.Warning("Self-Healed Enrollment {Id}: Price restored from installments sum ({Price})", enrollment.Id, sumOfPlanned);
            }

            // 3. STRICT VALIDATION AGAINST REALITY
            var nonVoided = context.Payments
                .IgnoreQueryFilters()
                .Where(p => !p.IsVoided && p.EnrollmentId == enrollment.Id)
                .ToList();
            decimal totalPaidSoFar = Math.Round(nonVoided.Sum(p => p.Amount), 2);
            
            decimal realRemaining = Math.Max(0, Math.Round(enrollment.TotalAgreedPrice - totalPaidSoFar, 2));

            amount = Math.Round(amount, 2);

            if (amount <= 0)
            {
                 return (false, "المبلغ يجب أن يكون أكبر من صفر.", (Payment?)null);
            }

            // SOFT OVERPAYMENT CHECK
            if (amount > realRemaining + 0.05m)
            {
                Serilog.Log.Warning(
                    "Overpayment detected: Amount={Amount}, RealRemaining={Remaining}, EnrollmentId={EnrollmentId}, InstallmentId={InstallmentId}",
                    amount, realRemaining, enrollment.Id, installmentId);
                
                note = string.IsNullOrWhiteSpace(note) 
                    ? $"[تنبيه: مبلغ زائد عن المطلوب بـ {(amount - realRemaining):N2}]"
                    : $"{note} [تنبيه: مبلغ زائد عن المطلوب بـ {(amount - realRemaining):N2}]";
            }

            string receiptNumber;
            if (!useTransaction)
            {
                receiptNumber = $"TEMP-{Guid.NewGuid().ToString()[..8].ToUpper()}";
            }
            else
            {
                // Generate proper receipt number using server sequence (online SQL Server mode)
                string receiptPrefix = $"REC-{DateTime.Now.Year}-";
                var lastReceipt = await context.Payments.IgnoreQueryFilters()
                    .Where(p => p.ReceiptNumber != null && p.ReceiptNumber.StartsWith(receiptPrefix))
                    .OrderByDescending(p => p.Id)
                    .Select(p => p.ReceiptNumber)
                    .FirstOrDefaultAsync();

                int nextNum = 1;
                if (!string.IsNullOrEmpty(lastReceipt))
                {
                    var parts = lastReceipt.Split('-');
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int parsed))
                        nextNum = parsed + 1;
                }

                receiptNumber = $"REC-{DateTime.Now.Year}-{nextNum:D5}";
            }

            // Record Payment
            var payment = new Payment
            {
                InstallmentId = installmentId,
                Amount = amount,
                PaymentDate = DateTime.Now,
                Method = method,
                Note = note,
                ReceiptNumber = receiptNumber, 
                BranchId = enrollment.BranchId,
                EnrollmentId = enrollment.Id,
                UserId = _globalState.CurrentUser?.Id
            };

            context.Payments.Add(payment);
            installment.Payments.Add(payment);
            
            var installmentsSnapshotBefore = enrollment.Installments.Select(i => new { i.Id, i.Amount, i.IsPaid }).ToList();
            
            RedistributeInternalAsync(context, enrollment, totalPaidSoFar + amount);

            var installmentsSnapshotAfter = enrollment.Installments.Select(i => new { i.Id, i.Amount, i.IsPaid }).ToList();

            await context.SaveChangesAsync();

            // CRITICAL SYNC FIX: Do NOT update receipt number after save in offline mode.
            // The TEMP receipt will be replaced with a server-generated receipt during sync.
            // Updating receipt number here causes a second SaveChangesAsync which creates
            // a duplicate Payment/Update sync item, leading to conflicts because the
            // receipt number uses the local SQLite ID which doesn't exist on the server.
            // payment.ReceiptNumber = $"REC-{DateTime.Now.Year}-{payment.Id:D5}";

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "تحصيل قسط",
                    "Payment",
                    payment.ReceiptNumber,
                    $"تم تحصيل مبلغ {amount:N0} ج.م. وتعديل الأقساط المتبقية.",
                    enrollment.CourseId);

                await _activityLogService.LogAuditAsync(
                    "PAYMENT_REDISTRIBUTE",
                    "Enrollment",
                    enrollment.Id.ToString(),
                    new { InstallmentsBefore = installmentsSnapshotBefore },
                    new { InstallmentsAfter = installmentsSnapshotAfter, PaymentAmount = amount, Receipt = payment.ReceiptNumber }
                );
            }

            // CRITICAL SYNC FIX: Removed second SaveChangesAsync to prevent duplicate sync items.
            // The receipt number will be generated on the server side during sync.
            // await context.SaveChangesAsync();
            
            if (transaction != null)
                await transaction.CommitAsync();
            
            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new PaymentChangedMessage());
            WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());
            
            return (true, "تمت عملية الدفع بنجاح.", payment);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            return (false, "تم تحديث البيانات من قبل مستخدم آخر. يرجى المحاولة مرة أخرى.", (Payment?)null);
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error processing payment for installment {InstallmentId}", installmentId);
            return (false, $"خطأ في معالجة الدفعة: {ex.Message}", (Payment?)null);
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
        }
    }

    // MarkAsPaidAsync Removed for Financial Integrity
    // Any payment must be processed via ProcessPaymentAsync to create a valid financial record.

    public async Task<string> GetNextReceiptNumberAsync()
    {
        using var context = _contextFactory();
        var lastPayment = await context.Payments
            .OrderByDescending(p => p.Id)
            .Select(p => p.Id)
            .FirstOrDefaultAsync();

        return $"REC-{(lastPayment + 1):D6}"; // e.g., REC-000001
    }

    public async Task<List<Payment>> GetPaymentsByStudentAsync(int studentId, bool includeVoided = false)
    {
        using var context = _contextFactory();
        var query = context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(p => p.Installment)
                .ThenInclude(i => i!.Enrollment!)
                    .ThenInclude(e => e.Course)
            .Include(p => p.Enrollment)
            .Where(p => (p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.StudentId == studentId) ||
                    (p.EnrollmentId != 0 && p.Enrollment.StudentId == studentId));

        if (_globalState.CurrentUser?.Role != UserRole.Admin && _globalState.CurrentBranchId.HasValue)
        {
            var bid = _globalState.CurrentBranchId.Value;
            query = query.Where(p =>
                p.BranchId == bid ||
                (p.BranchId == 0 && p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.BranchId == bid));
        }

        if (!includeVoided)
        {
            query = query.Where(p => !p.IsVoided);
        }

        return await query
            .OrderByDescending(p => p.PaymentDate)
            .ToListAsync();
    }
    public async Task<(bool Success, string Message)> VoidPaymentAsync(int paymentId, string reason)
    {
        // P0 SECURITY: Require CanManagePayments permission to void a payment
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManagePayments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Payment", paymentId.ToString(), $"محاولة غير مصرح بها لإلغاء دفعة بواسطة: {_globalState.CurrentUser?.Username}", _courseContext.CurrentCourse?.Id);
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
        }

        if (string.IsNullOrWhiteSpace(reason)) return (false, "يجب إدخال سبب الإلغاء.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            return await VoidPaymentCoreAsync(context, paymentId, reason, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                return await VoidPaymentCoreAsync(context, paymentId, reason, useTransaction: true);
            });
        }
    }

    private async Task<(bool Success, string Message)> VoidPaymentCoreAsync(AppDbContext context, int paymentId, string reason, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            if (useTransaction)
                transaction = await context.Database.BeginTransactionAsync();

            var payment = await context.Payments
                .Include(p => p.Installment)
                    .ThenInclude(i => i!.Payments) 
                .Include(p => p.Installment)
                    .ThenInclude(i => i!.Enrollment) 
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null) return (false, "عملية الدفع غير موجودة.");
            if (payment.Installment == null || payment.Installment.Enrollment == null) 
                return (false, "بيانات القسط أو الاشتراك غير مكتملة.");

            // P0-1 SECURITY: Branch isolation check for non-Admin users
            if (_globalState.CurrentUser?.Role != UserRole.Admin && _globalState.CurrentBranchId.HasValue)
            {
                var bid = _globalState.CurrentBranchId.Value;
                var paymentBranchId = payment.BranchId == 0 && payment.Installment != null && payment.Installment.Enrollment != null
                    ? payment.Installment.Enrollment.BranchId
                    : payment.BranchId;

                if (paymentBranchId != bid)
                {
                    return (false, "غير مسموح بإجراء عمليات على دفعة تنتمي لفرع آخر.");
                }
            }

            if (payment.IsVoided) return (false, "عملية الدفع ملغاة بالفعل.");

            // Void the payment FIRST so redistribution sees the new balance
            payment.IsVoided = true;
            payment.VoidedAt = DateTime.Now;

            await context.SaveChangesAsync();

            // Trigger Redistribution - this will recalculate Amount and IsPaid for ALL installments
            await RedistributeRemainingBalanceAsync(context, payment.Installment.EnrollmentId);
            payment.VoidedByUserId = _globalState.CurrentUser?.Id;
            payment.VoidReason = reason;
            
            // Audit
            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "إلغاء دفعة",
                    "Payment",
                    payment.ReceiptNumber,
                    $"تم إلغاء (Void) عملية دفع: {payment.ReceiptNumber}. السبب: {reason}",
                    _courseContext.CurrentCourse?.Id);

                await _activityLogService.LogAuditAsync(
                    "VOID_PAYMENT",
                    "Payment",
                    payment.Id.ToString(),
                    new { IsVoided = false },
                    new { IsVoided = true, Reason = reason }
                );
            }

            await context.SaveChangesAsync();
            
            if (transaction != null)
                await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new PaymentChangedMessage());

            return (true, "تم إلغاء عملية الدفع واسترجاع حالة القسط.");
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Failed to void payment {PaymentId}", paymentId);
            return (false, $"خطأ أثناء الإلغاء: {ex.Message}");
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
        }
    }

    public async Task<(bool Success, string Message)> RestorePaymentAsync(int paymentId)
    {
        // P0 SECURITY: Require CanManagePayments permission to restore a voided payment
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManagePayments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Payment", paymentId.ToString(), $"محاولة غير مصرح بها لاستعادة دفعة بواسطة: {_globalState.CurrentUser?.Username}", _courseContext.CurrentCourse?.Id);
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
        }

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            return await RestorePaymentCoreAsync(context, paymentId, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                return await RestorePaymentCoreAsync(context, paymentId, useTransaction: true);
            });
        }
    }

    private async Task<(bool Success, string Message)> RestorePaymentCoreAsync(AppDbContext context, int paymentId, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            if (useTransaction)
                transaction = await context.Database.BeginTransactionAsync();

            var payment = await context.Payments
                .Include(p => p.Installment)
                    .ThenInclude(i => i!.Enrollment)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null) return (false, "عملية الدفع غير موجودة.");
            if (payment.Installment == null || payment.Installment.Enrollment == null)
                return (false, "بيانات الاشتراك غير مكتملة.");

            // P0-1 SECURITY: Branch isolation check for non-Admin users
            if (_globalState.CurrentUser?.Role != UserRole.Admin && _globalState.CurrentBranchId.HasValue)
            {
                var bid = _globalState.CurrentBranchId.Value;
                var paymentBranchId = payment.BranchId == 0 && payment.Installment != null && payment.Installment.Enrollment != null
                    ? payment.Installment.Enrollment.BranchId
                    : payment.BranchId;

                if (paymentBranchId != bid)
                {
                    return (false, "غير مسموح بإجراء عمليات على دفعة تنتمي لفرع آخر.");
                }
            }

            if (!payment.IsVoided) return (false, "عملية الدفع نشطة بالفعل.");

            payment.IsVoided = false;
            payment.VoidedAt = null;
            payment.VoidReason = null;
            payment.VoidedByUserId = null;

            await context.SaveChangesAsync();

            // Trigger Redistribution
            await RedistributeRemainingBalanceAsync(context, payment.Installment.EnrollmentId);

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "استعادة دفعة",
                    "Payment",
                    payment.ReceiptNumber,
                    $"تم استعادة عملية دفع: {payment.ReceiptNumber}",
                    payment.Installment.Enrollment.CourseId);

                await _activityLogService.LogAuditAsync(
                    "RESTORE_PAYMENT",
                    "Payment",
                    payment.Id.ToString(),
                    new { IsVoided = true },
                    new { IsVoided = false }
                );
            }

            await context.SaveChangesAsync();
            
            if (transaction != null)
                await transaction.CommitAsync();

            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new PaymentChangedMessage());

            return (true, "تم استعادة عملية الدفع وتحديث حالة الأقساط.");
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Failed to restore payment {PaymentId}", paymentId);
            return (false, $"خطأ أثناء الاستعادة: {ex.Message}");
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
        }
    }
    private async Task RedistributeRemainingBalanceAsync(AppDbContext context, int enrollmentId)
    {
        var enrollment = await context.Enrollments
            .IgnoreQueryFilters() // CRITICAL: Allow updates to archived/deleted students to keep financials in sync
            .Include(e => e.Installments)
                .ThenInclude(i => i.Payments)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId);

        if (enrollment == null) return;
        
        // CRITICAL BUG FIX: Must use IgnoreQueryFilters() here.
        // Without it, the BranchId global query filter may exclude payments from
        // other branches or payments with BranchId=0, causing totalPaid to be lower
        // than the actual amount paid, which results in installments incorrectly
        // showing as unpaid even though they were paid.
        decimal totalPaid = await context.Payments
            .IgnoreQueryFilters()
            .Where(p => !p.IsVoided && p.EnrollmentId == enrollmentId)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        RedistributeInternalAsync(context, enrollment, totalPaid);
    }

    private void RedistributeInternalAsync(AppDbContext context, Enrollment enrollment, decimal totalPaid)
    {
        FinancialCalculator.Redistribute(enrollment, totalPaid, autoAdjustDrift: true);
    }

    private Task CreateNewInstallmentAsync(AppDbContext context, Enrollment enrollment, decimal amount, List<Installment> existing)
    {
        var lastDueDate = existing.Any() ? existing.Max(i => i.DueDate) : DateTime.Today;
        var nextDueDate = lastDueDate.AddMonths(1);

        var newInst = new Installment
        {
            EnrollmentId = enrollment.Id,
            Amount = Math.Round(amount, 2),
            OriginalPlannedAmount = Math.Round(amount, 2),
            DueDate = nextDueDate,
            IsPaid = false,
            BranchId = enrollment.BranchId
        };
        context.Installments.Add(newInst);

        // Update SequenceIndex for all installments including the new one
        var allInsts = existing.Concat(new[] { newInst }).OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
        for (int i = 0; i < allInsts.Count; i++)
        {
            allInsts[i].SequenceIndex = i;
        }

        return Task.CompletedTask;
    }

    public async Task<(decimal TotalAgreed, decimal TotalPaid, decimal TotalRemaining)> GetCourseFinancialSummaryAsync(int courseId, CancellationToken ct = default)
    {
        using var context = _contextFactory();
        int? branchId = _globalState.CurrentBranchId;

        // 1. AGREEMENT TOTAL (Active Students Only)
        // We only expect money from people who are still in the course.
        var activeEnrollmentsQuery = context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == courseId && !e.IsArchived);

        if (branchId.HasValue)
            activeEnrollmentsQuery = activeEnrollmentsQuery.Where(e => e.BranchId == branchId.Value);

        var activeStats = await activeEnrollmentsQuery
            .Select(e => new
            {
                e.TotalAgreedPrice,
                Paid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                // Penalties disabled
                TotalPenalties = 0m
            })
            .ToListAsync(ct);

        decimal activeTotalAgreed = activeStats.Sum(x => x.TotalAgreedPrice);
        decimal activeTotalPaid = activeStats.Sum(x => x.Paid);
        // Penalties disabled: remaining = agreed - paid
        decimal totalRemaining = Math.Max(0, activeTotalAgreed - activeTotalPaid);

        // 2. TOTAL COLLECTED (Authoritative - Includes EVERYTHING)
        // This includes:
        // - Payments from Active students
        // - Payments from Archived (withdrawn) students (we kept their money)
        // - Manual "Other Income" entries linked to this course in Daily Cash

        // A. All Student Payments for this course
        var allPaymentsQuery = context.Payments
            .AsNoTracking()
            .Where(p => !p.IsVoided && p.Enrollment.CourseId == courseId);

        if (branchId.HasValue)
            allPaymentsQuery = allPaymentsQuery.Where(p => p.BranchId == branchId.Value);

        decimal studentPaymentsTotal = await allPaymentsQuery.SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        // B. All Manual "Other Income" entries for this course
        var manualIncomeQuery = context.Expenses
            .AsNoTracking()
            .Where(ex => ex.CourseId == courseId && ex.IsIncome && !ex.IsVoided);

        if (branchId.HasValue)
            manualIncomeQuery = manualIncomeQuery.Where(ex => ex.BranchId == branchId.Value);

        decimal manualIncomeTotal = await manualIncomeQuery.SumAsync(ex => (decimal?)ex.Amount, ct) ?? 0m;

        decimal totalCollected = studentPaymentsTotal + manualIncomeTotal;

        return (activeTotalAgreed, totalCollected, totalRemaining);
    }
}
