using System.IO;
using CenterManagmentSystem.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Data;

/// <summary>
/// سياق قاعدة البيانات المحلية (SQLite) للعمل في وضع عدم الاتصال.
/// يخزن طابور المزامنة ونسخة مخبأة من البيانات الأساسية للقراءة أوفلاين.
/// </summary>
public class LocalDbContext : DbContext
{
    private static readonly string DbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CenterSystem",
        "offline_cache.db"
    );

    public DbSet<SyncQueueItem> SyncQueue { get; set; } = null!;
    public DbSet<SyncIdMapping> SyncIdMappings { get; set; } = null!;

    // Cached copies of essential data for offline reading
    public DbSet<CachedStudent> CachedStudents { get; set; } = null!;
    public DbSet<CachedCourse> CachedCourses { get; set; } = null!;
    public DbSet<CachedBranch> CachedBranches { get; set; } = null!;
    public DbSet<CachedUser> CachedUsers { get; set; } = null!;

    public LocalDbContext() { }

    public LocalDbContext(DbContextOptions<LocalDbContext> options) : base(options) { }

    /// <summary>
    /// Builds a valid SQLite connection string.
    /// CRITICAL: Do NOT add 'Journal Mode' or 'Cache=Shared' here.
    /// - 'Journal Mode' is not a valid keyword for Microsoft.Data.Sqlite (use PRAGMA instead).
    /// - 'Cache=Shared' causes EF Core's SQLite provider to internally inject 'journal mode=wal'
    ///   into the connection pool group key, which then crashes SqliteConnectionStringBuilder
    ///   when the pool entry is reused across sessions.
    /// WAL mode is set via PRAGMA after the connection opens (see ApplyPragmaSettings).
    /// </summary>
    public static string GetConnectionString()
    {
        // CRITICAL: Use Mode=ReadWriteCreate for explicit intent. No Cache=Shared.
        // The pool key will be a clean string that SqliteConnectionStringBuilder can always parse.
        return $"Data Source={DbPath};Mode=ReadWriteCreate;";
    }

    /// <summary>
    /// Configures a DbContextOptionsBuilder for the offline SQLite database with WAL journal mode.
    /// This is the single authoritative way to configure SQLite across the entire application.
    /// </summary>
    public static void ConfigureSqlite(DbContextOptionsBuilder optionsBuilder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        var connectionString = GetConnectionString();
        optionsBuilder.UseSqlite(connectionString, sqliteOptions =>
        {
            sqliteOptions.CommandTimeout(30);
        });
    }

    /// <summary>
    /// Applies PRAGMA settings (WAL mode, etc.) to an open SQLite connection.
    /// Must be called after the connection is opened.
    /// </summary>
    public static void ApplyPragmaSettings(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        cmd.ExecuteNonQuery();
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.IsConfigured) return;
        ConfigureSqlite(optionsBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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

        modelBuilder.Entity<SyncIdMapping>(entity =>
        {
            entity.HasKey(e => e.TempEntityId);
            entity.Property(e => e.ServerId).IsRequired();
            entity.Property(e => e.EntityType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.MappedAt).IsRequired();
            entity.HasIndex(e => e.EntityType);
        });

        modelBuilder.Entity<CachedStudent>(entity =>
        {
            entity.HasKey(e => e.ServerId);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(500);
        });

        modelBuilder.Entity<CachedCourse>(entity =>
        {
            entity.HasKey(e => e.ServerId);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(500);
        });

        modelBuilder.Entity<CachedBranch>(entity =>
        {
            entity.HasKey(e => e.ServerId);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(500);
        });

        modelBuilder.Entity<CachedUser>(entity =>
        {
            entity.HasKey(e => e.ServerId);
            entity.Property(e => e.Username).IsRequired().HasMaxLength(200);
            entity.Property(e => e.PasswordHash).IsRequired();
            entity.HasIndex(e => e.Username);
        });
    }

    /// <summary>
    /// تأكد من إنشاء قاعدة البيانات المحلية وجداولها
    /// </summary>
    public static void EnsureCreated()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);

            // CRITICAL FIX: Clear ALL SQLite connection pools on startup.
            // This eliminates stale pool group entries that were cached from a previous run
            // where the connection string contained 'Cache=Shared' or 'Journal Mode=WAL'.
            // Those old pool entries cause SqliteConnectionStringBuilder to throw:
            // ArgumentException: Connection string keyword 'journal mode' is not supported.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            using var ctx = new LocalDbContext();
            ctx.Database.EnsureCreated();

            // Apply WAL mode via PRAGMA after database is created
            var connection = ctx.Database.GetDbConnection() as SqliteConnection;
            if (connection != null)
            {
                if (connection.State != System.Data.ConnectionState.Open)
                    connection.Open();
                ApplyPragmaSettings(connection);
            }

            // Schema Safety: Ensure new tables are created if upgrading an existing SQLite database
            ctx.Database.ExecuteSqlRaw(@"
                CREATE TABLE IF NOT EXISTS ""SyncIdMappings"" (
                    ""TempEntityId"" TEXT NOT NULL CONSTRAINT ""PK_SyncIdMappings"" PRIMARY KEY,
                    ""ServerId"" INTEGER NOT NULL,
                    ""EntityType"" TEXT NOT NULL,
                    ""MappedAt"" TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ""IX_SyncIdMappings_EntityType"" ON ""SyncIdMappings"" (""EntityType"");

                CREATE TABLE IF NOT EXISTS ""CachedUsers"" (
                    ""ServerId"" INTEGER NOT NULL CONSTRAINT ""PK_CachedUsers"" PRIMARY KEY,
                    ""Username"" TEXT NOT NULL,
                    ""PasswordHash"" TEXT NOT NULL,
                    ""Role"" INTEGER NOT NULL,
                    ""BranchId"" INTEGER NOT NULL,
                    ""CanManageStudents"" INTEGER NOT NULL,
                    ""CanManageCourses"" INTEGER NOT NULL,
                    ""CanManageEnrollments"" INTEGER NOT NULL,
                    ""CanManagePayments"" INTEGER NOT NULL,
                    ""CanViewReports"" INTEGER NOT NULL,
                    ""CanViewFinancialReports"" INTEGER NOT NULL,
                    ""CanManageSettings"" INTEGER NOT NULL,
                    ""CanManageUsers"" INTEGER NOT NULL,
                    ""CanViewActivityLog"" INTEGER NOT NULL,
                    ""CanManageCash"" INTEGER NOT NULL,
                    ""CanManageMessageTemplates"" INTEGER NOT NULL,
                    ""LastSyncedAt"" TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ""IX_CachedUsers_Username"" ON ""CachedUsers"" (""Username"");
            ");

            // Ensure all tables from AppDbContext also exist in the SQLite database so services can run offline smoothly
            try
            {
                using var appDb = AppDbContext.CreateSqliteContext();
                var createScript = appDb.Database.GenerateCreateScript();
                var statements = createScript.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var rawStatement in statements)
                {
                    var statement = rawStatement.Trim();
                    if (string.IsNullOrWhiteSpace(statement)) continue;
                    try
                    {
                        appDb.Database.ExecuteSqlRaw(statement);
                    }
                    catch (Exception ex)
                    {
                        // Ignore table/index already exists errors
                        Serilog.Log.Verbose("LocalDB: Statement skipped/already exists: {Stmt}. Msg: {Msg}", statement, ex.Message);
                    }
                }
                
                // Dynamically ensure SequenceIndex exists in local SQLite mirror
                try
                {
                    appDb.Database.ExecuteSqlRaw("ALTER TABLE \"Installments\" ADD COLUMN \"SequenceIndex\" INTEGER NOT NULL DEFAULT 0;");
                }
                catch
                {
                    // Ignore if column already exists
                }

                // Optimization/Reconciliation for SQLite
                try
                {
                    appDb.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS \"IX_Expenses_Date\" ON \"Expenses\" (\"Date\");");
                    appDb.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS \"IX_Expenses_Date_BranchId\" ON \"Expenses\" (\"Date\", \"BranchId\");");
                    appDb.Database.ExecuteSqlRaw(@"
                        UPDATE Payments
                        SET EnrollmentId = (
                            SELECT i.EnrollmentId
                            FROM Installments i
                            WHERE Payments.InstallmentId = i.Id
                        )
                        WHERE (EnrollmentId = 0 OR EnrollmentId IS NULL)
                          AND EXISTS (
                              SELECT 1
                              FROM Installments i
                              WHERE Payments.InstallmentId = i.Id
                                AND i.EnrollmentId IS NOT NULL
                                AND i.EnrollmentId <> 0
                          );
                    ");
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "LocalDB: Failed to optimize SQLite or backfill EnrollmentId");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "LocalDB: Failed to ensure AppDbContext SQLite tables exist");
            }

            Serilog.Log.Information("LocalDB: SQLite offline cache initialized at {Path}", DbPath);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "LocalDB: Failed to initialize SQLite offline cache");
        }
    }
}

#region Cached Entity Models (Lightweight copies for offline reading)

/// <summary>نسخة مخبأة من بيانات الطالب للقراءة أوفلاين</summary>
public class CachedStudent
{
    public int ServerId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? NationalId { get; set; }
    public int BranchId { get; set; }
    public DateTime LastSyncedAt { get; set; } = DateTime.Now;
}

/// <summary>نسخة مخبأة من بيانات الدورة للقراءة أوفلاين</summary>
public class CachedCourse
{
    public int ServerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int BranchId { get; set; }
    public DateTime LastSyncedAt { get; set; } = DateTime.Now;
}

/// <summary>نسخة مخبأة من بيانات الفرع للقراءة أوفلاين</summary>
public class CachedBranch
{
    public int ServerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public DateTime LastSyncedAt { get; set; } = DateTime.Now;
}

/// <summary>نسخة مخبأة من بيانات المستخدم للدخول أوفلاين</summary>
public class CachedUser
{
    public int ServerId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public int Role { get; set; } // UserRole as int
    public int BranchId { get; set; }
    public bool CanManageStudents { get; set; }
    public bool CanManageCourses { get; set; }
    public bool CanManageEnrollments { get; set; }
    public bool CanManagePayments { get; set; }
    public bool CanViewReports { get; set; }
    public bool CanViewFinancialReports { get; set; }
    public bool CanManageSettings { get; set; }
    public bool CanManageUsers { get; set; }
    public bool CanViewActivityLog { get; set; }
    public bool CanManageCash { get; set; }
    public bool CanManageMessageTemplates { get; set; }
    public DateTime LastSyncedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Maps temporary local entity IDs to permanent server IDs for cross-run sync retry support.
/// This allows the sync engine to resolve entity IDs even after the app restarts.
/// </summary>
public class SyncIdMapping
{
    /// <summary>The temporary entity ID from offline mode (e.g., "Student_Temp_123")</summary>
    public string TempEntityId { get; set; } = string.Empty;

    /// <summary>The permanent server ID after successful sync</summary>
    public int ServerId { get; set; }

    /// <summary>The entity type (Student, Enrollment, Payment, etc.)</summary>
    public string EntityType { get; set; } = string.Empty;

    /// <summary>When this mapping was created</summary>
    public DateTime MappedAt { get; set; } = DateTime.Now;
}

#endregion
