using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public interface IAuthService
{
    Task<(bool Success, string Message)> LoginAsync(string username, string password, int? branchId = null);
    // Task RegisterInitialUserAsync(); // Removed
}

public class AuthService : IAuthService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService _activityLogService;

    public AuthService(Func<AppDbContext> contextFactory, IGlobalState globalState, IActivityLogService activityLogService)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _activityLogService = activityLogService;
    }

    public async Task<(bool Success, string Message)> LoginAsync(string username, string password, int? branchId = null)
    {
        // OFFLINE MODE: If server is unreachable, authenticate against cached credentials
        if (!_globalState.IsConnected)
        {
            return await LoginOfflineAsync(username, password, branchId);
        }

        using var context = _contextFactory();
        User? user;

        var query = context.Users.IgnoreQueryFilters().Include(u => u.Branch);

        if (branchId.HasValue)
        {
            // Primary: user belongs to the selected branch
            user = await query.FirstOrDefaultAsync(u => u.Username == username && u.BranchId == branchId.Value);

            // If not found, allow Admin accounts to authenticate across branches and then switch context.
            // This fixes cases where there is a single "admin" created on one branch (e.g. Assiut),
            // but the user is trying to login to another branch (e.g. Sohag).
            if (user == null)
            {
                var adminCandidates = await query
                    .Where(u => u.Username == username && u.Role == UserRole.Admin)
                    .ToListAsync();

                foreach (var c in adminCandidates)
                {
                    bool ok;
                    try
                    {
                        ok = BCrypt.Net.BCrypt.Verify(password, c.PasswordHash);
                    }
                    catch
                    {
                        ok = c.PasswordHash == password;
                    }

                    if (ok)
                    {
                        user = c;
                        break;
                    }
                }
            }
        }
        else
        {
            // If username is duplicated across branches, require selecting branch unless the user is Admin.
            var candidates = await query
                .Where(u => u.Username == username)
                .ToListAsync();

            if (candidates.Count == 0)
                return (false, "اسم المستخدم أو كلمة المرور غير صحيحة.");

            if (candidates.Count == 1)
            {
                user = candidates[0];
            }
            else
            {
                // If any candidate is Admin, we can try password against all and accept the Admin match.
                // For non-admin duplicates, user must select the branch.
                User? adminMatch = null;
                foreach (var c in candidates)
                {
                    if (c.Role != UserRole.Admin) continue;

                    bool ok;
                    try
                    {
                        ok = BCrypt.Net.BCrypt.Verify(password, c.PasswordHash);
                    }
                    catch
                    {
                        ok = c.PasswordHash == password;
                    }

                    if (ok)
                    {
                        adminMatch = c;
                        break;
                    }
                }

                if (adminMatch != null)
                {
                    user = adminMatch;
                }
                else
                {
                    return (false, "يوجد أكثر من فرع بهذا المستخدم. يرجى اختيار الفرع أولاً.");
                }
            }
        }

        // Case-Insensitive Check for Username (User Friendly)
        if (user == null || !string.Equals(user.Username, username, StringComparison.OrdinalIgnoreCase)) 
            return (false, "اسم المستخدم أو كلمة المرور غير صحيحة.");

        if (user.IsDeleted) return (false, "هذا الحساب تم حذفه.");

        // Lockout Check
        if (user.LockoutEnd.HasValue && user.LockoutEnd > DateTime.Now)
        {
            return (false, $"تم قفل الحساب مؤقتاً. حاول بعد {Math.Ceiling((user.LockoutEnd.Value - DateTime.Now).TotalMinutes)} دقيقة.");
        }

        bool valid = false;
        try 
        {
            valid = BCrypt.Net.BCrypt.Verify(password, user.PasswordHash);
        }
        catch 
        {
            if (user.PasswordHash == password)
            {
                valid = true;
                user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
                await context.SaveChangesAsync();
            }
        }

        if (!valid)
        {
            // SECURITY AUDIT: Log failed attempt with structured metadata
            Serilog.Log.Warning("SECURITY: Failed login attempt for {Username} on branch {BranchId}. Machine: {Machine}", 
                username, branchId, Environment.MachineName);

            // SECURITY: Admin accounts now follow the same lockout policy as all users.
            // No special bypass - brute force protection applies equally.

            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= 5)
            {
                user.LockoutEnd = DateTime.Now.AddMinutes(15);
                await context.SaveChangesAsync();
                Serilog.Log.Error("SECURITY: Account locked due to repeated failures: {Username}", username);
                return (false, "تم قفل الحساب مؤقتاً لمدة 15 دقيقة.");
            }
            await context.SaveChangesAsync();
            return (false, "اسم المستخدم أو كلمة المرور غير صحيحة.");
        }

        // MASTER ADMIN CHECK
        if (branchId.HasValue && user.BranchId != branchId.Value)
        {
            if (user.Role != UserRole.Admin)
            {
                 Serilog.Log.Warning("SECURITY: Permission Violation. User {Username} attempted cross-branch access to {TargetBranch}", user.Username, branchId);
                 return (false, "غير مسموح لك بتسجيل الدخول لهذا الفرع.");
            }
            Serilog.Log.Information("SECURITY: Admin {Username} logging into branch {TargetBranch} (Home: {HomeBranch})", user.Username, branchId, user.BranchId);
        }

        // Reset Counter on Success
        user.FailedLoginAttempts = 0;
        user.LockoutEnd = null;
        await context.SaveChangesAsync();

        // Login Logic
        _globalState.CurrentUser = user;
        
        if (branchId.HasValue)
        {
            _globalState.CurrentBranchId = branchId.Value;
            _globalState.CurrentBranch = await context.Branches.FirstOrDefaultAsync(b => b.Id == branchId.Value);
        }
        else
        {
            _globalState.CurrentBranch = user.Branch;
        }

        // Log Success for Audit Trail
        Serilog.Log.Information("SECURITY: User {Username} logged in successfully. Branch: {BranchId}, Role: {Role}, App: {Version}", 
            user.Username, _globalState.CurrentBranchId, user.Role, App.AppVersion);

        await _activityLogService.LogActionAsync("تسجيل دخول", "User", user.Id.ToString(), 
            $"ناجح للمستخدم {user.Username} - فرع {_globalState.CurrentBranchId} - {Environment.MachineName}");

        // Cache user credentials for offline login
        _ = CacheUserForOfflineAsync(user);
        
        return (true, $"تم تسجيل الدخول بنجاح.");
    }

    // RegisterInitialUserAsync removed for security. Admin layout is now handled via SetupWizard.

    /// <summary>
    /// تسجيل الدخول باستخدام البيانات المخبأة محلياً عندما يكون السيرفر غير متاح
    /// </summary>
    private async Task<(bool Success, string Message)> LoginOfflineAsync(string username, string password, int? branchId)
    {
        try
        {
            using var localDb = new Data.LocalDbContext();

            // Check if we have any cached users at all
            var hasCachedUsers = await localDb.CachedUsers.AnyAsync();
            if (!hasCachedUsers)
            {
                return (false, "لا توجد بيانات مخبأة. يجب الاتصال بالسيرفر مرة واحدة على الأقل.");
            }

            var candidates = await localDb.CachedUsers
                .Where(u => u.Username == username)
                .ToListAsync();

            if (branchId.HasValue)
            {
                var exact = candidates.FirstOrDefault(c => c.BranchId == branchId.Value);
                // Also allow admin cross-branch
                if (exact == null)
                {
                    exact = candidates.FirstOrDefault(c => c.Role == (int)Models.UserRole.Admin);
                }
                candidates = exact != null ? new List<Data.CachedUser> { exact } : new List<Data.CachedUser>();
            }

            if (candidates.Count == 0)
                return (false, "اسم المستخدم أو كلمة المرور غير صحيحة.");

            Data.CachedUser? matched = null;
            foreach (var candidate in candidates)
            {
                bool valid = false;
                try
                {
                    valid = BCrypt.Net.BCrypt.Verify(password, candidate.PasswordHash);
                }
                catch
                {
                    valid = candidate.PasswordHash == password;
                }

                if (valid)
                {
                    matched = candidate;
                    break;
                }
            }

            if (matched == null)
                return (false, "اسم المستخدم أو كلمة المرور غير صحيحة.");

            // Build a User object from cached data
            var user = new Models.User
            {
                Id = matched.ServerId,
                Username = matched.Username,
                PasswordHash = matched.PasswordHash,
                Role = (Models.UserRole)matched.Role,
                BranchId = matched.BranchId,
                CanManageStudents = matched.CanManageStudents,
                CanManageCourses = matched.CanManageCourses,
                CanManageEnrollments = matched.CanManageEnrollments,
                CanManagePayments = matched.CanManagePayments,
                CanViewReports = matched.CanViewReports,
                CanViewFinancialReports = matched.CanViewFinancialReports,
                CanManageSettings = matched.CanManageSettings,
                CanManageUsers = matched.CanManageUsers,
                CanViewActivityLog = matched.CanViewActivityLog,
                CanManageCash = matched.CanManageCash,
                CanManageMessageTemplates = matched.CanManageMessageTemplates,
            };

            _globalState.CurrentUser = user;

            if (branchId.HasValue)
            {
                _globalState.CurrentBranchId = branchId.Value;
                // Try to load branch from cache
                var cachedBranch = await localDb.CachedBranches.FirstOrDefaultAsync(b => b.ServerId == branchId.Value);
                if (cachedBranch != null)
                {
                    _globalState.CurrentBranch = new Models.Branch { Id = cachedBranch.ServerId, Name = cachedBranch.Name, Code = cachedBranch.Code ?? "" };
                }
            }
            else
            {
                _globalState.CurrentBranchId = user.BranchId;
                var cachedBranch = await localDb.CachedBranches.FirstOrDefaultAsync(b => b.ServerId == user.BranchId);
                if (cachedBranch != null)
                {
                    _globalState.CurrentBranch = new Models.Branch { Id = cachedBranch.ServerId, Name = cachedBranch.Name, Code = cachedBranch.Code ?? "" };
                }
            }

            Serilog.Log.Information("SECURITY: OFFLINE login for {Username}. Branch: {BranchId}, Role: {Role}",
                user.Username, _globalState.CurrentBranchId, user.Role);

            return (true, "تم تسجيل الدخول بنجاح (وضع عدم الاتصال).");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "AuthService: Offline login failed");
            return (false, $"فشل تسجيل الدخول أوفلاين: {ex.Message}");
        }
    }

    /// <summary>
    /// تخزين بيانات المستخدم محلياً بعد تسجيل دخول ناجح أونلاين
    /// </summary>
    private static async Task CacheUserForOfflineAsync(Models.User user)
    {
        try
        {
            using var localDb = new Data.LocalDbContext();
            var existing = await localDb.CachedUsers.FindAsync(user.Id);
            if (existing != null)
            {
                existing.Username = user.Username;
                existing.PasswordHash = user.PasswordHash;
                existing.Role = (int)user.Role;
                existing.BranchId = user.BranchId;
                existing.CanManageStudents = user.CanManageStudents;
                existing.CanManageCourses = user.CanManageCourses;
                existing.CanManageEnrollments = user.CanManageEnrollments;
                existing.CanManagePayments = user.CanManagePayments;
                existing.CanViewReports = user.CanViewReports;
                existing.CanViewFinancialReports = user.CanViewFinancialReports;
                existing.CanManageSettings = user.CanManageSettings;
                existing.CanManageUsers = user.CanManageUsers;
                existing.CanViewActivityLog = user.CanViewActivityLog;
                existing.CanManageCash = user.CanManageCash;
                existing.CanManageMessageTemplates = user.CanManageMessageTemplates;
                existing.LastSyncedAt = DateTime.Now;
            }
            else
            {
                localDb.CachedUsers.Add(new Data.CachedUser
                {
                    ServerId = user.Id,
                    Username = user.Username,
                    PasswordHash = user.PasswordHash,
                    Role = (int)user.Role,
                    BranchId = user.BranchId,
                    CanManageStudents = user.CanManageStudents,
                    CanManageCourses = user.CanManageCourses,
                    CanManageEnrollments = user.CanManageEnrollments,
                    CanManagePayments = user.CanManagePayments,
                    CanViewReports = user.CanViewReports,
                    CanViewFinancialReports = user.CanViewFinancialReports,
                    CanManageSettings = user.CanManageSettings,
                    CanManageUsers = user.CanManageUsers,
                    CanViewActivityLog = user.CanViewActivityLog,
                    CanManageCash = user.CanManageCash,
                    CanManageMessageTemplates = user.CanManageMessageTemplates,
                    LastSyncedAt = DateTime.Now
                });
            }
            await localDb.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "AuthService: Failed to cache user for offline login");
        }
    }
}
