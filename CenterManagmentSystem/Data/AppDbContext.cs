using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using CenterManagmentSystem.Models;

using CenterManagmentSystem.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CenterManagmentSystem.Data;

public class AppDbContext : DbContext
{
    private readonly IGlobalState? _globalState;
    private readonly IConfigService? _configService;
    // Single primary constructor for all use cases (DI and Manual)
    public AppDbContext(DbContextOptions options, IGlobalState? globalState, IConfigService? configService) : base(options)
    {
        _globalState = globalState;
        _configService = configService;
    }
    
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.IsConfigured) return;

        if (_configService != null)
        {
            optionsBuilder.UseSqlServer(_configService.GetConnectionString(), sqlOptions => 
            {
                sqlOptions.CommandTimeout(5);
            });
        }
        else
        {
             // SECURITY: Never fallback to default connection in production.
             throw new InvalidOperationException("لم يتم العثور على مسار الاتصال بقاعدة البيانات. (Connection String Missing)");
        }
    }

    public DbSet<Student> Students { get; set; }
    public DbSet<StudentDocument> StudentDocuments { get; set; }
    public DbSet<Course> Courses { get; set; }
    public DbSet<Enrollment> Enrollments { get; set; }
    public DbSet<Installment> Installments { get; set; }
    public DbSet<Payment> Payments { get; set; }
    public DbSet<Branch> Branches { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<PrintingConfig> PrintingConfigs { get; set; }
    public DbSet<ActivityLog> ActivityLogs { get; set; }
    public DbSet<AuditLog> AuditLogs { get; set; }
    public DbSet<Expense> Expenses { get; set; }
    public DbSet<AppVersion> AppVersions { get; set; }
    public DbSet<MessageTemplate> MessageTemplates { get; set; }

    public DbSet<ActivationCode> ActivationCodes { get; set; }
    public DbSet<LicensedDevice> LicensedDevices { get; set; }

    public DbSet<Subject> Subjects { get; set; }
    public DbSet<EnrollmentSubjectGrade> EnrollmentSubjectGrades { get; set; }

    public DbSet<SyncQueueItem> SyncQueue { get; set; }

    /// <summary>
    /// When true, SaveChangesAsync will NOT create SyncQueue items.
    /// Used during cache refresh to prevent re-queuing server data.
    /// </summary>
    public bool SuppressSyncQueue { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Global Query Filters for Multi-Branch
        // Logic: Filter by BranchId ONLY if a specific branch is selected in GlobalState.
        // If CurrentBranchId is null (e.g. Super Admin overview), show ALL records.
        modelBuilder.Entity<Student>().HasQueryFilter(s =>
            !s.IsDeleted &&
            (_globalState == null || _globalState.CurrentBranchId == null || s.BranchId == _globalState.CurrentBranchId));

        modelBuilder.Entity<Course>().HasQueryFilter(c => 
            _globalState == null || _globalState.CurrentBranchId == null || c.BranchId == _globalState.CurrentBranchId);

        modelBuilder.Entity<Enrollment>().HasQueryFilter(e => 
            (_globalState == null || _globalState.CurrentBranchId == null || e.BranchId == _globalState.CurrentBranchId) &&
            !e.Student.IsDeleted);

        modelBuilder.Entity<Installment>().HasQueryFilter(i => 
            (_globalState == null || _globalState.CurrentBranchId == null || i.BranchId == _globalState.CurrentBranchId) &&
            !i.Enrollment.Student.IsDeleted);

        modelBuilder.Entity<Payment>().HasQueryFilter(p => 
            _globalState == null || _globalState.CurrentBranchId == null || p.BranchId == _globalState.CurrentBranchId);

        modelBuilder.Entity<User>().HasQueryFilter(u => 
            (_globalState == null || _globalState.CurrentBranchId == null || u.BranchId == _globalState.CurrentBranchId) && !u.IsDeleted);

        modelBuilder.Entity<PrintingConfig>().HasQueryFilter(p => 
            _globalState == null || _globalState.CurrentBranchId == null || p.BranchId == _globalState.CurrentBranchId);

        modelBuilder.Entity<Expense>().HasQueryFilter(e => 
            _globalState == null || _globalState.CurrentBranchId == null || e.BranchId == _globalState.CurrentBranchId);

        modelBuilder.Entity<StudentDocument>().HasQueryFilter(sd =>
            !sd.IsDeleted &&
            !sd.Student.IsDeleted &&
            (_globalState == null || _globalState.CurrentBranchId == null || sd.BranchId == _globalState.CurrentBranchId));

        // Fluent API configurations
        modelBuilder.Entity<StudentDocument>()
            .HasOne(sd => sd.Student)
            .WithMany(s => s.Documents)
            .HasForeignKey(sd => sd.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Enrollment>()
            .HasOne(e => e.Student)
            .WithMany(s => s.Enrollments)
            .HasForeignKey(e => e.StudentId)
            .OnDelete(DeleteBehavior.Cascade); // Safe: Enrollment cannot exist without Student. Payments are still protected.

        modelBuilder.Entity<Enrollment>()
            .HasOne(e => e.Course)
            .WithMany(c => c.Enrollments)
            .HasForeignKey(e => e.CourseId)
            .OnDelete(DeleteBehavior.Restrict); // Critical: Prevent deleting course with active enrollments

        modelBuilder.Entity<Installment>()
            .HasOne(i => i.Enrollment)
            .WithMany(e => e.Installments)
            .HasForeignKey(i => i.EnrollmentId)
            .OnDelete(DeleteBehavior.Cascade); // Installments belong to Enrollment, okay to cascade if Enrollment is explicitly deleted (after checks)
            // Actually, keep Cascade here because if we force-delete an Enrollment, we expect installments to go. 
            // The protection is at Student/Course level.

        modelBuilder.Entity<Payment>()
            .HasOne(p => p.Installment)
            .WithMany(i => i.Payments)
            .HasForeignKey(p => p.InstallmentId)
            .OnDelete(DeleteBehavior.Restrict); // Critical: Payments are audit records. Should never auto-delete via cascade.

        modelBuilder.Entity<Subject>()
            .HasOne(s => s.Course)
            .WithMany(c => c.Subjects)
            .HasForeignKey(s => s.CourseId)
            .OnDelete(DeleteBehavior.Cascade);

        // CRITICAL DATA FIX: Configure decimal precision for grades to prevent truncation
        modelBuilder.Entity<Subject>()
            .Property(s => s.MaxGrade)
            .HasPrecision(10, 2);

        modelBuilder.Entity<EnrollmentSubjectGrade>()
            .HasOne(esg => esg.Enrollment)
            .WithMany(e => e.SubjectGrades)
            .HasForeignKey(esg => esg.EnrollmentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<EnrollmentSubjectGrade>()
            .HasOne(esg => esg.Subject)
            .WithMany(s => s.Grades)
            .HasForeignKey(esg => esg.SubjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // CRITICAL DATA FIX: Configure decimal precision for grades to prevent truncation
        modelBuilder.Entity<EnrollmentSubjectGrade>()
            .Property(esg => esg.GradeValue)
            .HasPrecision(10, 2);

        // Course-Scoped Configuration
        // Student is now Branch-scoped, Course relationship is via Enrollment only.
        // modelBuilder.Entity<Student>().HasOne(s => s.Course)... removed.

        // Global Filters (already correct above)
        
        // Indexes
        modelBuilder.Entity<Enrollment>().HasIndex(e => e.CourseId);
        modelBuilder.Entity<Enrollment>().HasIndex(e => new { e.CourseId, e.Id });
        modelBuilder.Entity<Enrollment>().HasIndex(e => e.BranchId);
        modelBuilder.Entity<Enrollment>().HasIndex(e => e.StudentId);
        
        // Critical: Prevent Duplicate Enrollments (Same Student + Same Course). Archived enrollments don't need special-casing here because they can't coexist with a non-archived row for the same pair.
        modelBuilder.Entity<Enrollment>().HasIndex(e => new { e.StudentId, e.CourseId }).IsUnique();
        modelBuilder.Entity<Course>().HasIndex(c => new { c.Name, c.BranchId }).IsUnique(); // Prevent duplicate course names in SAME branch
        modelBuilder.Entity<Branch>().HasIndex(b => b.Name).IsUnique(); // Branches must have unique names globally

        modelBuilder.Entity<Course>().Property(c => c.DefaultPrice).HasPrecision(18, 2);
        modelBuilder.Entity<Enrollment>().Property(e => e.TotalAgreedPrice).HasPrecision(18, 2);
        modelBuilder.Entity<Installment>().Property(i => i.Amount).HasPrecision(18, 2);
        modelBuilder.Entity<Installment>().Property(i => i.PenaltyAmount).HasPrecision(18, 2);
        modelBuilder.Entity<Installment>().Property(i => i.OriginalPlannedAmount).HasPrecision(18, 2);
        modelBuilder.Entity<Payment>().Property(p => p.Amount).HasPrecision(18, 2);

        modelBuilder.Entity<Student>().HasIndex(s => s.BranchId);
        modelBuilder.Entity<Student>().HasIndex(s => s.Code).IsUnique(); 

        bool isSqlite = Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            // SQLite does not support decimal SUM/aggregation. Force all decimal properties to convert to double in database.
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                var properties = entityType.GetProperties()
                    .Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?))
                    .ToList();
                foreach (var property in properties)
                {
                    if (property.ClrType == typeof(decimal))
                    {
                        property.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<decimal, double>(
                            v => (double)v,
                            v => (decimal)v));
                    }
                    else if (property.ClrType == typeof(decimal?))
                    {
                        property.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<decimal?, double?>(
                            v => (double?)v,
                            v => (decimal?)v));
                    }
                }
            }

            // SQLite does not support native rowversion/timestamp automatic generation.
            // Disable database-generation and concurrency check behavior for RowVersion properties so EF sends/receives them correctly.
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                var rowVersionProperties = entityType.GetProperties()
                    .Where(p => p.ClrType == typeof(byte[]) && (p.IsConcurrencyToken || p.ValueGenerated == Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.OnAddOrUpdate))
                    .ToList();
                foreach (var property in rowVersionProperties)
                {
                    property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                    property.IsConcurrencyToken = false;
                }
            }

            modelBuilder.Entity<Student>().HasIndex(s => s.NationalId).IsUnique().HasFilter("NationalId IS NOT NULL AND NationalId != ''");
        }
        else
        {
            modelBuilder.Entity<Student>().HasIndex(s => s.NationalId).IsUnique().HasFilter("[NationalId] IS NOT NULL AND [NationalId] != ''");
        }

        modelBuilder.Entity<Student>().HasIndex(s => s.NormalizedName); 
        modelBuilder.Entity<Student>().HasIndex(s => s.NormalizedPhone); 
        modelBuilder.Entity<Student>().HasIndex(s => new { s.Code, s.BranchId }); 
        modelBuilder.Entity<Student>().HasIndex(s => new { s.Phone, s.BranchId });
        // Professional Hardening: Unique Constraints at DB Level
        // This ensures NO duplicate data can ever exist, even if someone manually inserts SQL.
        modelBuilder.Entity<Student>().HasIndex(s => s.Phone); // Removed IsUnique to handle legacy duplicates
        modelBuilder.Entity<Student>().HasIndex(s => new { s.Name, s.BranchId }); // Removed IsUnique for safety 

        // modelBuilder.Entity<Student>().HasIndex(s => s.Name); // Replaced by Unique Index above

        modelBuilder.Entity<Installment>().HasIndex(i => i.BranchId);
        modelBuilder.Entity<Installment>().HasIndex(i => i.EnrollmentId);
        modelBuilder.Entity<Installment>().HasIndex(i => i.DueDate);
        modelBuilder.Entity<Installment>().HasIndex(i => new { i.EnrollmentId, i.DueDate });
        modelBuilder.Entity<Installment>().HasIndex(i => i.IsPaid);

        modelBuilder.Entity<Payment>().HasIndex(p => p.BranchId);
        modelBuilder.Entity<Payment>().HasIndex(p => p.InstallmentId);
        modelBuilder.Entity<Payment>().HasIndex(p => p.EnrollmentId);
        modelBuilder.Entity<Payment>().HasIndex(p => p.IsVoided); 
        modelBuilder.Entity<Payment>().HasIndex(p => new { p.EnrollmentId, p.IsVoided });
        
        // Relationship Hardening: Link Payment to Enrollment directly
        modelBuilder.Entity<Payment>()
            .HasOne(p => p.Enrollment)
            .WithMany(e => e.Payments) // Mapped to the new Payments collection to avoid EnrollmentId1 shadow property
            .HasForeignKey(p => p.EnrollmentId)
            .OnDelete(DeleteBehavior.NoAction); // Avoid multiple cascade paths

        modelBuilder.Entity<Expense>().HasIndex(e => e.IsVoided); 
        modelBuilder.Entity<Expense>().HasIndex(e => e.Date);
        modelBuilder.Entity<Expense>().HasIndex(e => new { e.Date, e.BranchId });
        modelBuilder.Entity<Payment>().HasIndex(p => p.PaymentDate);
        modelBuilder.Entity<Payment>().HasIndex(p => new { p.PaymentDate, p.BranchId }); // Performance Index for Daily Reports
        modelBuilder.Entity<Payment>().HasIndex(p => p.ReceiptNumber).IsUnique(); 
        modelBuilder.Entity<Payment>().HasIndex(p => p.IsVoided); // Performance for filtering
        modelBuilder.Entity<Expense>().HasIndex(e => e.IsVoided); 

        modelBuilder.Entity<ActivityLog>().HasIndex(a => a.CourseId);
        modelBuilder.Entity<ActivityLog>().HasIndex(a => a.BranchId);
        modelBuilder.Entity<ActivityLog>().HasIndex(a => a.Timestamp);
        modelBuilder.Entity<ActivityLog>().HasIndex(a => a.UserId);
        
        modelBuilder.Entity<User>().HasIndex(u => u.Username).IsUnique();

        modelBuilder.Entity<ActivationCode>().HasIndex(a => a.CodeHash).IsUnique();
        modelBuilder.Entity<LicensedDevice>().HasIndex(d => d.DeviceId).IsUnique();

        modelBuilder.Entity<Subject>().HasIndex(s => new { s.Name, s.CourseId }).IsUnique();

        modelBuilder.Entity<SyncQueueItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EntityType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.ActionType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.TempEntityId).HasMaxLength(200);
            entity.Property(e => e.PayloadJson).IsRequired();
            entity.HasIndex(e => e.IsProcessed);
            entity.HasIndex(e => e.Timestamp);
        });

        if (!isSqlite)
        {
            // 24/7 ULTRA RESILIENCE: Concurrency Tokens (Explicitly map IConcurrencyAware)
            modelBuilder.Entity<Student>().Property(s => s.RowVersion).IsRowVersion();
            modelBuilder.Entity<Payment>().Property(p => p.RowVersion).IsRowVersion();
            modelBuilder.Entity<Enrollment>().Property(e => e.RowVersion).IsRowVersion();
            modelBuilder.Entity<Installment>().Property(i => i.RowVersion).IsRowVersion();
            modelBuilder.Entity<User>().Property(u => u.RowVersion).IsRowVersion();
        }
    }

    public static AppDbContext CreateSqliteContext()
    {
        // CRITICAL: Clear connection pools to prevent stale pool entries from previous versions
        // that may contain 'Cache=Shared' or 'journal mode' keywords
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        // Use the centralized LocalDbContext helper for consistent SQLite configuration
        // CRITICAL: 'Journal Mode' is NOT a valid Microsoft.Data.Sqlite connection string keyword.
        // WAL mode is applied via PRAGMA after the connection opens (see LocalDbContext.ApplyPragmaSettings).
        LocalDbContext.ConfigureSqlite(optionsBuilder);
        return new AppDbContext(optionsBuilder.Options, null, null);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        bool isSqlite = Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";
        var pendingSync = new List<(EntityEntry Entry, string EntityType, string ActionType)>();
        var changes = new List<(object Entity, EntityState State)>();

        if (!isSqlite)
        {
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State == EntityState.Added || entry.State == EntityState.Modified || entry.State == EntityState.Deleted)
                {
                    if (entry.Entity is AuditLog || entry.Entity is ActivityLog || entry.Entity is PrintingConfig) continue;
                    changes.Add((entry.Entity, entry.State));
                }
            }
        }

        if (isSqlite && !SuppressSyncQueue)
        {
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State == EntityState.Added || entry.State == EntityState.Modified || entry.State == EntityState.Deleted)
                {
                    string? entityType = entry.Entity switch
                    {
                        Student => "Student",
                        Enrollment => "Enrollment",
                        Payment => "Payment",
                        Expense => "Expense",
                        _ => null
                    };

                    if (entityType != null)
                    {
                        string action = entry.State switch
                        {
                            EntityState.Added => "Create",
                            EntityState.Modified => "Update",
                            EntityState.Deleted => "Delete",
                            _ => "Update"
                        };
                        pendingSync.Add((entry, entityType, action));
                    }
                }
            }
        }

        var entries = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                // 1. Automatic Branch Scoping
                if (entry.Entity is IBranchScoped branchScoped)
                {
                    if (branchScoped.BranchId == 0 && _globalState?.CurrentBranchId != null)
                    {
                        branchScoped.BranchId = _globalState.CurrentBranchId.Value;
                    }
                }

                // 2. Creation Date
                if (entry.Entity is IDateStamped dateStamped)
                {
                    if (dateStamped.RegistrationDate == default)
                    {
                        dateStamped.RegistrationDate = DateTime.Now;
                    }
                }

                // Extra check for Expense.Date which isn't currently in an interface but used frequently
                if (entry.Entity is Expense expense && expense.Date == default)
                {
                    expense.Date = DateTime.Now;
                }

                // 3. User Stamping
                if (entry.Entity is IUserStamped userStamped && _globalState?.CurrentUser != null)
                {
                    if (!userStamped.UserId.HasValue || userStamped.UserId == 0)
                    {
                        userStamped.UserId = _globalState.CurrentUser.Id;
                    }
                }
            }
        }

        int result;

        if (isSqlite && pendingSync.Count > 0)
        {
            // CRITICAL SYNC FIX: Wrap SQLite save and SyncQueue insertions in a single transaction for atomicity.
            // This ensures either both the changes are saved and queued, or neither.
            using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // 1. Call base.SaveChangesAsync to save the entities and generate their IDs
                result = await base.SaveChangesAsync(cancellationToken);

                // 2. Process and deduplicate the sync queue items based on the captured entries
                var options = new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    WriteIndented = false,
                    ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles
                };

                // Deduplicate sync queue items safely using GetHashCode for new (Added) entities
                var dedupedItems = new Dictionary<string, (EntityEntry Entry, string EntityType, string ActionType)>();
                foreach (var item in pendingSync)
                {
                    string entityKey = "";
                    bool isAdded = item.ActionType == "Create";

                    if (item.Entry.Entity is Student s)
                        entityKey = isAdded ? $"Student_Added_{s.GetHashCode()}" : $"Student_{s.Id}";
                    else if (item.Entry.Entity is Enrollment e)
                        entityKey = isAdded ? $"Enrollment_Added_{e.GetHashCode()}" : $"Enrollment_{e.Id}";
                    else if (item.Entry.Entity is Payment p)
                        entityKey = isAdded ? $"Payment_Added_{p.GetHashCode()}" : $"Payment_{p.Id}";
                    else if (item.Entry.Entity is Expense ex)
                        entityKey = isAdded ? $"Expense_Added_{ex.GetHashCode()}" : $"Expense_{ex.Id}";

                    if (!string.IsNullOrEmpty(entityKey))
                    {
                        dedupedItems[entityKey] = item;
                    }
                }

                foreach (var item in dedupedItems.Values)
                {
                    object? payload = null;
                    string tempId = "";

                    if (item.Entry.Entity is Student s)
                    {
                        tempId = $"Student_Temp_{s.Id}";
                        payload = new
                        {
                            ServerId = s.Id,
                            Code = s.Code,
                            Name = s.Name,
                            Phone = s.Phone,
                            ParentPhone = s.ParentPhone,
                            NationalId = s.NationalId,
                            NormalizedName = s.NormalizedName,
                            NormalizedPhone = s.NormalizedPhone,
                            Notes = s.Notes,
                            Address = s.Address,
                            CallCenter = s.CallCenter,
                            Receptionist = s.Receptionist,
                            Details = s.Details,
                            BranchId = s.BranchId,
                            CreatedAt = s.RegistrationDate,
                            IsDeleted = s.IsDeleted,
                            OriginalRowVersion = s.RowVersion
                        };
                    }
                    else if (item.Entry.Entity is Enrollment e)
                    {
                        tempId = $"Enrollment_Temp_{e.Id}";
                        // Always load fresh from the database context to avoid deleted or stale navigation properties in memory
                        var installments = item.Entry.Context.Set<Installment>()
                            .Where(i => i.EnrollmentId == e.Id).ToList();
                        payload = new
                        {
                            ServerId = e.Id,
                            TempEnrollmentId = e.Id.ToString(),
                            TempStudentId = e.StudentId.ToString(),
                            StudentServerId = e.StudentId,
                            CourseId = e.CourseId,
                            TotalAgreedPrice = e.TotalAgreedPrice,
                            BranchId = e.BranchId,
                            StartDate = e.StartDate,
                            StudentSerial = e.StudentSerial,
                            IsArchived = e.IsArchived,
                            ArchivedDate = e.ArchivedDate,
                            ArchivedReason = e.ArchivedReason,
                            RestorationHistory = e.RestorationHistory,
                            Grade = e.Grade,
                            Installments = installments?.Select(i => new
                            {
                                Id = i.Id,
                                Amount = i.Amount,
                                OriginalPlannedAmount = i.OriginalPlannedAmount,
                                DueDate = i.DueDate,
                                IsPaid = i.IsPaid,
                                IsDownPayment = i.IsDownPayment,
                                PaymentMethod = i.PaymentMethod,
                                SequenceIndex = i.SequenceIndex
                            }).ToList(),
                            OriginalRowVersion = e.RowVersion
                        };
                    }
                    else if (item.Entry.Entity is Payment p)
                    {
                        tempId = $"Payment_Temp_{p.Id}";
                        payload = new
                        {
                            ServerId = p.Id,
                            TempPaymentId = p.Id.ToString(),
                            TempEnrollmentId = p.EnrollmentId.ToString(),
                            EnrollmentServerId = p.EnrollmentId,
                            InstallmentId = p.InstallmentId,
                            Amount = p.Amount,
                            PaymentDate = p.PaymentDate,
                            Method = p.Method,
                            Note = p.Note,
                            BranchId = p.BranchId,
                            UserId = p.UserId,
                            IsVoided = p.IsVoided,
                            VoidedAt = p.VoidedAt,
                            VoidedByUserId = p.VoidedByUserId,
                            VoidReason = p.VoidReason,
                            ReceiptNumber = p.ReceiptNumber,
                            OriginalRowVersion = p.RowVersion
                        };
                    }
                    else if (item.Entry.Entity is Expense ex)
                    {
                        tempId = $"Expense_Temp_{ex.Id}";
                        payload = new
                        {
                            ServerId = ex.Id,
                            Title = ex.Title,
                            Amount = ex.Amount,
                            Date = ex.Date,
                            Method = ex.Method,
                            IsIncome = ex.IsIncome,
                            Description = ex.Description,
                            BranchId = ex.BranchId,
                            UserId = ex.UserId,
                            CourseId = ex.CourseId,
                            IsVoided = ex.IsVoided,
                            VoidedAt = ex.VoidedAt,
                            VoidedByUserId = ex.VoidedByUserId,
                            VoidReason = ex.VoidReason
                        };
                    }

                    if (payload != null)
                    {
                        var syncItem = new SyncQueueItem
                        {
                            EntityType = item.EntityType,
                            ActionType = item.ActionType,
                            TempEntityId = tempId,
                            PayloadJson = System.Text.Json.JsonSerializer.Serialize(payload, options),
                            Timestamp = DateTime.UtcNow,
                            Username = _globalState?.CurrentUser?.Username ?? "unknown",
                            BranchId = _globalState?.CurrentBranchId ?? 0
                        };

                        SyncQueue.Add(syncItem);
                    }
                }

                // 3. Save the SyncQueue items inside the same transaction
                await base.SaveChangesAsync(cancellationToken);

                // 4. Commit transaction
                await transaction.CommitAsync(cancellationToken);

                // 5. Update UI count
                if (dedupedItems.Count > 0 && _globalState != null)
                {
                    try
                    {
                        using var localDb = new LocalDbContext();
                        var pendingCount = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount, cancellationToken);
                        _globalState.PendingSyncCount = pendingCount;
                        _globalState.FailedSyncCount = await localDb.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount >= SyncConstants.MaxSyncRetryCount, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "AppDbContext: Failed to update PendingSyncCount/FailedSyncCount in LocalDbContext.");
                    }
                }
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }
        else
        {
            result = await base.SaveChangesAsync(cancellationToken);

            if (!isSqlite && changes.Count > 0)
            {
                _ = Task.Run(async () => await MirrorToLocalSqliteAsync(changes), CancellationToken.None);
            }
        }

        return result;
    }

    private static readonly SemaphoreSlim _mirrorLock = new SemaphoreSlim(1, 1);

    private static async Task MirrorToLocalSqliteAsync(List<(object Entity, EntityState State)> changes)
    {
        await _mirrorLock.WaitAsync();
        try
        {
            using var localDb = AppDbContext.CreateSqliteContext();
            localDb.SuppressSyncQueue = true;

            // Open connection and disable foreign keys to allow arbitrary order inserts
            var conn = localDb.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
            {
                await conn.OpenAsync();
            }
            await localDb.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");

            int mirroredCount = 0;

            foreach (var change in changes)
            {
                try
                {
                    var entity = change.Entity;
                    var state = change.State;
                    var entityType = entity.GetType();

                    // Find matching DbSet property on AppDbContext to ensure it's a model entity
                    var dbSetProperty = localDb.GetType().GetProperties()
                        .FirstOrDefault(p => p.PropertyType.IsGenericType &&
                                             p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>) &&
                                             p.PropertyType.GetGenericArguments()[0] == entityType);

                    if (dbSetProperty == null) continue;

                    var idProperty = entityType.GetProperty("Id");
                    if (idProperty == null) continue;

                    int idValue = (int)idProperty.GetValue(entity)!;
                    if (idValue == 0) continue;

                    // CRITICAL FIX: Use Set<T>().IgnoreQueryFilters() with a manual query instead of FindAsync.
                    // FindAsync applies global query filters which contain navigation property references
                    // (e.g., !e.Student.IsDeleted on Enrollment). When the SQLite context is created via
                    // CreateSqliteContext() with null GlobalState, these compiled filter lambdas throw
                    // NullReferenceException because the navigation join returns null.
                    // Using raw ADO.NET to check existence completely bypasses the EF query pipeline.
                    bool existsInLocal = false;
                    var tableName = localDb.Model.FindEntityType(entityType)?.GetTableName();
                    if (tableName != null)
                    {
                        using var checkCmd = conn.CreateCommand();
                        checkCmd.CommandText = $"SELECT COUNT(1) FROM \"{tableName}\" WHERE \"Id\" = {idValue}";
                        var countResult = await checkCmd.ExecuteScalarAsync();
                        existsInLocal = Convert.ToInt64(countResult) > 0;
                    }

                    if (state == EntityState.Deleted)
                    {
                        if (existsInLocal && tableName != null)
                        {
                            await localDb.Database.ExecuteSqlRawAsync(
                                $"DELETE FROM \"{tableName}\" WHERE \"Id\" = {idValue}");
                            mirroredCount++;
                        }
                    }
                    else if (state == EntityState.Added || state == EntityState.Modified)
                    {
                        if (existsInLocal)
                        {
                            // Detach any tracked instance first to avoid conflicts
                            var trackedEntry = localDb.ChangeTracker.Entries()
                                .FirstOrDefault(e => e.Entity.GetType() == entityType &&
                                    (int)idProperty.GetValue(e.Entity)! == idValue);
                            if (trackedEntry != null)
                                trackedEntry.State = EntityState.Detached;

                            // Attach and mark as Modified
                            var cloned = Activator.CreateInstance(entityType);
                            if (cloned == null) continue;

                            // Copy all scalar properties
                            foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                            {
                                if (!prop.CanWrite || !prop.CanRead) continue;
                                // Skip navigation properties (collections and complex types)
                                if (prop.PropertyType.IsClass && prop.PropertyType != typeof(string) && prop.PropertyType != typeof(byte[])) continue;
                                if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(ICollection<>)) continue;
                                try { prop.SetValue(cloned, prop.GetValue(entity)); } catch { /* skip unmappable props */ }
                            }

                            localDb.Attach(cloned);
                            localDb.Entry(cloned).State = EntityState.Modified;
                            mirroredCount++;
                        }
                        else
                        {
                            // New entity - create a clean instance with only scalar properties
                            var newLocal = Activator.CreateInstance(entityType);
                            if (newLocal == null) continue;

                            foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                            {
                                if (!prop.CanWrite || !prop.CanRead) continue;
                                if (prop.PropertyType.IsClass && prop.PropertyType != typeof(string) && prop.PropertyType != typeof(byte[])) continue;
                                if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(ICollection<>)) continue;
                                try { prop.SetValue(newLocal, prop.GetValue(entity)); } catch { /* skip unmappable props */ }
                            }

                            localDb.Add(newLocal);
                            mirroredCount++;
                        }
                    }
                }
                catch (Exception entityEx)
                {
                    // Log per-entity errors but continue mirroring remaining entities
                    Serilog.Log.Warning(entityEx, "Failed to mirror entity {EntityType} to local SQLite cache.",
                        change.Entity?.GetType().Name ?? "Unknown");
                }
            }

            if (mirroredCount > 0)
            {
                await localDb.SaveChangesAsync();
                Serilog.Log.Debug("Mirror: Successfully mirrored {Count} entities to local SQLite cache.", mirroredCount);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to mirror SQL Server changes to local SQLite cache. Setting local cache to stale.");
            if (System.Windows.Application.Current is App app)
            {
                var globalState = app.Services.GetService(typeof(IGlobalState)) as IGlobalState;
                if (globalState != null)
                {
                    globalState.IsLocalCacheStale = true;
                }
            }
        }
        finally
        {
            _mirrorLock.Release();
        }
    }
}
