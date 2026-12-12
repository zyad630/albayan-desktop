using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace CenterManagmentSystem.Services;

public interface IUserService
{
    Task<List<User>> GetAllUsersAsync();
    Task<(bool Success, string Message)> ChangePasswordAsync(int targetUserId, string newPassword, string reason);
    Task<(bool Success, string Message)> AddUserAsync(User user, string password);
    Task<(bool Success, string Message)> DeleteUserAsync(int userId, string reason);
}

public class UserService : IUserService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService _activityLogService;

    public UserService(Func<AppDbContext> contextFactory, IGlobalState globalState, IActivityLogService activityLogService)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _activityLogService = activityLogService;
    }

    public async Task<List<User>> GetAllUsersAsync()
    {
        using var context = _contextFactory();
        var query = context.Users
            .IgnoreQueryFilters()
            .Where(u => !u.IsDeleted)
            .Include(u => u.Branch)
            .AsQueryable();

        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
            if (!_globalState.CurrentBranchId.HasValue) return new List<User>();
            var branchId = _globalState.CurrentBranchId.Value;
            query = query.Where(u => u.BranchId == branchId);
        }

        return await query.ToListAsync();
    }

    public async Task<(bool Success, string Message)> ChangePasswordAsync(int targetUserId, string newPassword, string reason)
    {
        if (_globalState.CurrentUser == null || (!_globalState.CurrentUser.CanManageUsers && _globalState.CurrentUser.Role != UserRole.Admin))
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        if (string.IsNullOrWhiteSpace(reason))
            return (false, "يجب إدخال سبب تغيير كلمة المرور.");

        try
        {
            using var context = _contextFactory();
            var user = await context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == targetUserId);
            if (user == null) return (false, "المستخدم غير موجود.");

            if (_globalState.CurrentUser.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue) return (false, "يجب تحديد الفرع.");
                if (user.BranchId != _globalState.CurrentBranchId.Value) return (false, "غير مسموح لك بتعديل مستخدم من فرع آخر.");
            }

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
            await context.SaveChangesAsync();

            await _activityLogService.LogActionAsync(
                "تغيير كلمة المرور",
                "User",
                targetUserId.ToString(),
                $"تم تغيير كلمة المرور للمستخدم: {user.Username} بواسطة: {_globalState.CurrentUser.Username}. السبب: {reason}");

            return (true, "تم تغيير كلمة المرور بنجاح.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error resetting password");
            return (false, $"حدث خطأ أثناء تغيير كلمة المرور: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> AddUserAsync(User user, string password)
    {
        if (_globalState.CurrentUser == null || (!_globalState.CurrentUser.CanManageUsers && _globalState.CurrentUser.Role != UserRole.Admin))
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        // Server-side hardening: Admin must always have full permissions.
        if (user.Role == UserRole.Admin)
        {
            user.CanManageStudents = true;
            user.CanManageCourses = true;
            user.CanManageEnrollments = true;
            user.CanManagePayments = true;
            user.CanViewReports = true;
            user.CanViewFinancialReports = true;
            user.CanManageSettings = true;
            user.CanManageUsers = true;
            user.CanViewActivityLog = true;
        }

        try
        {
            using var context = _contextFactory();
            // Check for existing user (global unique constraint on Username)
            var existingUser = await context.Users.IgnoreQueryFilters()
                .FirstOrDefaultAsync(u => u.Username == user.Username);
            
            if (existingUser != null)
            {
                if (!existingUser.IsDeleted)
                    return (false, "اسم المستخدم هذا موجود بالفعل.");

                // Check Privilege Escalation for Reactivation too
                if (user.Role == UserRole.Admin && _globalState.CurrentUser?.Role != UserRole.Admin)
                {
                    return (false, "عذراً، فقط المشرف العام (Admin) يمكنه إنشاء مشرفين آخرين.");
                }

                // Reactivate and Update
                existingUser.IsDeleted = false;
                if (_globalState.CurrentUser?.Role != UserRole.Admin)
                {
                    if (!_globalState.CurrentBranchId.HasValue) return (false, "يجب تحديد الفرع.");
                    existingUser.BranchId = _globalState.CurrentBranchId.Value;
                }
                else
                {
                    existingUser.BranchId = user.BranchId;
                }
                existingUser.Role = user.Role;
                existingUser.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
                
                existingUser.CanManageStudents = user.CanManageStudents;
                existingUser.CanManageCourses = user.CanManageCourses;
                existingUser.CanManageEnrollments = user.CanManageEnrollments;
                existingUser.CanManagePayments = user.CanManagePayments;
                existingUser.CanViewReports = user.CanViewReports;
                existingUser.CanViewFinancialReports = user.CanViewFinancialReports;
                existingUser.CanManageSettings = user.CanManageSettings;
                existingUser.CanManageUsers = user.CanManageUsers;
                existingUser.CanViewActivityLog = user.CanViewActivityLog;
                
                existingUser.FailedLoginAttempts = 0;
                existingUser.LockoutEnd = null;

                context.Users.Update(existingUser);
                await context.SaveChangesAsync();

                await _activityLogService.LogActionAsync(
                    "إعادة تفعيل مستخدم",
                    "User",
                    existingUser.Id.ToString(),
                    $"تم إعادة تفعيل المستخدم: {user.Username} بصلاحية: {user.Role} (بعد حذفه سابقاً)");

                return (true, "تم إضافة المستخدم بنجاح.");
            }

            // Privilege Escalation Prevention
            if (user.Role == UserRole.Admin && _globalState.CurrentUser?.Role != UserRole.Admin)
            {
                return (false, "عذراً، فقط المشرف العام (Admin) يمكنه إنشاء مشرفين آخرين.");
            }

            if (_globalState.CurrentUser?.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue) return (false, "يجب تحديد الفرع.");
                user.BranchId = _globalState.CurrentBranchId.Value;
            }

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
            context.Users.Add(user);
            await context.SaveChangesAsync();

            await _activityLogService.LogActionAsync(
                "إضافة مستخدم",
                "User",
                user.Id.ToString(),
                $"تم إضافة مستخدم جديد: {user.Username} بصلاحية: {user.Role}");

            return (true, "تم إضافة المستخدم بنجاح.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error adding user");
            return (false, $"حدث خطأ أثناء إضافة المستخدم: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> DeleteUserAsync(int userId, string reason)
    {
        var currentUser = _globalState.CurrentUser;
        if (currentUser == null || (!currentUser.CanManageUsers && currentUser.Role != UserRole.Admin))
            return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        try
        {
            using var context = _contextFactory();
            var user = await context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return (false, "المستخدم غير موجود.");

            if (currentUser.Role != UserRole.Admin)
            {
                if (!_globalState.CurrentBranchId.HasValue) return (false, "يجب تحديد الفرع.");
                if (user.BranchId != _globalState.CurrentBranchId.Value) return (false, "غير مسموح لك بحذف مستخدم من فرع آخر.");
            }

            if (user.Id == _globalState.CurrentUser?.Id)
                return (false, "لا يمكنك حذف حسابك الخاص.");

            // Professional Safety: Prevent Lockout (Last Admin Check)
            if (user.Role == UserRole.Admin)
            {
                var adminCount = await context.Users.IgnoreQueryFilters().CountAsync(u => u.Role == UserRole.Admin && !u.IsDeleted);
                if (adminCount <= 1)
                {
                    return (false, "لا يمكن حذف هذا المستخدم لأنه المشرف (Admin) الوحيد في النظام. يجب إضافة مشرف آخر قبل الحذف.");
                }
            }

            user.IsDeleted = true;
            await context.SaveChangesAsync();

            await _activityLogService.LogActionAsync(
                "حذف مستخدم",
                "User",
                userId.ToString(),
                $"تم حذف المستخدم: {user.Username} بواسطة: {currentUser.Username}. السبب: {reason}");

            return (true, "تم حذف المستخدم بنجاح.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error deleting user");
            return (false, $"حدث خطأ أثناء حذف المستخدم: {ex.Message}");
        }
    }
}
