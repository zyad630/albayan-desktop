using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;
using Serilog;

namespace CenterManagmentSystem.Services;

public class StudentService : IStudentService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService? _activityLogService;
    private readonly ICourseContext _courseContext;
    private readonly ISecurityService _securityService;

    public StudentService(Func<AppDbContext> contextFactory, IGlobalState globalState, ICourseContext courseContext, ISecurityService securityService, IActivityLogService? activityLogService = null)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _courseContext = courseContext;
        _securityService = securityService;
        _activityLogService = activityLogService;
    }

    public async Task<List<Student>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        if (_courseContext.CurrentCourse == null) return new List<Student>();

        using var context = _contextFactory();
        var list = await GetByCourseInternalAsync(context, _courseContext.CurrentCourse.Id, take: 50, cancellationToken);
        
        return list;
    }

    public async Task<List<Student>> SearchAsync(string query, ViewModels.StudentListViewModel.SearchFilterType filterType = ViewModels.StudentListViewModel.SearchFilterType.All, CancellationToken cancellationToken = default)
    {
        if (_courseContext.CurrentCourse == null) return new List<Student>();

        if (string.IsNullOrWhiteSpace(query))
            return await GetAllAsync(cancellationToken);

        using var context = _contextFactory();
        var courseId = _courseContext.CurrentCourse.Id;
        var q = context.Students
            .AsNoTracking()
            .Where(s => s.Enrollments.Any(e => e.CourseId == courseId && !e.IsArchived))
            .AsQueryable();

        // 1. Semantic Awareness (Intent Detection)
        bool searchForDebtors = query.Contains("مديون") || query.Contains("باقي") || query.Contains("عليه") || query.Contains("دين");
        bool searchForLate = query.Contains("متاخر") || query.Contains("تاخير") || query.Contains("فوات");

        // Prepare Terms
        var rawTerms = query.Split(new[] { ' ', ',', '-', '_', '.', '،' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(t => t.Trim())
                            .Where(t => t.Length > 0 && t != "مديون" && t != "باقي" && t != "عليه" && t != "دين" && t != "متاخر" && t != "تاخير")
                            .ToList();

        // 2. High-Octane Normalized Engine
        foreach (var term in rawTerms)
        {
            var t = term;
            var norm = _securityService.Normalize(t);
            var isNumeric = t.All(char.IsDigit);
            var encryptedTerm = isNumeric && t.Length >= 10 ? _securityService.Encrypt(t) : null;

            switch (filterType)
            {
                case ViewModels.StudentListViewModel.SearchFilterType.Code:
                    q = q.Where(s => s.Code.Contains(t));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Phone:
                    q = q.Where(s => s.NormalizedPhone.Contains(norm));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Name:
                    q = q.Where(s => s.NormalizedName.Contains(norm));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.NationalId:
                    if (encryptedTerm != null) 
                        q = q.Where(s => s.NationalId == encryptedTerm);
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.All:
                default:
                    if (isNumeric && t.Length >= 5)
                    {
                        // Searching by phone, national id (Exact Match), or code
                        if (encryptedTerm != null)
                            q = q.Where(s => s.NormalizedPhone.Contains(norm) || s.Code.Contains(t) || s.NationalId == encryptedTerm);
                        else
                            q = q.Where(s => s.NormalizedPhone.Contains(norm) || s.Code.Contains(t));
                    }
                    else
                    {
                        q = q.Where(s => s.NormalizedName.Contains(norm) || 
                                         s.NormalizedPhone.Contains(norm) || 
                                         s.Code.Contains(term) ||
                                         (s.Notes != null && s.Notes.Contains(term)));
                    }
                    break;
            }
        }

        // 3. Apply Semantic Intent Filters
        if (searchForDebtors)
        {
            // BUG FIX: Accurate debtor calculation with rounding
            q = q.Where(s => s.Enrollments.Any(e => e.CourseId == courseId && !e.IsArchived && (e.TotalAgreedPrice - (context.Payments.Where(p => !p.IsVoided && p.EnrollmentId == e.Id).Sum(p => (decimal?)p.Amount) ?? 0m)) > 0.01m));
        }
        if (searchForLate)
        {
            var today = DateTime.Today;
            q = q.Where(s => s.Enrollments.Any(e => e.Installments.Any(i => !i.IsPaid && i.DueDate < today)));
        }

        // 4. Advanced Ranking Logic (Exact/Start Match Priority)
        var sortTerm = rawTerms.FirstOrDefault() ?? "";
        var list = await q.OrderByDescending(s => s.Code == sortTerm || s.Phone == sortTerm)
                      .ThenByDescending(s => s.Name.StartsWith(sortTerm))
                      .ThenBy(s => s.Code.Length) // Numeric-friendly sorting for string codes
                      .ThenBy(s => s.Code)
                      .Take(300)
                      .ToListAsync(cancellationToken);

        await ApplyCourseSnapshotAsync(context, courseId, list, cancellationToken);
        
        foreach (var s in list)
        {
            if (!string.IsNullOrEmpty(s.NationalId))
                s.NationalId = _securityService.Decrypt(s.NationalId);
        }

        return list;
    }

    private async Task<(List<Student> Students, int TotalCount)> GetByCoursePageInternalAsync(
        AppDbContext context,
        int courseId,
        int pageNumber,
        int pageSize,
        string? searchQuery,
        ViewModels.StudentListViewModel.SearchFilterType filterType,
        CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);

        var safePageSize = Math.Clamp(pageSize, 20, 500);
        var safePageNumber = Math.Max(1, pageNumber);
        var skip = (safePageNumber - 1) * safePageSize;

        // Base query: by default we show ACTIVE enrollments.
        // For Archived filter, we must switch to archived enrollments explicitly.
        var q = context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == courseId && (filterType == ViewModels.StudentListViewModel.SearchFilterType.Archived ? e.IsArchived : !e.IsArchived))
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var raw = searchQuery.Trim();
            var normalized = _securityService.Normalize(raw);
            var isNumeric = raw.All(char.IsDigit);
            var encryptedId = isNumeric && raw.Length >= 10 ? _securityService.Encrypt(raw) : null;

            switch (filterType)
            {
                case ViewModels.StudentListViewModel.SearchFilterType.Code:
                    q = q.Where(e => e.Student.Code.Contains(raw));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Phone:
                    q = q.Where(e => e.Student.NormalizedPhone.Contains(normalized));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Name:
                    q = q.Where(e => e.Student.NormalizedName.Contains(normalized));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.NationalId:
                    if (encryptedId != null)
                        q = q.Where(e => e.Student.NationalId == encryptedId);
                    else
                        q = q.Where(_ => false);
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.LatePayment:
                    q = q.Where(e => e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.DuePayment:
                    q = q.Where(e => e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.CallCenter:
                    q = q.Where(e => e.Student.CallCenter != null && e.Student.CallCenter.Contains(raw));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Address:
                    q = q.Where(e => e.Student.Address != null && e.Student.Address.Contains(raw));
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.Archived:
                    // Already handled by base query
                    break;
                case ViewModels.StudentListViewModel.SearchFilterType.All:
                default:
                    if (encryptedId != null)
                    {
                        q = q.Where(e => e.Student.NormalizedName.Contains(normalized) ||
                                         e.Student.NormalizedPhone.Contains(normalized) ||
                                         e.Student.Code.Contains(raw) ||
                                         e.Student.NationalId == encryptedId);
                    }
                    else
                    {
                        q = q.Where(e => e.Student.NormalizedName.Contains(normalized) ||
                                         e.Student.NormalizedPhone.Contains(normalized) ||
                                         e.Student.Code.Contains(raw));
                    }
                    break;
            }
        }

        var total = await q.CountAsync(cancellationToken);

        var rows = await q
            .OrderBy(e => e.Student.Code.Length)
            .ThenBy(e => e.Student.Code)
            .Skip(skip)
            .Take(safePageSize)
            .Select(e => new
            {
                EnrollmentId = e.Id,
                e.Student.Id,
                e.Student.Name,
                e.Student.Code,
                e.Student.Phone,
                e.Student.ParentPhone,
                e.Student.NationalId,
                e.Student.RegistrationDate,
                e.Student.Notes,
                e.Student.CallCenter,
                e.Student.Address,
                e.Student.Details,
                e.Student.BranchId,
                e.Student.RowVersion,

                TotalAgreed = e.TotalAgreedPrice,
                InstallmentsCount = e.Installments.Count(),
                NextInstallmentDate = e.Installments
                    .Where(i => !i.IsPaid)
                    .Min(i => (DateTime?)i.DueDate),
                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd),
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                rStudentSerial = e.StudentSerial
            })
            .ToListAsync(cancellationToken);

        var list = new List<Student>(rows.Count);
        foreach (var r in rows)
        {
            var student = new Student
            {
                Id = r.Id,
                Name = r.Name,
                Code = r.Code,
                Phone = r.Phone,
                ParentPhone = r.ParentPhone,
                NationalId = _securityService.Decrypt(r.NationalId),
                RegistrationDate = r.RegistrationDate,
                Notes = r.Notes,
                CallCenter = r.CallCenter,
                Address = r.Address,
                Details = r.Details,
                BranchId = r.BranchId,
                RowVersion = r.RowVersion
            };

            var totalPaid = Math.Max(0, Math.Round(r.TotalPaid, 2));
            var remaining = Math.Max(0, Math.Round(r.TotalAgreed - totalPaid, 2));
            student.ApplyCalculatedSnapshot(r.HasOverdue, r.HasUpcoming, remaining, totalPaid, r.InstallmentsCount, r.NextInstallmentDate, notifyUI: false);
            
            student.SequenceNumber = r.rStudentSerial ?? student.SequenceNumber;
            
            

            list.Add(student);
        }

        return (list, total);
    }

    public async Task<List<Student>> GetByCourseAsync(int courseId, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        return await GetByCourseInternalAsync(context, courseId, take: 300, cancellationToken);
    }

    public async Task<(List<Student> Students, int TotalCount)> GetByCoursePageAsync(int courseId, int pageNumber, int pageSize, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        return await GetByCoursePageInternalAsync(context, courseId, pageNumber, pageSize, searchQuery: null, filterType: ViewModels.StudentListViewModel.SearchFilterType.All, cancellationToken);
    }

    public async Task<(List<Student> Students, int TotalCount)> SearchByCoursePageAsync(int courseId, string query, ViewModels.StudentListViewModel.SearchFilterType filterType, int pageNumber, int pageSize, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        return await GetByCoursePageInternalAsync(context, courseId, pageNumber, pageSize, query, filterType, cancellationToken);
    }

    public async Task AddAsync(Student student, bool enrollInCurrentCourse = true, CancellationToken cancellationToken = default)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageStudents)
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        // Branch Safety: student creation must always be tied to a specific branch.
        if (!_globalState.CurrentBranchId.HasValue || _globalState.CurrentBranchId.Value <= 0)
            throw new InvalidOperationException("يجب اختيار الفرع قبل إضافة متدرب.");

        if (enrollInCurrentCourse && _courseContext.CurrentCourse == null)
             throw new InvalidOperationException("يجب اختيار دورة تدريبية أولاً قبل إضافة متدرب.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await AddStudentCoreAsync(context, student, enrollInCurrentCourse, useTransaction: false, cancellationToken);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await AddStudentCoreAsync(context, student, enrollInCurrentCourse, useTransaction: true, cancellationToken);
            });
        }
    }

    private async Task AddStudentCoreAsync(AppDbContext context, Student student, bool enrollInCurrentCourse, bool useTransaction, CancellationToken cancellationToken)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
        {
            transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            var currentBranchId = _globalState.CurrentBranchId!.Value;
            var rawName = student.Name.Trim();
            var rawPhone = (student.Phone ?? "").Trim();
            
            // 1. INDEPENDENT PHONE GUARD (Branch Level)
            var normPhone = _securityService.Normalize(rawPhone);
            
            if (!string.IsNullOrWhiteSpace(normPhone))
            {
                var phoneConflict = await context.Students
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.BranchId == currentBranchId && 
                                         (s.NormalizedPhone == normPhone || (s.ParentPhone != null && s.ParentPhone.Contains(rawPhone))), 
                                         cancellationToken);

                if (phoneConflict != null)
                {
                    if (phoneConflict.IsDeleted)
                        throw new InvalidOperationException($"رقم الهاتف ({rawPhone}) مسجل بالفعل لمتدرب في الأرشيف: {phoneConflict.Name}. يرجى استعادته بدلاً من إضافته مرة أخرى.");

                    throw new InvalidOperationException($"عذراً، رقم الهاتف ({rawPhone}) مسجل بالفعل لمتدرب آخر: {phoneConflict.Name}.");
                }
            }

            // 2. INDEPENDENT NATIONAL ID GUARD (Global Level)
            if (!string.IsNullOrWhiteSpace(student.NationalId))
            {
                var nid = student.NationalId.Trim();
                var encryptedNid = _securityService.Encrypt(nid);
                
                var nidOwner = await context.Students
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.NationalId == nid || s.NationalId == encryptedNid, cancellationToken);

                if (nidOwner != null)
                {
                    if (nidOwner.IsDeleted)
                        throw new InvalidOperationException($"الرقم القومي ({nid}) مسجل لمتدرب في الأرشيف: {nidOwner.Name}.");

                    throw new InvalidOperationException($"عذراً، الرقم القومي ({nid}) مسجل بالفعل لمتدرب آخر: {nidOwner.Name}.");
                }
            }

            // 3. NAME + PHONE GUARD (Safety check for similar names)
            var normName = _securityService.Normalize(rawName);
            var existingByName = await context.Students
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.BranchId == currentBranchId && 
                                     s.NormalizedName == normName && 
                                     s.NormalizedPhone == normPhone, 
                                     cancellationToken);

            if (existingByName != null)
            {
                throw new InvalidOperationException($"عذراً، يوجد متدرب بالفعل بنفس الاسم ({rawName}) ورقم الهاتف ({rawPhone}).");
            }

            student.NormalizedName = normName;
            student.NormalizedPhone = normPhone;
            student.BranchId = currentBranchId;
            
            foreach (var enrollment in student.Enrollments)
            {
                enrollment.BranchId = currentBranchId;
                if (enrollment.Installments != null)
                {
                    foreach (var installment in enrollment.Installments)
                    {
                        installment.BranchId = currentBranchId;
                    }
                }
            }

            student.Name = rawName; 
            student.Phone = rawPhone; 
            
            if (string.IsNullOrWhiteSpace(student.Code) || student.Code == "0")
            {
                student.Code = await GetNextCodeInternalAsync(context, cancellationToken);
            }
            else
            {
                if (await context.Students.IgnoreQueryFilters().AnyAsync(s => s.Code == student.Code, cancellationToken))
                {
                    throw new InvalidOperationException($"عذراً، الكود ({student.Code}) مستخدم بالفعل لمتدرب آخر.");
                }
            }

            if (enrollInCurrentCourse && _courseContext.CurrentCourse != null)
            {
                var courseId = _courseContext.CurrentCourse.Id;
                
                var courseExists = await context.Courses.AnyAsync(c => c.Id == courseId, cancellationToken);
                if (!courseExists)
                {
                     throw new InvalidOperationException($"الدورة المختارة (ID: {courseId}) غير موجودة أو تم حذفها. يرجى إعادة اختيار الدورة.");
                }

                var enrollment = new Enrollment
                {
                    CourseId = courseId,
                    BranchId = student.BranchId,
                    StartDate = student.RegistrationDate,
                    TotalAgreedPrice = _courseContext.CurrentCourse.DefaultPrice
                };
                
                if (enrollment.TotalAgreedPrice > 0)
                {
                    var installment = new Installment
                    {
                        Amount = enrollment.TotalAgreedPrice,
                        OriginalPlannedAmount = enrollment.TotalAgreedPrice,
                        DueDate = student.RegistrationDate,
                        IsPaid = false,
                        BranchId = student.BranchId
                    };
                    enrollment.Installments.Add(installment);
                }
                
                student.Enrollments.Add(enrollment);
            }

            context.Students.Add(student);
            await context.SaveChangesAsync(cancellationToken);
            
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());

            var enrollmentsWithDownPayments = student.Enrollments
                .Where(e => e.Installments != null && e.Installments.Any(i => i.IsDownPayment && i.IsPaid))
                .ToList();

            if (enrollmentsWithDownPayments.Any())
            {
                foreach (var enr in enrollmentsWithDownPayments)
                {
                    foreach (var inst in enr.Installments.Where(i => i.IsDownPayment && i.IsPaid))
                    {
                        bool hasRealPayment = inst.Payments != null && inst.Payments.Any(p => !p.IsVoided);
                        if (hasRealPayment) continue;

                        context.Payments.Add(new Payment
                        {
                            InstallmentId = inst.Id,
                            EnrollmentId = enr.Id,
                            Amount = Math.Round(inst.Amount, 2),
                            PaymentDate = DateTime.Now,
                            Method = inst.PaymentMethod,
                            Note = "مقدم وتسجيل",
                            ReceiptNumber = $"REC-MOK-{DateTime.Now.Year}-{Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper()}",
                            BranchId = enr.BranchId,
                            UserId = _globalState.CurrentUser?.Id
                        });
                    }
                }

                await context.SaveChangesAsync(cancellationToken);
            }
            
            if (_activityLogService != null)
            {
                string actionDetails = enrollInCurrentCourse && _courseContext.CurrentCourse != null 
                    ? $"تم إضافة متدرب جديد كود: {student.Code} وتسجيله في دورة: {_courseContext.CurrentCourse.Name}"
                    : $"تم إضافة متدرب جديد كود: {student.Code}";

                await _activityLogService.LogActionAsync(
                    "إضافة متدرب",
                    "Student",
                    student.Id.ToString(),
                    actionDetails,
                    _courseContext.CurrentCourse?.Id);
            }

            if (useTransaction && transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateException dbEx)
        {
            if (useTransaction && transaction != null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            
            var innerMsg = dbEx.InnerException?.Message ?? "";
            
            if (innerMsg.Contains("IX_Students_Code") || innerMsg.Contains("UQ") && innerMsg.Contains("Code"))
            {
                throw new InvalidOperationException($"هذا الكود ({student.Code}) مستخدم بالفعل لمتدرب آخر.", dbEx);
            }
            if (innerMsg.Contains("IX_Students_NationalId") || innerMsg.Contains("NationalId"))
            {
                throw new InvalidOperationException($"الرقم القومي ({student.NationalId}) مسجل لمتدرب آخر بالفعل.", dbEx);
            }
            if (innerMsg.Contains("IX_Students_Phone") || innerMsg.Contains("Phone"))
            {
                throw new InvalidOperationException($"رقم الهاتف ({student.Phone}) مسجل لمتدرب آخر بالفعل.", dbEx);
            }
            if (innerMsg.Contains("IX_Enrollments") || innerMsg.Contains("StudentId_CourseId"))
            {
                throw new InvalidOperationException("هذا الطالب مسجل مسبقاً في نفس الدورة التدريبية. لا يمكن تسجيله مرتين.", dbEx);
            }
            throw new InvalidOperationException($"خطأ في قاعدة البيانات أثناء الحفظ.\nالتفاصيل: {innerMsg}", dbEx);
        }
        catch
        {
            if (useTransaction && transaction != null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            throw;
        }
    }

    public async Task UpdateAsync(Student student, CancellationToken cancellationToken = default)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageStudents)
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await UpdateStudentCoreAsync(context, student, cancellationToken);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await UpdateStudentCoreAsync(context, student, cancellationToken);
            });
        }
    }

    private async Task UpdateStudentCoreAsync(AppDbContext context, Student student, CancellationToken cancellationToken)
    {
        // 1. National ID Uniqueness
        if (!string.IsNullOrWhiteSpace(student.NationalId))
        {
            var nid = student.NationalId.Trim();
            var encryptedNid = _securityService.Encrypt(nid);
            if (await context.Students.IgnoreQueryFilters().AnyAsync(s => (s.NationalId == nid || s.NationalId == encryptedNid) && s.Id != student.Id, cancellationToken))
            {
                throw new InvalidOperationException($"عذراً، الرقم القومي ({nid}) مسجل لمتدرب آخر بالفعل.");
            }
        }

        // 2. Phone Uniqueness (within branch)
        var studentBranchId = student.BranchId > 0 ? student.BranchId : _globalState.CurrentBranchId ?? 0;
        if (studentBranchId > 0)
        {
            var rawPhone = (student.Phone ?? string.Empty).Trim();
            var normPhone = _securityService.Normalize(rawPhone);

            if (!string.IsNullOrWhiteSpace(normPhone))
            {
                var phoneConflict = await context.Students
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.BranchId == studentBranchId && 
                                         s.Id != student.Id &&
                                         (s.NormalizedPhone == normPhone || (s.ParentPhone != null && s.ParentPhone.Contains(rawPhone))), 
                                         cancellationToken);

                if (phoneConflict != null)
                {
                    if (phoneConflict.IsDeleted)
                        throw new InvalidOperationException($"رقم الهاتف ({rawPhone}) مسجل لمتدرب في الأرشيف: {phoneConflict.Name}.");

                    throw new InvalidOperationException($"عذراً، رقم الهاتف ({rawPhone}) مسجل بالفعل لمتدرب آخر: {phoneConflict.Name}.");
                }
            }
        }

        student.NormalizedName = _securityService.Normalize(student.Name);
        student.NormalizedPhone = _securityService.Normalize(student.Phone ?? "");

        context.Entry(student).State = EntityState.Modified;
        await context.SaveChangesAsync(cancellationToken);
        
        // NOTIFY UI
        WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
        
        // Log activity
        if (_activityLogService != null)
        {
            await _activityLogService.LogActionAsync(
                "تعديل متدرب",
                "Student",
                student.Id.ToString(),
                $"تم تعديل بيانات المتدرب كود: {student.Code}",
                _courseContext.CurrentCourse?.Id);
        }
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageStudents)
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await DeleteStudentCoreAsync(context, id, cancellationToken);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await DeleteStudentCoreAsync(context, id, cancellationToken);
            });
        }
    }

    private async Task DeleteStudentCoreAsync(AppDbContext context, int id, CancellationToken cancellationToken)
    {
        // OPTIMIZATION: Don't load Enrollments/Installments for delete operation
        // We only need the student record to check permissions and soft delete
        var student = await context.Students
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (student != null)
        {
            if (_globalState.CurrentUser?.Role != UserRole.Admin && _globalState.CurrentBranchId.HasValue && student.BranchId != _globalState.CurrentBranchId.Value)
                throw new InvalidOperationException("غير مسموح بحذف متدرب من فرع آخر.");

            // Soft Delete (Archive)
            student.IsDeleted = true;
            await context.SaveChangesAsync(cancellationToken);

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            
            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "حذف مؤقت (نقل للمحذوفات)",
                    "Student",
                    id.ToString(),
                    $"تم نقل الطالب كود: {student.Code} للمحذوفات",
                    _courseContext.CurrentCourse?.Id);
            }
        }
    }


    public async Task<List<Student>> GetDeletedAsync(CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        var q = context.Students
            .IgnoreQueryFilters()
            .Where(s => s.IsDeleted)
            .AsQueryable();

        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            q = q.Where(s => s.BranchId == branchId);
        }

        return await q.OrderByDescending(s => s.RegistrationDate).ToListAsync(cancellationToken);
    }

    public async Task RestoreAsync(int id, CancellationToken cancellationToken = default)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageStudents)
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");



        using var context = _contextFactory();
        var student = await context.Students.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (student == null) return;

        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
                if (!(_globalState.CurrentBranchId.HasValue && student.BranchId == _globalState.CurrentBranchId.Value))
                    throw new InvalidOperationException("غير مسموح باستعادة متدرب من فرع آخر.");
        }

        // Safety: Check for conflicts before restoring (Name, Phone, Code, National ID)
        var normName = _securityService.Normalize(student.Name);
        var normPhone = _securityService.Normalize(student.Phone ?? "");
        var rawPhone = (student.Phone ?? "").Trim();
        var encryptedNid = student.NationalId; // Already encrypted in DB

        // Sync local normalized fields just in case
        student.NormalizedName = normName;
        student.NormalizedPhone = normPhone;

        var conflict = await context.Students
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => !s.IsDeleted && s.Id != student.Id &&
                                 (
                                     (s.BranchId == student.BranchId && (s.NormalizedName == normName && s.NormalizedPhone == normPhone)) ||
                                     (s.BranchId == student.BranchId && s.NormalizedPhone == normPhone) ||
                                     (s.BranchId == student.BranchId && s.ParentPhone != null && s.ParentPhone.Contains(rawPhone)) ||
                                     s.Code == student.Code ||
                                     (!string.IsNullOrEmpty(encryptedNid) && s.NationalId == encryptedNid)
                                 ),
                cancellationToken);
             
        if (conflict != null)
        {
            string reason = "الاسم والهاتف";
            if (conflict.Code == student.Code) reason = $"الكود ({student.Code})";
            else if (!string.IsNullOrEmpty(encryptedNid) && conflict.NationalId == encryptedNid) reason = "الرقم القومي";
            
            throw new InvalidOperationException($"لا يمكن استعادة الطالب ({student.Name}) لوجود تعارض في ({reason}) مع طالب نشط حالياً ({conflict.Name}).");
        }

        student.IsDeleted = false;
        await context.SaveChangesAsync(cancellationToken);

        // NOTIFY UI
        WeakReferenceMessenger.Default.Send(new StudentChangedMessage());

        if (_activityLogService != null)
        {
            await _activityLogService.LogActionAsync(
                "استعادة متدرب",
                "Student",
                id.ToString(),
                $"تم استعادة الطالب كود: {student.Code} من سلة المحذوفات",
                _courseContext.CurrentCourse?.Id);
        }
    }

    public async Task<bool> HasFinancialRecordsAsync(int id, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        return await context.Payments
            .IgnoreQueryFilters()
            .AnyAsync(p => context.Enrollments.IgnoreQueryFilters().Any(e => e.Id == p.EnrollmentId && e.StudentId == id), cancellationToken);
    }

    public async Task PermanentDeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManageStudents)
            throw new UnauthorizedAccessException("هذا الإجراء غير مسموح لك حسب صلاحياتك.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await PermanentDeleteCoreAsync(context, id, useTransaction: false, cancellationToken);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await PermanentDeleteCoreAsync(context, id, useTransaction: true, cancellationToken);
            });
        }
    }

    private async Task PermanentDeleteCoreAsync(AppDbContext context, int id, bool useTransaction, CancellationToken cancellationToken)
    {
        var student = await context.Students
            .IgnoreQueryFilters()
            .Include(s => s.Enrollments)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (student == null) return;

        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
            if (!(_globalState.CurrentBranchId.HasValue && student.BranchId == _globalState.CurrentBranchId.Value))
                throw new InvalidOperationException("غير مسموح بحذف متدرب نهائياً من فرع آخر.");
        }

        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            // 1. Manually delete all Payments related to this student's enrollments
            // We need to do this because of DeleteBehavior.Restrict on Payments
            var enrollmentIds = student.Enrollments.Select(e => e.Id).ToList();
            var payments = await context.Payments
                .IgnoreQueryFilters()
                .Where(p => enrollmentIds.Contains(p.EnrollmentId))
                .ToListAsync(cancellationToken);
            
            if (payments.Any())
            {
                context.Payments.RemoveRange(payments);
                await context.SaveChangesAsync(cancellationToken);
            }

            // 2. Delete the student 
            // This will cascade to Enrollments and Installments (configured as Cascade in AppDbContext)
            context.Students.Remove(student);
            await context.SaveChangesAsync(cancellationToken);

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "حذف نهائي لمتدرب (مع كامل السجل)",
                    "Student",
                    id.ToString(),
                    $"تم حذف الطالب نهائياً مع كافة سجلاته المالية - كود: {student.Code}",
                    _courseContext.CurrentCourse?.Id);
            }

            if (transaction != null) await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync(cancellationToken);
            var msg = ex.InnerException?.Message ?? ex.Message;
            Serilog.Log.Error(ex, "Error during absolute permanent delete of student {StudentId}", id);
            throw new InvalidOperationException($"فشل الحذف النهائي الشامل من قاعدة البيانات.\nالتفاصيل: {msg}", ex);
        }
    }

    public async Task<Student?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        // Note: Not using AsNoTracking here because we might need to update the entity
        // However, per instruction, applying AsNoTracking to all read methods.
        // If an update is needed, the entity should be re-fetched without AsNoTracking or tracked explicitly.

        var student = await context.Students
            .AsNoTracking() // Applied AsNoTracking
            .AsSplitQuery()
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Course)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Payments)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Installments)
                    .ThenInclude(i => i.Payments)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (student != null)
        {
            if (!string.IsNullOrEmpty(student.NationalId))
                student.NationalId = _securityService.Decrypt(student.NationalId);
            
            // BUG FIX: Ensure calculated fields (remaining balance) are updated for the Details/Profile view
            student.RefreshCalculatedFields(notifyUI: false);
            
            return student;
        }

        // This second query path is for cases where the first query (with global filters) didn't find the student,
        // potentially because it's deleted or in a different branch (if global filter applies branch).
        // It explicitly ignores global filters to find the student regardless of its 'IsDeleted' status.
        var q = context.Students
            .IgnoreQueryFilters() // Critical: Allow viewing deleted students in Recycle Bin
            .AsNoTracking() // Applied AsNoTracking
            .AsSplitQuery()
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Course)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Payments)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Installments)
                    .ThenInclude(i => i.Payments)
            .Where(s => s.Id == id)
            .AsQueryable();

        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            q = q.Where(s => s.BranchId == branchId);
        }

        var deletedStudent = await q.FirstOrDefaultAsync(cancellationToken);
        
        if (deletedStudent != null)
        {
            if (!string.IsNullOrEmpty(deletedStudent.NationalId))
            {
                deletedStudent.NationalId = _securityService.Decrypt(deletedStudent.NationalId);
            }
            
            // BUG FIX: Ensure calculated fields are updated even for deleted students
            deletedStudent.RefreshCalculatedFields(notifyUI: false);
        }

        return deletedStudent;
    }

    public async Task<string> GetNextCodeAsync(CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        return await GetNextCodeInternalAsync(context, cancellationToken);
    }

    private async Task<string> GetNextCodeInternalAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        // ROBUST CODE GENERATION: Use Max logic instead of Count to prevent duplicates after deletions.
        int retryCount = 0;
        while (retryCount < 5)
        {
            // Find the highest numeric code in the system (ignoring filters to see deleted ones too)
            var allCodes = await context.Students
                .IgnoreQueryFilters()
                .Select(s => s.Code)
                .ToListAsync(cancellationToken);

            int maxCode = 0;
            foreach (var code in allCodes)
            {
                if (int.TryParse(code, out int val))
                {
                    if (val > maxCode) maxCode = val;
                }
            }

            var nextCode = (maxCode + 1 + retryCount).ToString();
            
            // Double-check availability for extreme concurrency safety
            if (!await context.Students.IgnoreQueryFilters().AnyAsync(s => s.Code == nextCode, cancellationToken))
            {
                return nextCode;
            }
            retryCount++;
        }
        
        return DateTime.Now.Ticks.ToString().Substring(10);
    }
    public async Task<List<Student>> GetRecentStudentsAsync(int count, CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        var q = context.Students.AsNoTracking();
        
        // FIX: Respect Branch Isolation for recent students
        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            q = q.Where(s => s.BranchId == branchId);
        }

        var list = await q
            .OrderByDescending(s => s.RegistrationDate)
            .Take(count)
            .ToListAsync(cancellationToken);

        foreach (var s in list)
        {
            if (!string.IsNullOrEmpty(s.NationalId))
                s.NationalId = _securityService.Decrypt(s.NationalId);
        }

        return list;
    }

    public async Task<List<Student>> SearchGlobalAsync(string query, ViewModels.StudentListViewModel.SearchFilterType filterType = ViewModels.StudentListViewModel.SearchFilterType.All, CancellationToken cancellationToken = default, bool includeDetails = false)
    {
        if (string.IsNullOrWhiteSpace(query)) return new List<Student>();

        using var context = _contextFactory();
        var normalizedQuery = _securityService.Normalize(query);
        var isNumeric = query.All(char.IsDigit);
        var encryptedId = isNumeric && query.Length >= 10 ? _securityService.Encrypt(query.Trim()) : null;
        
        var q = context.Students.AsNoTracking().AsQueryable();

        switch (filterType)
        {
            case ViewModels.StudentListViewModel.SearchFilterType.Code:
                q = q.Where(s => s.Code.Contains(query));
                break;
            case ViewModels.StudentListViewModel.SearchFilterType.Phone:
                q = q.Where(s => s.NormalizedPhone.Contains(normalizedQuery));
                break;
            case ViewModels.StudentListViewModel.SearchFilterType.NationalId:
                if (encryptedId != null)
                    // Check both encrypted and plain text to handle legacy data and new clear data
                    q = q.Where(s => s.NationalId == encryptedId || s.NationalId == query);
                else
                    q = q.Where(s => s.NationalId == query);
                break;
            case ViewModels.StudentListViewModel.SearchFilterType.Name:
                q = q.Where(s => s.NormalizedName.Contains(normalizedQuery));
                break;
            case ViewModels.StudentListViewModel.SearchFilterType.CallCenter:
                q = q.Where(s => s.CallCenter != null && s.CallCenter.Contains(query));
                break;
            case ViewModels.StudentListViewModel.SearchFilterType.All:
            default:
                if (encryptedId != null)
                {
                    q = q.Where(s => s.NormalizedName.Contains(normalizedQuery) ||
                                     s.NormalizedPhone.Contains(normalizedQuery) ||
                                     (s.CallCenter != null && s.CallCenter.Contains(query)) ||
                                     s.NationalId == encryptedId ||
                                     s.NationalId == query ||
                                     s.Code.Contains(query));
                }
                else
                {
                    q = q.Where(s => s.NormalizedName.Contains(normalizedQuery) ||
                                     s.NormalizedPhone.Contains(normalizedQuery) ||
                                     (s.CallCenter != null && s.CallCenter.Contains(query)) ||
                                     s.Code.Contains(query));
                }
                break;
        }

        var students = await q.OrderBy(s => s.Code.Length)
                              .ThenBy(s => s.Code)
                              .Take(50)
                              .ToListAsync(cancellationToken);

        if (students.Count == 0 || !includeDetails) return students;

        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);
        var ids = students.Select(s => s.Id).ToList();

        var enrollments = await context.Enrollments
            .AsNoTracking()
            .Where(e => ids.Contains(e.StudentId) && !e.IsArchived)
            .Select(e => new
            {
                e.Id,
                e.StudentId,
                e.CourseId,
                Course = new { e.Course.Id, e.Course.Name },
                e.TotalAgreedPrice,
                e.StartDate,
                e.BranchId,
                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd),
                // PERFORMANCE: Inline aggregation (eliminates separate Payment query + legacy fallback JOINs)
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .ToListAsync(cancellationToken);

        var byStudent = enrollments
            .GroupBy(e => e.StudentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var s in students)
        {
            if (!byStudent.TryGetValue(s.Id, out var list))
            {
                s.Enrollments = new List<Enrollment>();
                continue;
            }

            var mapped = new List<Enrollment>(list.Count);
            foreach (var e in list)
            {
                var enrollment = new Enrollment
                {
                    Id = e.Id,
                    StudentId = e.StudentId,
                    CourseId = e.CourseId,
                    Course = new Course { Id = e.Course.Id, Name = e.Course.Name },
                    TotalAgreedPrice = e.TotalAgreedPrice,
                    StartDate = e.StartDate,
                    BranchId = e.BranchId,
                    IsArchived = false
                };
                var totalPaid = Math.Max(0, Math.Round(e.TotalPaid, 2));
                enrollment.ApplyFinancialSnapshot(totalPaid, e.HasOverdue, e.HasUpcoming);
                mapped.Add(enrollment);
            }
            s.Enrollments = mapped;
            
            if (!string.IsNullOrEmpty(s.NationalId))
                s.NationalId = _securityService.Decrypt(s.NationalId);
        }

        return students;
    }

    private async Task<List<Student>> GetByCourseInternalAsync(AppDbContext context, int courseId, int take, CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);

        var rows = await context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == courseId && !e.IsArchived)
            .OrderBy(e => e.Student.RegistrationDate)
            .Select(e => new
            {
                EnrollmentId = e.Id,
                e.Student.Id,
                e.Student.Name,
                e.Student.Code,
                e.Student.Phone,
                e.Student.ParentPhone,
                e.Student.NationalId,
                e.Student.RegistrationDate,
                e.Student.Notes,
                e.Student.CallCenter,
                e.Student.Details,
                e.Student.BranchId,
                e.Student.RowVersion,

                TotalAgreed = e.TotalAgreedPrice,
                InstallmentsCount = e.Installments.Count(),
                NextInstallmentDate = e.Installments
                    .Where(i => !i.IsPaid)
                    .Min(i => (DateTime?)i.DueDate),
                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd),
                // PERFORMANCE: Inline aggregation (eliminates separate Payment query + legacy fallback JOINs)
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                rStudentSerial = e.StudentSerial
            })
            .Take(take)
            .ToListAsync(cancellationToken);

        var list = new List<Student>(rows.Count);
        foreach (var r in rows)
        {
            var student = new Student
            {
                Id = r.Id,
                Name = r.Name,
                Code = r.Code,
                Phone = r.Phone,
                ParentPhone = r.ParentPhone,
                NationalId = r.NationalId,
                RegistrationDate = r.RegistrationDate,
                Notes = r.Notes,
                CallCenter = r.CallCenter,
                Details = r.Details,
                BranchId = r.BranchId,
                RowVersion = r.RowVersion
            };

            var totalPaid = Math.Max(0, Math.Round(r.TotalPaid, 2));
            var remaining = Math.Max(0, Math.Round(r.TotalAgreed - totalPaid, 2));
            student.ApplyCalculatedSnapshot(r.HasOverdue, r.HasUpcoming, remaining, totalPaid, r.InstallmentsCount, r.NextInstallmentDate, notifyUI: false);
            
            // Use stored StudentSerial if available, otherwise fallback to UI SequenceNumber
            student.SequenceNumber = r.rStudentSerial ?? student.SequenceNumber;

            if (!string.IsNullOrEmpty(student.NationalId))
                student.NationalId = _securityService.Decrypt(student.NationalId);

            list.Add(student);
        }

        return list;
    }

    private async Task ApplyCourseSnapshotAsync(AppDbContext context, int courseId, List<Student> students, CancellationToken cancellationToken)
    {
        if (students.Count == 0) return;

        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);
        var studentIds = students.Select(s => s.Id).ToList();

        var rows = await context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == courseId && !e.IsArchived && studentIds.Contains(e.StudentId))
            .Select(e => new
            {
                e.StudentId,
                EnrollmentId = e.Id,
                TotalAgreed = e.TotalAgreedPrice,
                InstallmentsCount = e.Installments.Count(),
                NextInstallmentDate = e.Installments
                    .Where(i => !i.IsPaid)
                    .Min(i => (DateTime?)i.DueDate),
                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd),
                // PERFORMANCE: Inline aggregation (eliminates separate Payment query + legacy fallback JOINs)
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .ToListAsync(cancellationToken);

        var dict = rows.ToDictionary(r => r.StudentId);
        foreach (var s in students)
        {
            if (!dict.TryGetValue(s.Id, out var r))
            {
                s.ApplyCalculatedSnapshot(false, false, 0m, 0m, 0, null, notifyUI: false);
                continue;
            }

            var totalPaid = Math.Max(0, Math.Round(r.TotalPaid, 2));
            var remaining = Math.Max(0, Math.Round(r.TotalAgreed - totalPaid, 2));
            s.ApplyCalculatedSnapshot(r.HasOverdue, r.HasUpcoming, remaining, totalPaid, r.InstallmentsCount, r.NextInstallmentDate, notifyUI: false);
        }
    }

    public async Task RepairNormalizationAsync(CancellationToken cancellationToken = default)
    {
        using var context = _contextFactory();
        
        // Find students that need healing: 
        // 1. Missing normalization (original purpose)
        // 2. NationalId is still encrypted (new purpose - migration to plain text)
        var studentsToRepair = await context.Students
            .Where(s => string.IsNullOrEmpty(s.NormalizedName) || (s.NationalId != null && s.NationalId.Length > 15))
            .Take(200) // Small batches for performance
            .ToListAsync(cancellationToken);

        if (!studentsToRepair.Any()) return;

        bool changed = false;
        foreach (var s in studentsToRepair)
        {
            // Repair Normalization
            if (string.IsNullOrEmpty(s.NormalizedName) || string.IsNullOrEmpty(s.NormalizedPhone))
            {
                s.NormalizedName = _securityService.Normalize(s.Name);
                s.NormalizedPhone = _securityService.Normalize(s.Phone + (s.ParentPhone ?? ""));
                changed = true;
            }
            
            // HEAL NationalId: If it's encrypted, decrypt it and save as PLAIN.
            if (!string.IsNullOrEmpty(s.NationalId) && _securityService.IsEncrypted(s.NationalId))
            {
                try 
                {
                    var decrypted = _securityService.Decrypt(s.NationalId);
                    if (decrypted != s.NationalId) // Successfully decrypted
                    {
                        s.NationalId = decrypted;
                        changed = true;
                    }
                }
                catch { /* Skip corrupted ones */ }
            }
        }

        if (changed)
        {
            await context.SaveChangesAsync(cancellationToken);
        }
    }
}
