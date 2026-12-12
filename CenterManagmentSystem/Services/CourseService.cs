using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

public class CourseService : ICourseService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService? _activityLogService;

    private static readonly ConcurrentDictionary<string, (DateTime createdUtc, List<Course> data)> _cache = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _cacheGates = new();
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromMinutes(5);

    public CourseService(Func<AppDbContext> contextFactory, IGlobalState globalState, IActivityLogService? activityLogService = null)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _activityLogService = activityLogService;
    }

    private string GetCacheKey(bool includeArchived)
    {
        var branchId = _globalState.CurrentBranchId;
        return $"courses:list:branch:{branchId?.ToString() ?? "null"}:arch:{includeArchived}";
    }

    private void InvalidateCache()
    {
        // Remove both variants (archived/non-archived) for current branch.
        _cache.TryRemove(GetCacheKey(includeArchived: false), out _);
        _cache.TryRemove(GetCacheKey(includeArchived: true), out _);
    }

    public async Task<List<Course>> GetAllAsync(bool includeArchived = false)
    {
        var key = GetCacheKey(includeArchived);
        if (_cache.TryGetValue(key, out var cached))
        {
            if (DateTime.UtcNow - cached.createdUtc < _cacheTtl)
                return cached.data;
        }

        var gate = _cacheGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (_cache.TryGetValue(key, out cached))
            {
                if (DateTime.UtcNow - cached.createdUtc < _cacheTtl)
                    return cached.data;
            }

            using var context = _contextFactory();
            var query = context.Courses.AsNoTracking();

            // Branch filtering: only current branch or global courses (BranchId 0)
            if (_globalState.CurrentBranchId.HasValue)
            {
                var bid = _globalState.CurrentBranchId.Value;
                query = query.Where(c => c.BranchId == bid || c.BranchId == 0);
            }

            if (!includeArchived)
            {
                query = query.Where(c => !c.IsArchived);
            }

            var list = await query
                .OrderBy(c => c.Name)
                .Select(c => new Course
                {
                    Id = c.Id,
                    Name = c.Name,
                    Type = c.Type,
                    Category = c.Category,
                    Level = c.Level,
                    DefaultPrice = c.DefaultPrice,
                    Description = c.Description,
                    IsArchived = c.IsArchived,
                    BranchId = c.BranchId
                })
                .ToListAsync();

            _cache[key] = (DateTime.UtcNow, list);
            return list;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<List<Course>> GetByTypeAsync(CourseType? type = null, string? searchQuery = null, bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        var query = context.Courses
            .AsNoTracking() // Performance: Read-only for filtered list
            .AsQueryable();
        
        if (type.HasValue)
        {
            query = query.Where(c => c.Type == type.Value);
        }

        // Branch filtering: only current branch or global courses (BranchId 0)
        if (_globalState.CurrentBranchId.HasValue)
        {
            var bid = _globalState.CurrentBranchId.Value;
            query = query.Where(c => c.BranchId == bid || c.BranchId == 0);
        }

        if (!includeArchived)
        {
            query = query.Where(c => !c.IsArchived);
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            query = query.Where(c => c.Name.Contains(searchQuery) || (c.Description != null && c.Description.Contains(searchQuery)));
        }
        
        return await query
            .OrderBy(c => c.Name)
            .Select(c => new Course
            {
                Id = c.Id,
                Name = c.Name,
                Type = c.Type,
                Category = c.Category,
                Level = c.Level,
                DefaultPrice = c.DefaultPrice,
                Description = c.Description,
                IsArchived = c.IsArchived,
                BranchId = c.BranchId
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<Course?> GetByIdAsync(int id)
    {
        using var context = _contextFactory();
        return await context.Courses
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task ToggleArchiveAsync(int id)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await ToggleArchiveCoreAsync(context, id, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await ToggleArchiveCoreAsync(context, id, useTransaction: true);
            });
        }
    }

    private async Task ToggleArchiveCoreAsync(AppDbContext context, int id, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var course = await context.Courses
                .Include(c => c.Enrollments)
                .ThenInclude(e => e.Installments)
                .FirstOrDefaultAsync(c => c.Id == id);

            if (course != null)
            {
                if (!course.IsArchived) // Attempting to Archive
                {
                    // Professional Safety: Check for Unpaid Debts (Total check)
                    bool hasUnpaid = course.Enrollments.Any(e => e.Installments.Any(i => !i.IsPaid));
                    if (hasUnpaid)
                    {
                         throw new InvalidOperationException($"لا يمكن أرشفة الدورة ({course.Name}) لوجود أقساط غير مدفوعة.\n\nيجب تسوية الحسابات المالية للمتدربين أولاً.");
                    }
                }

                course.IsArchived = !course.IsArchived;
                await context.SaveChangesAsync();

                InvalidateCache();

                // Log activity
                if (_activityLogService != null)
                {
                     var action = course.IsArchived ? "أرشفة" : "استعادة";
                     var typeText = course.Type == CourseType.Training ? "تدريب" : "دورة";
                     await _activityLogService.LogActionAsync(
                         $"{action} {typeText}",
                         "Course",
                         id.ToString(),
                         $"تم {action} {typeText}: {course.Name}");
                }
                
                if (transaction != null) await transaction.CommitAsync();

                // NOTIFY UI
                WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
            }
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error toggling course archive");
            throw;
        }
    }

    public async Task AddAsync(Course course)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await AddCoreAsync(context, course);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await AddCoreAsync(context, course);
            });
        }
    }

    private async Task AddCoreAsync(AppDbContext context, Course course)
    {
        course.BranchId = _globalState.CurrentBranchId ?? 0;
        context.Courses.Add(course);
        await context.SaveChangesAsync();

        InvalidateCache();
        
        // NOTIFY UI
        WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
        
        // Log activity
        if (_activityLogService != null)
        {
            var typeText = course.Type == CourseType.Training ? "تدريب" : "دورة";
            await _activityLogService.LogActionAsync(
                $"إضافة {typeText}",
                "Course",
                course.Id.ToString(),
                $"تم إضافة {typeText}: {course.Name} - السعر: {course.DefaultPrice:N2} ج.م");
        }
    }

    public async Task UpdateAsync(Course course)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await UpdateCoreAsync(context, course, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await UpdateCoreAsync(context, course, useTransaction: true);
            });
        }
    }

    private async Task UpdateCoreAsync(AppDbContext context, Course course, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            context.Entry(course).State = EntityState.Modified;
            await context.SaveChangesAsync();

            InvalidateCache();
            
            // Log activity
            if (_activityLogService != null)
            {
                var typeText = course.Type == CourseType.Training ? "تدريب" : "دورة";
                await _activityLogService.LogActionAsync(
                    $"تعديل {typeText}",
                    "Course",
                    course.Id.ToString(),
                    $"تم تعديل {typeText}: {course.Name}");
            }

            if (transaction != null) await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction != null) await transaction.RollbackAsync();
            throw new InvalidOperationException("خطأ: تم تعديل بيانات هذه الدورة أو تحديثها في الخلفية. يرجى إعادة المحاولة مرة واحدة أخرى فقط.");
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error updating course");
            throw;
        }
    }

    public async Task DeleteAsync(int id)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await DeleteCoreAsync(context, id);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await DeleteCoreAsync(context, id);
            });
        }
    }

    private async Task DeleteCoreAsync(AppDbContext context, int id)
    {
        // OPTIMIZATION: Only load Enrollments with Installments if we need to check for unpaid debts
        // This is necessary for the safety check, so we keep it but add a comment explaining why
        var course = await context.Courses
            .Include(c => c.Enrollments)
                .ThenInclude(e => e.Installments)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (course != null)
        {
            // Professional Safety: Check for Unpaid Debts (Total check)
            // This requires loading Installments to verify payment status
            bool hasUnpaid = course.Enrollments.Any(e => e.Installments.Any(i => !i.IsPaid));
            if (hasUnpaid)
            {
                 throw new InvalidOperationException($"لا يمكن حذف الدورة ({course.Name}) لوجود أقساط غير مدفوعة.\n\nيجب تسوية الحسابات المالية للمتدربين أولاً.");
            }

            var courseName = course.Name;
            var courseType = course.Type;
            
            // Soft Delete (Archive)
            course.IsArchived = true;
            context.Entry(course).State = EntityState.Modified;
            await context.SaveChangesAsync();

            InvalidateCache();
            
            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
            
            // Log activity
            if (_activityLogService != null)
            {
                var typeText = courseType == CourseType.Training ? "تدريب" : "دورة";
                await _activityLogService.LogActionAsync(
                    $"أرشفة (حذف مؤقت) {typeText}",
                    "Course",
                    id.ToString(),
                    $"تم أرشفة {typeText}: {courseName} إلى سلة المحذوفات");
            }
        }
    }
}
