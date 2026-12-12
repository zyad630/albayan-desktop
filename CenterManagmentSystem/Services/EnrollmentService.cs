using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;
using System.Linq;

namespace CenterManagmentSystem.Services;

public class EnrollmentService : IEnrollmentService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService? _activityLogService;

    private readonly ICourseContext _courseContext;

    public EnrollmentService(Func<AppDbContext> contextFactory, IGlobalState globalState, ICourseContext courseContext, IActivityLogService? activityLogService = null)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _courseContext = courseContext;
        _activityLogService = activityLogService;
    }

    public async Task AddEnrollmentAsync(Enrollment enrollment)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Enrollment", "0", $"محاولة غير مصرح بها لإضافة اشتراك جديد بواسطة: {_globalState.CurrentUser?.Username}");
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");
        }



        // Logic Update: Allow enrolling in ANY course if explicitly selected in the UI.
        // Fallback to CurrentCourse if not specified.

        if (enrollment.CourseId == 0)
        {
             if (_courseContext.CurrentCourse != null)
             {
                 enrollment.CourseId = _courseContext.CurrentCourse.Id;
             }
             else
             {
                 throw new InvalidOperationException("يجب اختيار دورة تدريبية.");
             }
        }
        
        using var context = _contextFactory();

        // 0. PRICE INTEGRITY GUARD (Server-side validation)
        var dbCourse = await context.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == enrollment.CourseId);
        if (dbCourse == null) throw new InvalidOperationException("الدورة التدريبية غير موجودة.");

        if (enrollment.TotalAgreedPrice < dbCourse.DefaultPrice)
        {
             if (_globalState.CurrentUser?.Role == UserRole.Staff)
             {
                 throw new UnauthorizedAccessException($"عذراً، لا تمتلك صلاحية عمل خصم على سعر الدورة.\nالسعر الرسمي: {dbCourse.DefaultPrice:N0}\nالسعر المدخل: {enrollment.TotalAgreedPrice:N0}\nيرجى مراجعة المدير للموافقة.");
             }
        }

        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await AddEnrollmentCoreAsync(context, enrollment, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await AddEnrollmentCoreAsync(context, enrollment, useTransaction: true);
            });
        }
    }

    private async Task AddEnrollmentCoreAsync(AppDbContext context, Enrollment enrollment, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            bool isAlreadyEnrolled = await context.Enrollments
                .AnyAsync(e => e.StudentId == enrollment.StudentId && e.CourseId == enrollment.CourseId);

            if (isAlreadyEnrolled)
                throw new InvalidOperationException("هذا المتدرب مسجل بالفعل في هذه الدورة التدريبية. لا يمكن تكرار الاشتراك.");

            var lastSerial = await context.Enrollments
                .IgnoreQueryFilters()
                .Where(e => e.CourseId == enrollment.CourseId)
                .MaxAsync(e => (int?)e.StudentSerial) ?? 0;
            
            enrollment.StudentSerial = lastSerial + 1;

            if (_globalState.CurrentBranchId.HasValue)
            {
                enrollment.BranchId = _globalState.CurrentBranchId.Value;
                foreach (var inst in enrollment.Installments)
                {
                    inst.BranchId = _globalState.CurrentBranchId.Value;
                }
            }

            // Assign SequenceIndex to installments sequentially based on DueDate
            var sortedInsts = enrollment.Installments.OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
            for (int i = 0; i < sortedInsts.Count; i++)
            {
                sortedInsts[i].SequenceIndex = i;
            }

            context.Enrollments.Add(enrollment);
            await context.SaveChangesAsync();

            var paidInstallmentsWithoutPayments = enrollment.Installments
                .Where(i => i.IsDownPayment && i.IsPaid && (i.Payments == null || !i.Payments.Any(p => !p.IsVoided)))
                .ToList();

            if (paidInstallmentsWithoutPayments.Any())
            {
                foreach (var inst in paidInstallmentsWithoutPayments)
                {
                    context.Payments.Add(new Payment
                    {
                        InstallmentId = inst.Id,
                        EnrollmentId = enrollment.Id,
                        Amount = Math.Round(inst.Amount, 2),
                        PaymentDate = DateTime.Now,
                        Method = inst.PaymentMethod,
                        Note = "مقدم وتسجيل",
                        ReceiptNumber = $"REC-MOK-{DateTime.Now.Year}-{Guid.NewGuid().ToString().Substring(0, 8).ToUpper()}",
                        BranchId = enrollment.BranchId,
                        UserId = _globalState.CurrentUser?.Id
                    });
                }

                await context.SaveChangesAsync();
            }
            
            if (_activityLogService != null)
            {
                var student = await context.Students.FindAsync(enrollment.StudentId);
                var course = await context.Courses.FindAsync(enrollment.CourseId);
                
                await _activityLogService.LogActionAsync(
                    "تسجيل متدرب",
                    "Enrollment",
                    enrollment.Id.ToString(),
                    $"تم تسجيل المتدرب: {student?.Name} في الدورة: {course?.Name} - إجمالي الاتفاق: {enrollment.TotalAgreedPrice:N0} ج.م",
                    enrollment.CourseId);
            }

            if (transaction != null) await transaction.CommitAsync();

            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());
            WeakReferenceMessenger.Default.Send(new PaymentChangedMessage());
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction != null) await transaction.RollbackAsync();
            throw new InvalidOperationException("تم تحديث بيانات هذا التسجيل بواسطة مستخدم آخر. يرجى المحاولة مرة أخرى.");
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error saving enrollment");
            throw;
        }
    }

    public async Task<(bool Success, string Message)> RescheduleInstallmentsAsync(int enrollmentId, int newTotalCount, string reason, decimal? newTotalAgreedPrice = null)
    {
        // P0 SECURITY: Require CanManageEnrollments permission to reschedule installments
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Enrollment", enrollmentId.ToString(), $"محاولة غير مصرح بها لتعديل أقساط بواسطة: {_globalState.CurrentUser?.Username}");
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
        }

        if (string.IsNullOrWhiteSpace(reason))
            return (false, "يرجى كتابة سبب منطقي لتعديل الخطة المالية (حقل إلزامي).");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            return await RescheduleInstallmentsCoreAsync(context, enrollmentId, newTotalCount, reason, newTotalAgreedPrice, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                return await RescheduleInstallmentsCoreAsync(context, enrollmentId, newTotalCount, reason, newTotalAgreedPrice, useTransaction: true);
            });
        }
    }

    private async Task<(bool Success, string Message)> RescheduleInstallmentsCoreAsync(AppDbContext context, int enrollmentId, int newTotalCount, string reason, decimal? newTotalAgreedPrice, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var enrollment = await context.Enrollments
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .Include(e => e.Payments)
                .Include(e => e.Student)
                .FirstOrDefaultAsync(e => e.Id == enrollmentId);

            if (enrollment == null) return (false, "التسجيل غير موجود.");

            // P0-3 SECURITY: Branch isolation check for non-Admin users
            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue || enrollment.BranchId != _globalState.CurrentBranchId.Value)
                {
                    return (false, "غير مسموح بإعادة جدولة أقساط اشتراك ينتمي لفرع آخر.");
                }
            }
            
            // CRITICAL BUG FIX: Must use IgnoreQueryFilters() here.
            // Without it, the BranchId global query filter may exclude payments with BranchId=0
            // (backfilled/mock payments) or payments from edge cases, causing totalPaid to be
            // lower than actual, which makes installments incorrectly show as unpaid after settlement.
            decimal totalPaid = await context.Payments
                .IgnoreQueryFilters()
                .Where(p => !p.IsVoided && p.EnrollmentId == enrollmentId)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            // CRITICAL FIX: Update price BEFORE redistribution so drift correction uses the correct price
            if (newTotalAgreedPrice.HasValue)
            {
                enrollment.TotalAgreedPrice = newTotalAgreedPrice.Value;
            }

            // Sync IsPaid/Allocated status before reading paid/unpaid lists
            RedistributeInternal(enrollment, totalPaid);

            var paidInstallments = enrollment.Installments.Where(i => i.IsPaid).ToList();
            var unpaidInstallments = enrollment.Installments.Where(i => !i.IsPaid).ToList();

            if (newTotalCount < paidInstallments.Count)
                return (false, $"لا يمكن تقليل عدد الأقساط إلى أقل من عدد الأقساط المدفوعة بالفعل ({paidInstallments.Count}).");

            // CRITICAL FIX: Use actual totalPaid from Payments table, NOT installment amounts
            decimal requiredNewSum = Math.Round(enrollment.TotalAgreedPrice - Math.Round(totalPaid, 2), 2);

            // Allow overpayment scenarios — clamp to 0 instead of rejecting
            if (requiredNewSum < 0)
                requiredNewSum = 0;

            int newUnpaidCount = newTotalCount - paidInstallments.Count;

            // INTELLIGENT BATCH FIX: Collect all payments from unpaid installments about to be deleted
            var paymentsToRelink = unpaidInstallments.SelectMany(i => i.Payments).ToList();
            
            // CRITICAL FIX: Break FK relationships BEFORE deleting installments to prevent
            // SQLite FOREIGN KEY constraint violations in offline mode
            foreach (var p in paymentsToRelink)
            {
                p.InstallmentId = null;
                p.Installment = null;
            }

            // Remove old unpaid installments
            context.Installments.RemoveRange(unpaidInstallments);

            // Add new unpaid installments
            if (newUnpaidCount > 0)
            {
                decimal amountPerInstallment = Math.Round(requiredNewSum / newUnpaidCount, 2);
                decimal lastExtra = Math.Round(requiredNewSum - (amountPerInstallment * newUnpaidCount), 2);

                var newInstallments = new List<Installment>();
                
                // SMART ANCHOR: Try to keep the next scheduled installment date as the base
                var firstUnpaid = unpaidInstallments.OrderBy(u => u.DueDate).FirstOrDefault();
                DateTime anchorDate = firstUnpaid?.DueDate ?? (paidInstallments.OrderByDescending(p => p.DueDate).FirstOrDefault()?.DueDate.AddMonths(1) ?? enrollment.StartDate.AddMonths(1));

                for (int i = 0; i < newUnpaidCount; i++)
                {
                    var newAmount = Math.Round(amountPerInstallment + (i == newUnpaidCount - 1 ? lastExtra : 0), 2);
                    var inst = new Installment
                    {
                        EnrollmentId = enrollment.Id,
                        Amount = newAmount,
                        OriginalPlannedAmount = newAmount,
                        DueDate = anchorDate.AddMonths(i),
                        IsPaid = false,
                        BranchId = enrollment.BranchId
                    };
                    enrollment.Installments.Add(inst);
                    newInstallments.Add(inst);
                }

                // Assign SequenceIndex to all installments (paid + new)
                var allInstsForSeq = enrollment.Installments.OrderBy(x => x.DueDate).ThenBy(x => x.Id).ToList();
                for (int si = 0; si < allInstsForSeq.Count; si++)
                {
                    allInstsForSeq[si].SequenceIndex = si;
                }

                // RE-LINKING INTELLIGENCE: Move orphaned payments to the first new installment
                if (paymentsToRelink.Any() && newInstallments.Any())
                {
                    var target = newInstallments.First();
                    foreach (var p in paymentsToRelink)
                    {
                        p.Installment = target;
                        p.EnrollmentId = enrollment.Id; 
                    }
                }
            }
            else if (paymentsToRelink.Any())
            {
                // Edge case: No new unpaid installments but payments exist - relink to any paid installment
                var fallbackTarget = paidInstallments.FirstOrDefault();
                if (fallbackTarget != null)
                {
                    foreach (var p in paymentsToRelink)
                    {
                        p.Installment = fallbackTarget;
                        p.EnrollmentId = enrollment.Id;
                    }
                }
            }

            // CRITICAL SYNC FIX: Explicitly mark the Enrollment as Modified so that AppDbContext tracks it
            // and generates a SyncQueueItem of type Update containing the updated installments list!
            context.Entry(enrollment).State = EntityState.Modified;

            await context.SaveChangesAsync();

            // Activity Log
            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "تعديل أقساط",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم تعديل نظام الأقساط للمتدرب: {enrollment.Student.Name}. العدد الجديد: {newTotalCount}. السبب: {reason}",
                    enrollment.CourseId);
            }

            if (transaction != null) await transaction.CommitAsync();
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            return (true, "تم تعديل خطة الأقساط بنجاح.");
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error rescheduling installments");
            return (false, $"حدث خطأ: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> RescheduleInstallmentsManualAsync(int enrollmentId, List<(decimal Amount, DateTime DueDate)> manualInstallments, string reason, decimal? newTotalAgreedPrice = null)
    {
        // P0 SECURITY: Require CanManageEnrollments permission to manually reschedule installments
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
        {
            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("PermissionDenied", "Enrollment", enrollmentId.ToString(), $"محاولة غير مصرح بها لتعديل أقساط يدوي بواسطة: {_globalState.CurrentUser?.Username}");
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
        }

        if (string.IsNullOrWhiteSpace(reason))
            return (false, "يرجى كتابة سبب منطقي للتعديل (حقل إلزامي).");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            return await RescheduleInstallmentsManualCoreAsync(context, enrollmentId, manualInstallments, reason, newTotalAgreedPrice, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                return await RescheduleInstallmentsManualCoreAsync(context, enrollmentId, manualInstallments, reason, newTotalAgreedPrice, useTransaction: true);
            });
        }
    }

    private async Task<(bool Success, string Message)> RescheduleInstallmentsManualCoreAsync(AppDbContext context, int enrollmentId, List<(decimal Amount, DateTime DueDate)> manualInstallments, string reason, decimal? newTotalAgreedPrice, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var enrollment = await context.Enrollments
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .Include(e => e.Payments)
                .Include(e => e.Student)
                .FirstOrDefaultAsync(e => e.Id == enrollmentId);

            if (enrollment == null) return (false, "التسجيل غير موجود.");

            // P0-3 SECURITY: Branch isolation check for non-Admin users
            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue || enrollment.BranchId != _globalState.CurrentBranchId.Value)
                {
                    return (false, "غير مسموح بإعادة جدولة أقساط اشتراك ينتمي لفرع آخر.");
                }
            }
            
            // CRITICAL BUG FIX: Must use IgnoreQueryFilters() here.
            // Without it, the BranchId global query filter may exclude payments with BranchId=0
            // (backfilled/mock payments), causing totalPaid to be lower than actual.
            // This results in installments incorrectly showing as unpaid after settlement (تسوية).
            decimal totalPaid = await context.Payments
                .IgnoreQueryFilters()
                .Where(p => !p.IsVoided && p.EnrollmentId == enrollmentId)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            // Automatically set the new TotalAgreedPrice to totalPaid + sum of manual installments
            decimal manualSum = Math.Round(manualInstallments.Sum(x => x.Amount), 2);
            enrollment.TotalAgreedPrice = Math.Round(totalPaid + manualSum, 2);

            // Sync IsPaid/Allocated status before reading paid/unpaid lists
            RedistributeInternal(enrollment, totalPaid);

            var paidInstallments = enrollment.Installments.Where(i => i.IsPaid).ToList();
            var unpaidInstallments = enrollment.Installments.Where(i => !i.IsPaid).ToList();

            // Orphans handling
            var paymentsToRelink = unpaidInstallments.SelectMany(i => i.Payments).ToList();

            // CRITICAL FIX: Break FK relationships BEFORE deleting installments to prevent
            // SQLite FOREIGN KEY constraint violations in offline mode
            foreach (var p in paymentsToRelink)
            {
                p.InstallmentId = null;
                p.Installment = null;
            }

            context.Installments.RemoveRange(unpaidInstallments);

            var newInstallments = new List<Installment>();
            foreach (var item in manualInstallments)
            {
                var inst = new Installment
                {
                    EnrollmentId = enrollment.Id,
                    Amount = Math.Round(item.Amount, 2),
                    OriginalPlannedAmount = Math.Round(item.Amount, 2),
                    DueDate = item.DueDate,
                    IsPaid = false,
                    BranchId = enrollment.BranchId
                };
                enrollment.Installments.Add(inst);
                newInstallments.Add(inst);
            }

            // Assign SequenceIndex to all installments (paid + new)
            var allInstsForSeq = enrollment.Installments.OrderBy(x => x.DueDate).ThenBy(x => x.Id).ToList();
            for (int si = 0; si < allInstsForSeq.Count; si++)
            {
                allInstsForSeq[si].SequenceIndex = si;
            }

            if (paymentsToRelink.Any() && newInstallments.Any())
            {
                var target = newInstallments.First();
                foreach (var p in paymentsToRelink)
                {
                    p.Installment = target;
                    p.EnrollmentId = enrollment.Id;
                }
            }
            else if (paymentsToRelink.Any())
            {
                // Edge case: No new installments but payments exist - relink to any paid installment
                var fallbackTarget = paidInstallments.FirstOrDefault();
                if (fallbackTarget != null)
                {
                    foreach (var p in paymentsToRelink)
                    {
                        p.Installment = fallbackTarget;
                        p.EnrollmentId = enrollment.Id;
                    }
                }
            }

            // CRITICAL SYNC FIX: Explicitly mark the Enrollment as Modified so that AppDbContext tracks it
            // and generates a SyncQueueItem of type Update containing the updated installments list!
            context.Entry(enrollment).State = EntityState.Modified;

            await context.SaveChangesAsync();

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "تعديل أقساط يدوي",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم تعديل الأقساط يدوياً للمتدرب: {enrollment.Student.Name}. السبب: {reason}",
                    enrollment.CourseId);
            }

            if (transaction != null) await transaction.CommitAsync();
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            return (true, "تم تعديل خطة الأقساط يدوياً بنجاح.");
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error manually rescheduling installments");
            return (false, $"حدث خطأ: {ex.Message}");
        }
    }

    public async Task<List<Enrollment>> GetStudentEnrollmentsAsync(int studentId)
    {
        using var context = _contextFactory();

        // PERFORMANCE: This query can become heavy (20 courses x many installments/payments).
        // Use AsSplitQuery to avoid cartesian explosion, and AsNoTracking because this is read-only.
        var enrollments = await context.Enrollments
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.Course)
            .Include(e => e.Installments)
            .Include(e => e.SubjectGrades)
                .ThenInclude(g => g.Subject)
            .Where(e => e.StudentId == studentId)
            .OrderByDescending(e => e.StartDate)
            .ToListAsync();

        if (enrollments.Count == 0) return enrollments;

        var enrollmentIds = enrollments.Select(e => e.Id).ToList();

        // Compute paid totals directly from the Payments table.
        // EnrollmentId is guaranteed to be set on all payments (backfilled on startup).
        // CRITICAL BUG FIX: Must use IgnoreQueryFilters() to include payments with BranchId=0
        // (backfilled/mock payments) that would otherwise be excluded by the global branch filter.
        var paidTotals = await context.Payments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => enrollmentIds.Contains(p.EnrollmentId) && !p.IsVoided)
            .GroupBy(p => p.EnrollmentId)
            .Select(g => new { EnrollmentId = g.Key, TotalPaid = g.Sum(x => (decimal?)x.Amount) ?? 0m })
            .ToListAsync();

        var paidDict = paidTotals.ToDictionary(x => x.EnrollmentId, x => Math.Max(0, Math.Round(x.TotalPaid, 2)));

        // Rounding
        paidDict = paidDict.ToDictionary(k => k.Key, v => Math.Max(0, Math.Round(v.Value, 2)));

        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);

        foreach (var e in enrollments)
        {
            paidDict.TryGetValue(e.Id, out var totalPaid);
            var hasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today);
            var hasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd);
            e.ApplyFinancialSnapshot(totalPaid, hasOverdue, hasUpcoming);
        }

        return enrollments;
    }

    public async Task UpdateGradeAsync(int enrollmentId, string grade)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
            throw new UnauthorizedAccessException("غير مصرح لك بتعديل النتائج.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await UpdateGradeCoreAsync(context, enrollmentId, grade);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await UpdateGradeCoreAsync(context, enrollmentId, grade);
            });
        }
    }

    private async Task UpdateGradeCoreAsync(AppDbContext context, int enrollmentId, string grade)
    {
        var enrollment = await context.Enrollments.Include(e => e.Student).Include(e => e.Course).FirstOrDefaultAsync(e => e.Id == enrollmentId);
        
        if (enrollment != null)
        {
            var oldGrade = enrollment.Grade;
            enrollment.Grade = grade;
            await context.SaveChangesAsync();

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "تعديل نتيجة",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم تعديل نتيجة الطالب {enrollment.Student.Name} في دورة {enrollment.Course.Name} من '{oldGrade}' إلى '{grade}'",
                    enrollment.CourseId
                );
            }
        }
    }
    public async Task DeleteEnrollmentAsync(int enrollmentId)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
            throw new UnauthorizedAccessException("غير مصرح لك بحذف الاشتراكات.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await DeleteEnrollmentCoreAsync(context, enrollmentId);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await DeleteEnrollmentCoreAsync(context, enrollmentId);
            });
        }
    }

    private async Task DeleteEnrollmentCoreAsync(AppDbContext context, int enrollmentId)
    {
        var enrollment = await context.Enrollments
            .Include(e => e.Student)
            .Include(e => e.Course)
            .Include(e => e.Installments)
                .ThenInclude(i => i.Payments)
            .Include(e => e.Payments)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId);

        if (enrollment == null) return;

        // Safety Check: If there are ANY payments, prevent deletion from here.
        bool hasPayments = enrollment.Installments.Any(i => i.Payments.Any(p => !p.IsVoided));
        if (hasPayments)
        {
            throw new InvalidOperationException("لا يمكن إلغاء اشتراك طالب لديه مدفوعات مسجلة. يجب إلغاء المدفوعات أولاً.");
        }

        var studentName = enrollment.Student.Name;
        var courseName = enrollment.Course.Name;
        var courseId = enrollment.CourseId;

        context.Enrollments.Remove(enrollment);
        await context.SaveChangesAsync();

        // NOTIFY UI
        WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
        WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());

        if (_activityLogService != null)
        {
            await _activityLogService.LogActionAsync(
                "إلغاء اشتراك",
                "Enrollment",
                enrollmentId.ToString(),
                $"تم إلغاء اشتراك الطالب {studentName} من دورة {courseName}",
                courseId
            );
        }
    }
    public async Task ArchiveEnrollmentAsync(int enrollmentId, string reason)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
            throw new UnauthorizedAccessException("غير مصرح لك بأرشفة الاشتراكات.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await ArchiveEnrollmentCoreAsync(context, enrollmentId, reason);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await ArchiveEnrollmentCoreAsync(context, enrollmentId, reason);
            });
        }
    }

    private async Task ArchiveEnrollmentCoreAsync(AppDbContext context, int enrollmentId, string reason)
    {
        var enrollment = await context.Enrollments
            .Include(e => e.Student)
            .Include(e => e.Course)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId);

        if (enrollment != null)
        {
            enrollment.IsArchived = true;
            enrollment.ArchivedDate = DateTime.Now;
            enrollment.ArchivedReason = reason;

            await context.SaveChangesAsync();
            
            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "أرشفة اشتراك",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم أرشفة اشتراك الطالب {enrollment.Student.Name} من دورة {enrollment.Course.Name}. السبب: {reason}",
                    enrollment.CourseId
                );
            }
        }
    }

    public async Task<List<Enrollment>> GetArchivedByCourseAsync(int courseId)
    {
        using var context = _contextFactory();
        var query = context.Enrollments
            .IgnoreQueryFilters() // Archived enrollments are usually filtered out
            .Include(e => e.Student)
            .Include(e => e.Course)
            .Include(e => e.Installments)
                .ThenInclude(i => i.Payments)
            .Include(e => e.Payments)
            .Where(e => e.CourseId == courseId && e.IsArchived)
            .AsQueryable();

        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
            if (!_globalState.CurrentBranchId.HasValue) return new List<Enrollment>();
            var branchId = _globalState.CurrentBranchId.Value;
            query = query.Where(e => e.BranchId == branchId);
        }

        return await query
            .OrderByDescending(e => e.ArchivedDate)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task RestoreEnrollmentAsync(int enrollmentId)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageEnrollments)
            throw new UnauthorizedAccessException("غير مصرح لك باستعادة الاشتراكات.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await RestoreEnrollmentCoreAsync(context, enrollmentId);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await RestoreEnrollmentCoreAsync(context, enrollmentId);
            });
        }
    }

    private async Task RestoreEnrollmentCoreAsync(AppDbContext context, int enrollmentId)
    {
        var enrollment = await context.Enrollments
            .IgnoreQueryFilters()
            .Include(e => e.Student)
            .Include(e => e.Course)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId);

        if (enrollment != null)
        {
            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue) throw new InvalidOperationException("يجب تحديد الفرع.");
                if (enrollment.BranchId != _globalState.CurrentBranchId.Value)
                    throw new UnauthorizedAccessException("غير مسموح باستعادة اشتراك من فرع آخر.");
            }

            string newEvent = $"[تمت الاستعادة: {DateTime.Now:yyyy/MM/dd}] - كان منسحباً بتاريخ {enrollment.ArchivedDate:yyyy/MM/dd}. السبب: {enrollment.ArchivedReason}";
            
            if (string.IsNullOrEmpty(enrollment.RestorationHistory))
                enrollment.RestorationHistory = newEvent;
            else
                enrollment.RestorationHistory = enrollment.RestorationHistory + "\n" + newEvent;
            
            enrollment.IsArchived = false;
            enrollment.ArchivedDate = null;
            enrollment.ArchivedReason = null;

            await context.SaveChangesAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "استعادة اشتراك",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم استعادة اشتراك الطالب {enrollment.Student.Name} في دورة {enrollment.Course.Name}",
                    enrollment.CourseId
                );
            }
        }
    }
    public async Task<List<Subject>> GetSubjectsByCourseAsync(int courseId)
    {
        using var context = _contextFactory();
        return await context.Subjects
            .Where(s => s.CourseId == courseId)
            .OrderBy(s => s.Name)
            .ToListAsync();
    }

    public async Task AddSubjectAsync(Subject subject)
    {

        
        using var context = _contextFactory();
        
        // Prevent duplicate subjects in the same course
        bool exists = await context.Subjects.AnyAsync(s => s.CourseId == subject.CourseId && s.Name == subject.Name);
        if (exists) throw new InvalidOperationException($"المادة ({subject.Name}) مضافة بالفعل لهذه الدورة.");

        context.Subjects.Add(subject);
        await context.SaveChangesAsync();
    }

    public async Task DeleteSubjectAsync(int subjectId)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await DeleteSubjectCoreAsync(context, subjectId, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await DeleteSubjectCoreAsync(context, subjectId, useTransaction: true);
            });
        }
    }

    private async Task DeleteSubjectCoreAsync(AppDbContext context, int subjectId, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var subject = await context.Subjects.FindAsync(subjectId);
            if (subject == null) return;

            // 1. Delete associated grades first (Constraint fix)
            var grades = await context.EnrollmentSubjectGrades
                .Where(g => g.SubjectId == subjectId)
                .ToListAsync();
            
            var affectedEnrollmentIds = grades.Select(g => g.EnrollmentId).Distinct().ToList();
            
            if (grades.Any())
            {
                context.EnrollmentSubjectGrades.RemoveRange(grades);
            }

            // 2. Delete the subject itself
            context.Subjects.Remove(subject);
            await context.SaveChangesAsync();

            // 3. Recalculate summary Grade strings for all affected students
            if (affectedEnrollmentIds.Any())
            {
                var enrollments = await context.Enrollments
                    .Where(e => affectedEnrollmentIds.Contains(e.Id))
                    .Include(e => e.SubjectGrades)
                        .ThenInclude(g => g.Subject)
                    .ToListAsync();

                foreach (var e in enrollments)
                {
                    if (e.SubjectGrades.Any())
                    {
                        var totalEarned = e.SubjectGrades.Sum(g => g.GradeValue);
                        var totalMax = e.SubjectGrades.Sum(g => g.Subject?.MaxGrade ?? 0);
                        e.Grade = totalMax > 0 ? $"{totalEarned:F2} / {totalMax:F2}" : "-";
                    }
                    else
                    {
                        e.Grade = "-";
                    }
                }
                await context.SaveChangesAsync();
            }

            if (transaction != null) await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error deleting subject: {SubjectId}", subjectId);
            throw;
        }
    }

    public async Task UpdateSubjectGradesAsync(int enrollmentId, List<EnrollmentSubjectGrade> grades)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await UpdateSubjectGradesCoreAsync(context, enrollmentId, grades, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await UpdateSubjectGradesCoreAsync(context, enrollmentId, grades, useTransaction: true);
            });
        }
    }

    private async Task UpdateSubjectGradesCoreAsync(AppDbContext context, int enrollmentId, List<EnrollmentSubjectGrade> grades, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            // Remove existing grades for this enrollment
            var existing = await context.EnrollmentSubjectGrades
                .Where(g => g.EnrollmentId == enrollmentId)
                .ToListAsync();
            context.EnrollmentSubjectGrades.RemoveRange(existing);

            // Add new grades
            foreach (var grade in grades)
            {
                grade.EnrollmentId = enrollmentId; // Ensure correct ID
                grade.Id = 0; // Ensure new record
                context.EnrollmentSubjectGrades.Add(grade);
            }

            await context.SaveChangesAsync();
            
            // Update the main Grade string for summary display
            var enrollment = await context.Enrollments.FindAsync(enrollmentId);
            if (enrollment != null)
            {
                decimal totalEarned = 0;
                decimal totalMax = 0;

                if (grades.Any())
                {
                     totalEarned = grades.Sum(g => g.GradeValue);

                     // Fix: Calculate Max based on Graded Subjects to keep Ratio consistent
                     var subjectIds = grades.Select(g => g.SubjectId).ToList();
                     var subjects = await context.Subjects.Where(s => subjectIds.Contains(s.Id)).ToListAsync();
                     totalMax = subjects.Sum(s => s.MaxGrade);
                }
                else
                {
                    // If no grades, reset
                    totalEarned = 0;
                    totalMax = 0;
                }
                
                enrollment.Grade = totalMax > 0 ? $"{(double)totalEarned:F2} / {(double)totalMax:F2}" : "-";
                await context.SaveChangesAsync();
            }

            if (transaction != null) await transaction.CommitAsync();
        }
        catch
        {
            if (transaction != null) await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task UpdateLatePenaltiesAsync()
    {
        try
        {
            using var context = _contextFactory();

            // Zero out any existing penalties to fix corrupted accounting
            // since the penalty feature is now replaced by visual notifications only.
            var enrollmentsWithPenalties = await context.Enrollments
                .Where(e => e.Installments.Any(i => i.PenaltyAmount > 0))
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .Include(e => e.Payments)
                .ToListAsync();

            if (!enrollmentsWithPenalties.Any()) return;

            foreach (var enrollment in enrollmentsWithPenalties)
            {
                // 1. Zero out penalties
                foreach (var inst in enrollment.Installments)
                {
                    inst.PenaltyAmount = 0;
                }
                
                // 2. Heal the IsPaid status using the same simple logic as PaymentService.RedistributeInternalAsync
                decimal totalPaid = Math.Round(enrollment.Installments
                    .SelectMany(i => i.Payments ?? Enumerable.Empty<Payment>())
                    .Where(p => !p.IsVoided)
                    .Sum(p => p.Amount), 2);
                    
                decimal remainingPaid = totalPaid;
                
                var sortedInstallments = enrollment.Installments.OrderBy(i => i.DueDate).ThenBy(i => i.Id).ToList();
                
                foreach (var inst in sortedInstallments)
                {
                    decimal baseline = Math.Max(0, Math.Round(inst.Amount, 2));
                    inst.Amount = baseline;
                    
                    var allocatedToThis = Math.Min(remainingPaid, baseline);
                    inst.AllocatedAmount = allocatedToThis;
                    
                    // Critical fix: set IsPaid based on allocated amount vs required (penalty is now 0)
                    inst.IsPaid = allocatedToThis >= (baseline - 0.05m);
                    
                    remainingPaid = Math.Round(Math.Max(0, remainingPaid - allocatedToThis), 2);
                }

                if (remainingPaid > 0 && sortedInstallments.Count > 0)
                {
                    var lastInst = sortedInstallments.Last();
                    lastInst.AllocatedAmount += remainingPaid;
                    lastInst.IsPaid = true;
                }
            }

            await context.SaveChangesAsync();
            Serilog.Log.Information($"Late penalties zeroed out and {enrollmentsWithPenalties.Count} enrollments healed successfully to remove financial impact");
            WeakReferenceMessenger.Default.Send(new Generic.PaymentChangedMessage());
            WeakReferenceMessenger.Default.Send(new Generic.StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new Generic.EnrollmentChangedMessage());
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error occurred while clearing late penalties");
        }
    }



    public async Task<List<EnrollmentSubjectGrade>> GetEnrollmentGradesAsync(int enrollmentId)
    {
        using var context = _contextFactory();
        return await context.EnrollmentSubjectGrades
            .Include(g => g.Subject)
            .Where(g => g.EnrollmentId == enrollmentId)
            .ToListAsync();
    }
    
    public async Task DeleteEnrollmentPermanentlyAsync(int enrollmentId)
    {
        // Admin or Manager only for permanent destructive deletion
        if (_globalState.CurrentUser == null || (_globalState.CurrentUser.Role != UserRole.Admin && _globalState.CurrentUser.Role != UserRole.Manager))
        {
            throw new UnauthorizedAccessException("عذراً، لا تمتلك الصلاحية الكافية للحذف النهائي من سجلات النظام.");
        }

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await DeleteEnrollmentPermanentlyCoreAsync(context, enrollmentId, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await DeleteEnrollmentPermanentlyCoreAsync(context, enrollmentId, useTransaction: true);
            });
        }
    }

    private async Task DeleteEnrollmentPermanentlyCoreAsync(AppDbContext context, int enrollmentId, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var enrollment = await context.Enrollments
                .IgnoreQueryFilters()
                .Include(e => e.Student)
                .Include(e => e.Course)
                .Include(e => e.Installments)
                    .ThenInclude(i => i.Payments)
                .Include(e => e.Payments)
                .Include(e => e.SubjectGrades)
                .FirstOrDefaultAsync(e => e.Id == enrollmentId);

            if (enrollment == null) return;

            var studentName = enrollment.Student?.Name ?? "Unknown";
            var courseName = enrollment.Course?.Name ?? "Unknown";
            var courseId = enrollment.CourseId;

            // 1. Remove Grades
            context.EnrollmentSubjectGrades.RemoveRange(enrollment.SubjectGrades);

            // 2. Remove Payments & Installments
            foreach (var inst in enrollment.Installments)
            {
                context.Payments.RemoveRange(inst.Payments);
            }
            context.Installments.RemoveRange(enrollment.Installments);

            // 3. Remove Enrollment
            context.Enrollments.Remove(enrollment);

            await context.SaveChangesAsync();

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "حذف نهائي لاشتراك",
                    "Enrollment",
                    enrollmentId.ToString(),
                    $"تم حذف اشتراك الطالب {studentName} من دورة {courseName} نهائياً مع كافة سجلاته المالية.",
                    courseId
                );
            }

            if (transaction != null) await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());
            WeakReferenceMessenger.Default.Send(new PaymentChangedMessage());
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Failed to permanently delete enrollment {EnrollmentId}", enrollmentId);
            throw;
        }
    }

    private void RedistributeInternal(Enrollment enrollment, decimal totalPaid)
    {
        FinancialCalculator.Redistribute(enrollment, totalPaid, autoAdjustDrift: true);
    }
}
