using System.IO;
using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using CenterManagmentSystem.Data;
using Microsoft.Data.SqlClient;
using System.Data;
using Microsoft.EntityFrameworkCore;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IMaintenanceService
{
    Task<(bool Success, string Message)> BackupDatabaseAsync();
    Task<(bool Success, string Message)> PerformSilentBackupAsync(string backupPath);
    Task<(bool Success, string Message)> PerformSilentAutoBackupAsync(string backupPath);
    Task<(bool Success, string Message)> RestoreDatabaseAsync();
    Task<(bool Success, string Message)> TestDatabaseConnectionAsync();
    Task<(bool Success, string Message)> ResetFactoryDataAsync(int branchId);
    Task<(bool Success, string Message)> DeleteBranchPermanentlyAsync(int branchId);
    Task<(bool Success, string Message)> ValidateBackupIntegrityAsync(string backupPath);
    Task<(bool Success, string Message)> TestRestoreAsync(string backupPath);
    Task<(bool Success, string Message, int Fixed)> RepairAllInstallmentsAsync();
    Task<(bool Success, string Message)> ScanFinancialIntegrityAsync();
    Task<(bool Success, string Message)> WipeAllDataAsync();
    Task<(bool Success, string Message)> ImportActualDataAsync();
    Task<(bool Success, string Message)> ExecuteSqlScriptAsync(string scriptPath);
    Task<(bool Success, string Message)> CompactDatabaseAsync();
    Task<(bool Success, string Message)> OptimizeDatabaseAsync();
    Task<(bool Success, string Message)> PurgeOldActivityLogsAsync(int monthsToKeep = 6);
    Task<(bool Success, string Message)> ReindexStudentCodesAsync();
    Task<(bool Success, string Message)> RepairCourseSerialsAsync();
}

public class MaintenanceService : IMaintenanceService
{
    private readonly IConfigService _configService;
    private readonly AppDbContext? _context; // Optional, mainly for DI scoping if needed, but we use direct SQL connections here.
    private readonly IActivityLogService? _activityLogService; // Injected for auditing
    private readonly IGlobalState? _globalState;

    public MaintenanceService(IConfigService configService, AppDbContext? context = null, IActivityLogService? activityLogService = null, IGlobalState? globalState = null)
    {
        _configService = configService;
        _context = context;
        _activityLogService = activityLogService;
        _globalState = globalState;
    }

    private bool IsAdmin() => _globalState?.CurrentUser?.Role == UserRole.Admin;

    private (bool Success, string Message) DenyIfNotAdmin(string message)
    {
        if (!IsAdmin())
        {
            return (false, message);
        }

        return (true, string.Empty);
    }

    public async Task<(bool Success, string Message)> BackupDatabaseAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، النسخ الاحتياطي مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "SQL Server Backup (*.bak)|*.bak|All Files (*.*)|*.*",
                FileName = $"CenterDB_Backup_{DateTime.Now:yyyyMMdd_HHmm}.bak",
                Title = "اختر موقع النسخة الاحتياطية"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                 return await PerformSilentBackupAsync(saveFileDialog.FileName);
            }
            return (false, "تم إلغاء العملية.");
        }
        catch (Exception ex)
        {
            return (false, $"فشل إنشاء النسخة الاحتياطية: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> ScanFinancialIntegrityAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، فحص سلامة الحسابات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);

            // We intentionally IGNORE query filters to scan ALL branches and ALL data.
            var enrollments = context.Enrollments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(e => !e.IsArchived);

            var enrollmentBasics = await enrollments
                .Select(e => new { e.Id, e.TotalAgreedPrice })
                .ToListAsync();

            if (enrollmentBasics.Count == 0)
            {
                return (true, "لا توجد اشتراكات للفحص.");
            }

            var enrollmentIds = enrollmentBasics.Select(e => e.Id).ToList();

            // Baseline sum per enrollment (Amount is the true plan baseline)
            var baselineByEnrollment = await context.Installments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(i => enrollmentIds.Contains(i.EnrollmentId))
                .GroupBy(i => i.EnrollmentId)
                .Select(g => new
                {
                    EnrollmentId = g.Key,
                    BaselineSum = g.Sum(x => (decimal?)(x.Amount)) ?? 0m
                })
                .ToListAsync();

            var baselineDict = baselineByEnrollment.ToDictionary(x => x.EnrollmentId, x => Math.Round(x.BaselineSum, 2));

            // Total paid per enrollment computed from Payments joined to Installments (robust even if Payment.EnrollmentId is null)
            var paidByEnrollment = await context.Payments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => !p.IsVoided)
                .Join(
                    context.Installments.IgnoreQueryFilters().AsNoTracking(),
                    p => p.InstallmentId,
                    i => i.Id,
                    (p, i) => new { i.EnrollmentId, p.Amount })
                .Where(x => enrollmentIds.Contains(x.EnrollmentId))
                .GroupBy(x => x.EnrollmentId)
                .Select(g => new { EnrollmentId = g.Key, TotalPaid = g.Sum(x => (decimal?)x.Amount) ?? 0m })
                .ToListAsync();

            var paidDict = paidByEnrollment.ToDictionary(x => x.EnrollmentId, x => Math.Max(0, Math.Round(x.TotalPaid, 2)));

            // DownPayment marked as paid but has no non-voided payments
            var dpPaidNoPayment = await context.Installments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(i => enrollmentIds.Contains(i.EnrollmentId) && i.IsDownPayment && i.IsPaid)
                .Select(i => new
                {
                    i.EnrollmentId,
                    i.Id,
                    HasAnyRealPayment = i.Payments.Any(p => !p.IsVoided)
                })
                .Where(x => !x.HasAnyRealPayment)
                .ToListAsync();

            int enrollmentsWithDrift = 0;
            int enrollmentsOverpaid = 0;
            var missingDpEnrollmentIds = dpPaidNoPayment.Select(x => x.EnrollmentId).Distinct().ToList();
            int enrollmentsWithMissingDownPaymentPayments = missingDpEnrollmentIds.Count;

            var driftSamples = new List<string>(10);
            var overpaidSamples = new List<string>(10);
            var missingDpSamples = missingDpEnrollmentIds.Take(10).ToList();

            foreach (var e in enrollmentBasics)
            {
                var totalAgreed = Math.Max(0, Math.Round(e.TotalAgreedPrice, 2));
                baselineDict.TryGetValue(e.Id, out var baselineSum);
                paidDict.TryGetValue(e.Id, out var totalPaid);

                if (Math.Abs(baselineSum - totalAgreed) > 1.0m)
                {
                    enrollmentsWithDrift++;
                    if (driftSamples.Count < 10)
                    {
                        var delta = Math.Round(baselineSum - totalAgreed, 2);
                        driftSamples.Add($"{e.Id} (Δ={delta:N2})");
                    }
                }

                if (totalPaid > (totalAgreed + 0.05m))
                {
                    enrollmentsOverpaid++;
                    if (overpaidSamples.Count < 10)
                    {
                        overpaidSamples.Add($"{e.Id} (Paid={totalPaid:N2}, Agreed={totalAgreed:N2})");
                    }
                }
            }

            var message =
                $"نتيجة فحص سلامة الحسابات:\n" +
                $"- إجمالي الاشتراكات المفحوصة: {enrollmentBasics.Count}\n" +
                $"- اشتراكات بها اختلاف (Drift) بين السعر وخطة الأقساط: {enrollmentsWithDrift}\n" +
                $"- اشتراكات بها Overpayment (مدفوع أكبر من السعر): {enrollmentsOverpaid}\n" +
                $"- اشتراكات بها مقدم متعلم مدفوع بدون Payment: {enrollmentsWithMissingDownPaymentPayments}\n";

            if (driftSamples.Count > 0)
                message += $"\nأمثلة Drift (EnrollmentId): {string.Join(", ", driftSamples)}\n";
            if (overpaidSamples.Count > 0)
                message += $"\nأمثلة Overpayment (EnrollmentId): {string.Join(", ", overpaidSamples)}\n";
            if (missingDpSamples.Count > 0)
                message += $"\nأمثلة مقدم بدون Payment (EnrollmentId): {string.Join(", ", missingDpSamples)}\n";

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "فحص سلامة الحسابات",
                    "System",
                    "0",
                    $"Financial integrity scan completed. Total={enrollmentBasics.Count}, Drift={enrollmentsWithDrift}, Overpaid={enrollmentsOverpaid}, MissingDownPaymentPayments={enrollmentsWithMissingDownPaymentPayments}");
            }

            return (true, message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Financial integrity scan failed");
            return (false, $"فشل فحص سلامة الحسابات: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> PerformSilentBackupAsync(string backupPath)
    {
        var auth = DenyIfNotAdmin("عذراً، النسخ الاحتياطي مسموح للمدير العام (Admin) فقط.");
        if (!auth.Success) return auth;

        return await PerformSilentBackupCoreAsync(backupPath);
    }

    public async Task<(bool Success, string Message)> PerformSilentAutoBackupAsync(string backupPath)
    {
        return await PerformSilentBackupCoreAsync(backupPath);
    }

    private async Task<(bool Success, string Message)> PerformSilentBackupCoreAsync(string backupPath)
    {
        string? tempBackupPath = null;
        try
        {
            var connectionString = _configService.GetConnectionString();
            var databaseName = _configService.Settings.DatabaseName;

            // If SQL Server is remote, any local disk path (like C:\Users\Public\...) is local to the SERVER,
            // not this client machine. In that case we can only backup to a network share (UNC path) that the
            // SQL Server service account can access.
            var sqlDataSource = new SqlConnectionStringBuilder(connectionString).DataSource;
            var isLocalServer = IsLocalSqlServer(sqlDataSource);
            var isUncPath = backupPath.StartsWith("\\\\", StringComparison.OrdinalIgnoreCase);

            if (!isLocalServer && !isUncPath)
            {
                return (false,
                    "فشل النسخ الاحتياطي: قاعدة البيانات على سيرفر آخر.\n" +
                    "لا يمكن حفظ النسخة الاحتياطية في مسار محلي على جهاز العميل.\n\n" +
                    "الحل: اختر مسار شبكة (UNC) يمكن لـ SQL Server الوصول إليه مثل:\n" +
                    "\\\\SERVER\\Share\\Backups\\CenterDB.bak\n\n" +
                    "أو شغّل النسخ الاحتياطي على نفس جهاز السيرفر (أو فعّل AutoBackupRunOnThisMachine على السيرفر)."
                );
            }

            // FIX: SQL Server Service lacks permissions to private user folders (Desktop, AppData).
            // C:\Users\Public is the most reliable "Neutral Zone" accessible to both.
            if (isLocalServer)
            {
                var publicBridgeFolder = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", "CenterDB_Temp");
                Directory.CreateDirectory(publicBridgeFolder);
                tempBackupPath = Path.Combine(publicBridgeFolder, $"temp_{Guid.NewGuid():N}.bak");
            }
            else
            {
                // Remote server: write directly to the network path.
                tempBackupPath = backupPath;
            }

            try
            {
                var destDir = Path.GetDirectoryName(backupPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                    Directory.CreateDirectory(destDir);
            }
            catch
            {
                // Best effort; directory might be inaccessible (e.g., permissions on network share).
            }

            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();

                // 1. SECURE & OPTIMIZED BACKUP to PUBLIC BRIDGE
                var backupQuery = $"BACKUP DATABASE [{databaseName.Replace("]", "]]")}] TO DISK = @path WITH FORMAT, INIT, NAME = @name, SKIP, NOREWIND, NOUNLOAD, CHECKSUM, STATS = 10";

                using (var command = new SqlCommand(backupQuery, connection))
                {
                    command.Parameters.AddWithValue("@path", tempBackupPath);
                    command.Parameters.AddWithValue("@name", $"Full Backup of {databaseName}");
                    command.CommandTimeout = 600;
                    command.ExecuteNonQuery();
                }

                // 2. VERIFY
                var verifyQuery = $"RESTORE VERIFYONLY FROM DISK = @path";
                using (var verifyCmd = new SqlCommand(verifyQuery, connection))
                {
                    verifyCmd.Parameters.AddWithValue("@path", tempBackupPath);
                    verifyCmd.CommandTimeout = 600;
                    verifyCmd.ExecuteNonQuery();
                }
            });

            if (isLocalServer)
            {
                // 3. MOVE to final destination (Application has perm, SQL might not)
                if (!File.Exists(tempBackupPath))
                {
                    return (false,
                        "فشل النسخ الاحتياطي: SQL Server لم يتمكن من إنشاء ملف النسخة المؤقتة.\n" +
                        $"المسار المؤقت: {tempBackupPath}\n\n" +
                        "غالباً بسبب صلاحيات خدمة SQL Server على هذا المسار.");
                }

                if (File.Exists(backupPath)) File.Delete(backupPath);
                File.Move(tempBackupPath, backupPath);
            }

            Serilog.Log.Information("Backup: Successfully created and verified {Path}.", backupPath);

            return (true, $"تم إنشاء النسخة الاحتياطية والتحقق من سلامتها بنجاح!\nالموقع: {backupPath}");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Backup: Failed to {Path}", backupPath);
            return (false, $"فشل النسخ الاحتياطي: {ex.Message}\n\nنصيحة: تأكد من تشغيل SQL Server Express كـ LocalSystem أو حفظ النسخة في قرص آخر غير C.");
        }
        finally
        {
            if (tempBackupPath != null && File.Exists(tempBackupPath) && tempBackupPath != backupPath)
            {
                try { File.Delete(tempBackupPath); } catch { }
            }
        }
    }

    private static bool IsLocalSqlServer(string? dataSource)
    {
        var host = ExtractHost(dataSource);
        if (string.IsNullOrWhiteSpace(host))
            return false;

        if (host == "." || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals("127.0.0.1"))
            return true;

        if (host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            var localIps = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();

            if (IPAddress.TryParse(host, out var ip))
                return localIps.Any(a => a.Equals(ip));

            try
            {
                var resolved = Dns.GetHostAddresses(host)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .ToList();

                return resolved.Any(r => localIps.Any(l => l.Equals(r)));
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private static string? ExtractHost(string? serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return null;

        var s = serverName.Trim();
        // Typical forms:
        //  - "100.93.203.29,1433"
        //  - ".\\SQLEXPRESS"
        //  - "localhost"
        //  - "SERVER\\INSTANCE"
        if (s.StartsWith(@".\"))
            return ".";

        var comma = s.IndexOf(',');
        if (comma >= 0)
            s = s.Substring(0, comma);

        var backslash = s.IndexOf('\\');
        if (backslash >= 0)
            s = s.Substring(0, backslash);

        return s;
    }

    public async Task<(bool Success, string Message)> ValidateBackupIntegrityAsync(string backupPath)
    {
        try
        {
            if (!File.Exists(backupPath)) return (false, "الملف غير موجود.");

            var connectionString = _configService.GetConnectionString();
            await Task.Run(() =>
            {
                var masterConnBuilder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
                using var connection = new SqlConnection(masterConnBuilder.ConnectionString);
                connection.Open();

                // RESTORE VERIFYONLY
                using var cmd = new SqlCommand("RESTORE VERIFYONLY FROM DISK = @path", connection);
                cmd.Parameters.AddWithValue("@path", backupPath);
                cmd.CommandTimeout = 300;
                cmd.ExecuteNonQuery();
            });

            Serilog.Log.Information("Maintenance: Backup integrity verified for {Path}", backupPath);
            return (true, "سلامة النسخة الاحتياطية مؤكدة.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Maintenance: Backup integrity check failed for {Path}", backupPath);
            return (false, $"فحص السلامة فشل: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> TestRestoreAsync(string backupPath)
    {
        string testDbName = $"CenterDB_TestRestore_{Guid.NewGuid():N}";
        var connectionString = _configService.GetConnectionString();
        var masterConnBuilder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        try
        {
            if (!File.Exists(backupPath)) return (false, "الملف غير موجود.");

            await Task.Run(() =>
            {
                using var connection = new SqlConnection(masterConnBuilder.ConnectionString);
                connection.Open();

                // 1. Get Logical Names
                var logicalFiles = new List<(string LogicalName, string Type)>();
                using (var cmdFileList = new SqlCommand("RESTORE FILELISTONLY FROM DISK = @path", connection))
                {
                    cmdFileList.Parameters.AddWithValue("@path", backupPath);
                    using var reader = cmdFileList.ExecuteReader();
                    while (reader.Read())
                    {
                        logicalFiles.Add((reader["LogicalName"].ToString()!, reader["Type"].ToString()!));
                    }
                }

                // 2. Prepare MOVE paths to temporary files
                var tempFolder = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", "CenterDB_Test");
                Directory.CreateDirectory(tempFolder);
                
                var moveStatements = new List<string>();
                foreach (var file in logicalFiles)
                {
                    var suffix = file.Type == "L" ? ".ldf" : ".mdf";
                    var physPath = Path.Combine(tempFolder, $"{testDbName}_{file.LogicalName}{suffix}");
                    moveStatements.Add($"MOVE '{file.LogicalName}' TO '{physPath}'");
                }

                // 3. Perform Test Restore
                var sql = $"RESTORE DATABASE [{testDbName}] FROM DISK = @path WITH RECOVERY, {string.Join(", ", moveStatements)}";
                using (var cmdRestore = new SqlCommand(sql, connection))
                {
                    cmdRestore.Parameters.AddWithValue("@path", backupPath);
                    cmdRestore.CommandTimeout = 600;
                    cmdRestore.ExecuteNonQuery();
                }

                // 4. Drop Test DB immediately
                using (var cmdDrop = new SqlCommand($"DROP DATABASE [{testDbName}]", connection))
                {
                    cmdDrop.ExecuteNonQuery();
                }

                // 5. Cleanup temp files (best effort)
                try { Directory.Delete(tempFolder, true); } catch { }
            });

            Serilog.Log.Information("Maintenance: Full test restore simulation succeeded for {Path}", backupPath);
            return (true, "تم محاكاة استعادة النسخة بنجاح! النسخة الاحتياطية صالحة تماماً للاستخدام.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Maintenance: Test restore simulation failed for {Path}", backupPath);
            
            // Cleanup on fail
            try
            {
                using var connection = new SqlConnection(masterConnBuilder.ConnectionString);
                connection.Open();
                using var cmdDrop = new SqlCommand($"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = '{testDbName}') DROP DATABASE [{testDbName}]", connection);
                cmdDrop.ExecuteNonQuery();
            } catch { }

            return (false, $"فشل محاكاة الاستعادة: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> RestoreDatabaseAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، استعادة قاعدة البيانات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            var result = System.Windows.MessageBox.Show(
                "تحذير: استعادة قاعدة البيانات ستحذف جميع البيانات الحالية!\n\nهل تريد المتابعة؟",
                "تأكيد الاستعادة",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                return (false, "تم إلغاء العملية.");
            }

            var openFileDialog = new OpenFileDialog
            {
                Filter = "SQL Server Backup (*.bak)|*.bak|All Files (*.*)|*.*",
                Title = "اختر ملف النسخة الاحتياطية للاستعادة"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                var connectionString = _configService.GetConnectionString();
                var databaseName = _configService.Settings.DatabaseName;
                var sourceBackupPath = openFileDialog.FileName;
                string? tempRestorePath = null;

                try
                {
                    // FIX: SQL Server Service often lacks read permissions to private user folders.
                    var publicBridgeFolder = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", "CenterDB_Temp");
                    Directory.CreateDirectory(publicBridgeFolder);
                    tempRestorePath = Path.Combine(publicBridgeFolder, $"restore_{Guid.NewGuid():N}.bak");

                    // Copy to where SQL has access (Public folder)
                    File.Copy(sourceBackupPath, tempRestorePath, true);

                    await Task.Run(() =>
                    {
                        var masterConnBuilder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
                        using var connection = new SqlConnection(masterConnBuilder.ConnectionString);
                        connection.Open();

                            // 0. Fetch Logical Names and Target Paths
                            var moveStatements = new List<string>();
                            using (var listCmd = new SqlCommand($"RESTORE FILELISTONLY FROM DISK = @path", connection))
                            {
                                listCmd.Parameters.AddWithValue("@path", tempRestorePath);
                                using var reader = listCmd.ExecuteReader();
                                
                                // Get Default Data/Log Directories from Server
                                string defaultDataPath = string.Empty;
                                string defaultLogPath = string.Empty;
                                
                                // We'll get these after closing reader, or use current DB location if exists
                                var fileInfos = new List<(string LogicalName, string PhysicalName, string Type)>();
                                while (reader.Read())
                                {
                                    fileInfos.Add((
                                        reader["LogicalName"].ToString()!, 
                                        reader["PhysicalName"].ToString()!,
                                        reader["Type"].ToString()!
                                    ));
                                }
                                reader.Close();

                                // Get Default Paths from Server Registry via SQL
                                using (var pathCmd = new SqlCommand("SELECT SERVERPROPERTY('InstanceDefaultDataPath') AS DataPath, SERVERPROPERTY('InstanceDefaultLogPath') AS LogPath", connection))
                                {
                                    using var pathReader = pathCmd.ExecuteReader();
                                    if (pathReader.Read())
                                    {
                                        defaultDataPath = pathReader["DataPath"]?.ToString() ?? string.Empty;
                                        defaultLogPath = pathReader["LogPath"]?.ToString() ?? string.Empty;
                                    }
                                }

                                foreach (var file in fileInfos)
                                {
                                    string fileName = Path.GetFileName(file.PhysicalName);
                                    string targetPath = file.Type == "L" ? defaultLogPath : defaultDataPath;
                                    
                                    // Fallback if registry path is empty (old SQL versions)
                                    if (string.IsNullOrEmpty(targetPath))
                                    {
                                         // Use master's path as last resort
                                         using (var masterPathCmd = new SqlCommand("SELECT physical_name FROM sys.master_files WHERE database_id = 1 AND file_id = 1", connection))
                                         {
                                             var masterPath = masterPathCmd.ExecuteScalar()?.ToString();
                                             if (masterPath != null) targetPath = Path.GetDirectoryName(masterPath)!;
                                         }
                                    }

                                    string finalPhysicalPath = Path.Combine(targetPath, fileName);
                                    moveStatements.Add($"MOVE '{file.LogicalName}' TO '{finalPhysicalPath}'");
                                }
                            }

                            // 1. Kick off other users IF DB EXISTS
                            bool dbExists = false;
                            using (var checkCmd = new SqlCommand($"SELECT database_id FROM sys.databases WHERE name = @name", connection))
                            {
                                checkCmd.Parameters.AddWithValue("@name", databaseName);
                                dbExists = checkCmd.ExecuteScalar() != null;
                            }

                            if (dbExists)
                            {
                                using (var cmd = new SqlCommand($"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE", connection))
                                {
                                    cmd.ExecuteNonQuery();
                                }
                            }

                            // 2. Perform Restore with MOVE
                            string moveSql = string.Join(", ", moveStatements);
                            string restoreSql = $"RESTORE DATABASE [{databaseName}] FROM DISK = @path WITH REPLACE, RECOVERY, {moveSql}";
                            
                            using (var restoreCmd = new SqlCommand(restoreSql, connection))
                            {
                                restoreCmd.Parameters.AddWithValue("@path", tempRestorePath);
                                restoreCmd.CommandTimeout = 900; 
                                restoreCmd.ExecuteNonQuery();
                            }
                    });
                    
                    // Force clean reconnection pool
                    SqlConnection.ClearAllPools();

                    return (true, "تم استعادة قاعدة البيانات بنجاح!\nسيتم الآن إعادة تشغيل التطبيق.");
                }
                finally
                {
                    // 3. ALWAYS restore multi-user mode with extreme prejudice
                    try
                    {
                        var masterConnBuilder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
                        using var rescueConnection = new SqlConnection(masterConnBuilder.ConnectionString);
                        rescueConnection.Open();
                        using (var cmd = new SqlCommand($"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = '{databaseName}') ALTER DATABASE [{databaseName}] SET MULTI_USER WITH ROLLBACK IMMEDIATE", rescueConnection))
                        {
                            cmd.ExecuteNonQuery();
                        }
                    }
                    catch (Exception rescueEx) 
                    {
                         Serilog.Log.Error(rescueEx, "Failed to force MULTI_USER in finally block");
                    }

                    if (tempRestorePath != null && File.Exists(tempRestorePath))
                    {
                        try { File.Delete(tempRestorePath); } catch { }
                    }
                }
            }
            return (false, "تم إلغاء العملية.");
        }
        catch (SqlException sqlEx)
        {
            Serilog.Log.Error(sqlEx, "Database Restore Failed (SQL Error)");
            return (false, $"خطأ في قاعدة البيانات (SQL): {sqlEx.Message}\n\nتأكد من:\n1. السيرفر يعمل\n2. الصلاحيات كافية\n3. المسار صحيح");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Database Restore Failed");
            return (false, $"فشل استعادة قاعدة البيانات: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> TestDatabaseConnectionAsync()
    {
        try
        {
            var connectionString = _configService.GetConnectionString();
            
            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();
                
                // Test query
                using var command = new SqlCommand("SELECT 1", connection);
                command.ExecuteScalar();
            });

            return (true, "الاتصال بقاعدة البيانات ناجح!");
        }
        catch (Exception ex)
        {
            return (false, $"فشل الاتصال: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> ResetFactoryDataAsync(int branchId)
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، استعادة ضبط المصنع مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            // We use a fresh context to avoid affecting any tracked entities in the main application flow
            // and to ignore global filters safely.
            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    // Order is important to respect Foreign Key constraints:
                    // 1. Delete Payments (Child of Installments)
                    var payments = await context.Payments.IgnoreQueryFilters().Where(p => p.BranchId == branchId).ToListAsync();
                    context.Payments.RemoveRange(payments);

                    // 2. Delete Expenses
                    var expenses = await context.Expenses.IgnoreQueryFilters().Where(e => e.BranchId == branchId).ToListAsync();
                    context.Expenses.RemoveRange(expenses);

                    // 3. Delete Audit Logs
                    var auditLogs = await context.AuditLogs.Where(l => l.BranchId == branchId).ToListAsync();
                    context.AuditLogs.RemoveRange(auditLogs);

                    // 4. Delete Activity Logs
                    var activityLogs = await context.ActivityLogs.IgnoreQueryFilters().Where(l => l.BranchId == branchId).ToListAsync();
                    context.ActivityLogs.RemoveRange(activityLogs);

                    // 5. Delete Installments (Child of Enrollments)
                    var installments = await context.Installments.IgnoreQueryFilters().Where(i => i.BranchId == branchId).ToListAsync();
                    context.Installments.RemoveRange(installments);

                    // 6. Delete Enrollments
                    var enrollments = await context.Enrollments.IgnoreQueryFilters().Where(e => e.BranchId == branchId).ToListAsync();
                    context.Enrollments.RemoveRange(enrollments);

                    // 6.5 Delete Subject Grades (join table) - safety for older DBs
                    var subjectGrades = await context.EnrollmentSubjectGrades
                        .IgnoreQueryFilters()
                        .Where(g => g.Enrollment != null && g.Enrollment.BranchId == branchId)
                        .ToListAsync();
                    context.EnrollmentSubjectGrades.RemoveRange(subjectGrades);


                    
                    // 7. Delete Students
                    var students = await context.Students.IgnoreQueryFilters().Where(s => s.BranchId == branchId).ToListAsync();
                    context.Students.RemoveRange(students);

                    await context.SaveChangesAsync();
                    await transaction.CommitAsync();
                    
                    return (true, "تم حذف جميع البيانات واستعادة ضبط المصنع للفرع بنجاح.");
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw; // ExecutionStrategy will retry if transient
                }
            });
        }
        catch (Exception)
        {
            Serilog.Log.Error("Factory Reset Failed for Branch {BranchId}", branchId);
            return (false, "فشل عملية استعادة ضبط المصنع.");
        }
    }

    public async Task<(bool Success, string Message)> RepairCourseSerialsAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، إصلاح ترقيم الدورات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    var courses = await context.Courses.IgnoreQueryFilters().ToListAsync();
                    int totalFixed = 0;

                    foreach (var course in courses)
                    {
                        var enrollments = await context.Enrollments
                            .IgnoreQueryFilters()
                            .Where(e => e.CourseId == course.Id)
                            .OrderBy(e => e.StartDate)
                            .ThenBy(e => e.Id)
                            .ToListAsync();

                        int serial = 1;
                        foreach (var e in enrollments)
                        {
                            e.StudentSerial = serial++;
                            totalFixed++;
                        }
                    }

                    await context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    if (_activityLogService != null)
                    {
                        await _activityLogService.LogActionAsync(
                            "إصلاح ترقيم الدورات",
                            "System",
                            "0",
                            $"Completed course serial repair. Total enrollments updated: {totalFixed}");
                    }

                    return (true, $"تمت إعادة ترقيم المسلسل لكل الدورات بنجاح. إجمالي القيود المحدثة: {totalFixed}");
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Course Serial Repair Failed");
            return (false, $"فشل إصلاح ترقيم الدورات: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> DeleteBranchPermanentlyAsync(int branchId)
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، حذف الفرع نهائياً مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    // 1. Delete Payments
                    var payments = await context.Payments.IgnoreQueryFilters().Where(p => p.BranchId == branchId).ToListAsync();
                    context.Payments.RemoveRange(payments);

                    // 2. Delete Expenses
                    var expenses = await context.Expenses.IgnoreQueryFilters().Where(e => e.BranchId == branchId).ToListAsync();
                    context.Expenses.RemoveRange(expenses);

                    // 3. Delete Audit Logs
                    var auditLogs = await context.AuditLogs.Where(l => l.BranchId == branchId).ToListAsync();
                    context.AuditLogs.RemoveRange(auditLogs);

                    // 4. Delete Activity Logs
                    var activityLogs = await context.ActivityLogs.IgnoreQueryFilters().Where(l => l.BranchId == branchId).ToListAsync();
                    context.ActivityLogs.RemoveRange(activityLogs);

                    // 5. Delete Installments
                    var installments = await context.Installments.IgnoreQueryFilters().Where(i => i.BranchId == branchId).ToListAsync();
                    context.Installments.RemoveRange(installments);

                    // 6. Delete Enrollments
                    var enrollments = await context.Enrollments.IgnoreQueryFilters().Where(e => e.BranchId == branchId).ToListAsync();
                    context.Enrollments.RemoveRange(enrollments);

                    // 7. Delete Courses
                    var courses = await context.Courses.IgnoreQueryFilters().Where(c => c.BranchId == branchId).ToListAsync();
                    context.Courses.RemoveRange(courses);

                    // 8. Delete Students
                    var students = await context.Students.IgnoreQueryFilters().Where(s => s.BranchId == branchId).ToListAsync();
                    context.Students.RemoveRange(students);

                    // 9. Delete Printing Configs
                    var configs = await context.PrintingConfigs.IgnoreQueryFilters().Where(c => c.BranchId == branchId).ToListAsync();
                    context.PrintingConfigs.RemoveRange(configs);

                    // 10. Delete Users
                    var users = await context.Users.IgnoreQueryFilters().Where(u => u.BranchId == branchId).ToListAsync();
                    context.Users.RemoveRange(users);

                    // 11. Finally Delete the Branch itself
                    var branch = await context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.Id == branchId);
                    if (branch != null)
                    {
                        context.Branches.Remove(branch);
                    }

                    await context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    return (true, "تم حذف الفرع وجميع بياناته بنجاح.");
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }
        catch (Exception)
        {
            Serilog.Log.Error("Permanent Branch Deletion Failed for Branch {BranchId}", branchId);
            return (false, "فشل عملية الحذف النهائي.");
        }
    }

    public async Task<(bool Success, string Message)> WipeAllDataAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، مسح جميع البيانات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    // IMPORTANT: This wipes BUSINESS/OPERATIONAL data only.
                    // It MUST NOT delete: Branches, Users, LicensedDevices, ActivationCodes, AppVersions, MessageTemplates, PrintingConfigs.

                    // Clear in strict order to avoid FK issues
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM Payments");
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM Expenses");
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM AuditLogs");
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM ActivityLogs");

                    await context.Database.ExecuteSqlRawAsync("DELETE FROM EnrollmentSubjectGrades");
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM Installments");
                    await context.Database.ExecuteSqlRawAsync("DELETE FROM Enrollments");

                    await context.Database.ExecuteSqlRawAsync("DELETE FROM Students");

                    await transaction.CommitAsync();
                    return (true, "تم مسح بيانات التشغيل (الطلاب/الدورات/الاشتراكات/الأقساط/المدفوعات/الخزنة/السجلات) بنجاح. لم يتم حذف المستخدمين أو الفروع.");
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Wipe failed");
             return (false, $"فشل مسح البيانات: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> ImportActualDataAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، الاستيراد مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            
            var branch = await context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync() 
                         ?? new Branch { Name = "المركز الرئيسي", Code = "MAIN" };
            if (branch.Id == 0) { context.Branches.Add(branch); await context.SaveChangesAsync(); }

            // Standard Course Setup
            var courseY1 = await context.Courses.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Name.Contains("سنة أولى")) 
                           ?? new Course { Name = "مساعد خدمات صحية سنة أولى (2026)", Category = "تمريض", Level = "سنة أولى", DefaultPrice = 6800, BranchId = branch.Id };
            
            var courseY2 = await context.Courses.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Name.Contains("سنة ثانية"))
                           ?? new Course { Name = "مساعد خدمات صحية سنة ثانية (2026)", Category = "تمريض", Level = "سنة ثانية", DefaultPrice = 4800, BranchId = branch.Id };

            if (courseY1.Id == 0) context.Courses.Add(courseY1);
            if (courseY2.Id == 0) context.Courses.Add(courseY2);
            
            // Adjust prices if they were updated
            courseY1.DefaultPrice = 6800;
            courseY2.DefaultPrice = 4800;
            
            await context.SaveChangesAsync();
            
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var files = new[] { 
                (Path: "دفعة 10 2026.xlsx", Course: courseY1),
                (Path: "سنه 2 -2026.xlsx", Course: courseY2)
            };

            int importedCount = 0;
            foreach (var f in files)
            {
                string fullPath = Path.Combine(baseDir, f.Path);
                if (!File.Exists(fullPath)) continue;

                using var workbook = new ClosedXML.Excel.XLWorkbook(fullPath);
                var sheet = workbook.Worksheets.First();
                var rows = sheet.RowsUsed().Skip(1); 

                foreach (var row in rows)
                {
                    try
                    {
                        var name = row.Cell(2).Value.ToString().Trim(); // 2 is Name
                        if (string.IsNullOrEmpty(name)) continue;

                        var regDateValue = row.Cell(15).Value.ToString();
                        DateTime registrationDate = DateTime.Now;
                        if (DateTime.TryParse(regDateValue, out DateTime parsedDate)) 
                        {
                            registrationDate = parsedDate;
                        }

                        var codeValue = row.Cell(1).Value.ToString().Trim();
                        string code = string.IsNullOrWhiteSpace(codeValue) || codeValue == "0" 
                            ? "S-" + Guid.NewGuid().ToString("N").Substring(0, 5).ToUpper()
                            : codeValue;

                        var student = new Student
                        {
                            Name = name,
                            Phone = row.Cell(3).Value.ToString().Trim(),
                            ParentPhone = row.Cell(4).Value.ToString().Trim(),
                            NationalId = row.Cell(5).Value.ToString().Trim(),
                            Details = row.Cell(6).Value.ToString().Trim(),
                            BranchId = branch.Id,
                            RegistrationDate = registrationDate,
                            Code = code
                        };
                        context.Students.Add(student);

                        var enrollment = new Enrollment
                        {
                            Student = student, 
                            CourseId = f.Course.Id,
                            TotalAgreedPrice = f.Course.DefaultPrice,
                            BranchId = branch.Id,
                            StartDate = registrationDate // StartDate = Registration Date
                        };
                        context.Enrollments.Add(enrollment);

                        // Base date for installments from Col 16 if available
                        var instBaseDateValue = row.Cell(16).Value.ToString();
                        DateTime instBaseDate = registrationDate.AddMonths(1);
                        if (DateTime.TryParse(instBaseDateValue, out DateTime parsedBaseDate))
                        {
                            instBaseDate = parsedBaseDate;
                        }

                        int[] cols = { 8, 9, 10, 11, 12 };
                        decimal totalPaidInExcel = 0;
                        
                        foreach (int colIdx in cols)
                        {
                            var cellValue = row.Cell(colIdx).Value.ToString();
                            if (decimal.TryParse(cellValue, out decimal amount) && amount > 0)
                            {
                                var inst = new Installment {
                                    Enrollment = enrollment,
                                    DueDate = instBaseDate.AddMonths(colIdx - 8), // staggered from base date
                                    Amount = amount,
                                    OriginalPlannedAmount = amount,
                                    BranchId = branch.Id,
                                    IsPaid = true 
                                };
                                context.Installments.Add(inst);

                                var payment = new Payment {
                                    Installment = inst,
                                    Amount = amount,
                                    PaymentDate = instBaseDate.AddMonths(colIdx - 8).AddDays(-1), // Assumption: paid slightly before
                                    BranchId = branch.Id,
                                    Method = PaymentMethod.Other,
                                    Note = "Excel Import",
                                    ReceiptNumber = "IMP-" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper()
                                };
                                context.Payments.Add(payment);
                                
                                totalPaidInExcel += amount;
                            }
                        }

                        if (enrollment.TotalAgreedPrice < totalPaidInExcel)
                        {
                             enrollment.TotalAgreedPrice = totalPaidInExcel;
                        }
                        
                        var remValue = row.Cell(14).Value.ToString();
                        if (decimal.TryParse(remValue, out decimal remaining) && remaining > 1)
                        {
                             context.Installments.Add(new Installment {
                                 Enrollment = enrollment,
                                 DueDate = DateTime.Now.AddMonths(2),
                                 Amount = remaining,
                                 OriginalPlannedAmount = remaining,
                                 BranchId = branch.Id,
                                 IsPaid = false
                             });
                             enrollment.TotalAgreedPrice = totalPaidInExcel + remaining;
                        }

                        if (importedCount % 20 == 0) await context.SaveChangesAsync();
                        importedCount++;
                    }
                    catch (Exception exRow) { 
                        Serilog.Log.Error(exRow, "Failed to import row for {File}", f.Path);
                    }
                }
                await context.SaveChangesAsync(); 
            }

            return (true, $"تم استيراد {importedCount} طالب بنجاح.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Import failed");
            return (false, $"فشل الاستيراد: {ex.Message}");
        }
    }

    /// <summary>
    /// Scans ALL enrollments across ALL branches and recalculates their installments 
    /// using the latest redistribution logic. This repairs legacy data.
    /// </summary>
    public async Task<(bool Success, string Message, int Fixed)> RepairAllInstallmentsAsync()
    {
        try
        {
            // Server-side gate: this operation can touch multiple enrollments and must be Admin-only.
            if (_globalState?.CurrentUser?.Role != UserRole.Admin)
            {
                return (false, "عذراً، إصلاح جميع الأقساط مسموح للمدير العام (Admin) فقط.", 0);
            }

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                int fixedCount = 0;
                int downPaymentPaymentsBackfilled = 0;

                // Load ALL enrollments with their full navigation properties
                var enrollments = await context.Enrollments
                    .IgnoreQueryFilters() // Process ALL branches
                    .Include(e => e.Installments)
                        .ThenInclude(i => i.Payments)
                    .Where(e => !e.IsArchived) // Skip archived enrollments
                    .ToListAsync();

                foreach (var enrollment in enrollments)
                {
                    if (enrollment.Installments == null || !enrollment.Installments.Any())
                        continue;

                    var allInstallments = enrollment.Installments.OrderBy(i => i.DueDate).ToList();

                    // --- Legacy Data Repair: Down Payment was marked as paid but no Payment record exists ---
                    // This breaks TotalPaid/RemainingBalance and leads to incorrect UI reports.
                    var dpToBackfill = allInstallments
                        .Where(i => i.IsDownPayment && i.IsPaid && (i.Payments == null || !i.Payments.Any(p => !p.IsVoided)))
                        .ToList();

                    if (dpToBackfill.Any())
                    {
                        foreach (var inst in dpToBackfill)
                        {
                            var amount = Math.Max(0, Math.Round(inst.Amount, 2));
                            if (amount <= 0) continue;

                            context.Payments.Add(new Payment
                            {
                                InstallmentId = inst.Id,
                                EnrollmentId = enrollment.Id,
                                Amount = amount,
                                PaymentDate = inst.DueDate,
                                Method = PaymentMethod.Cash,
                                Note = "مقدم (إصلاح)",
                                ReceiptNumber = $"DP-REPAIR-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString().Substring(0, 6)}",
                                BranchId = enrollment.BranchId,
                                UserId = _globalState?.CurrentUser?.Id
                            });

                            downPaymentPaymentsBackfilled++;
                        }
                    }

                    // --- Baseline Sanitization ---
                    decimal totalPlanned = allInstallments.Sum(i => i.Amount);
                    bool hasBadBaselines = allInstallments.Any(i => i.Amount <= 0) && enrollment.TotalAgreedPrice > 0;

                    if (Math.Abs(totalPlanned - enrollment.TotalAgreedPrice) > 1.0m || hasBadBaselines)
                    {
                        decimal remainingPrice = enrollment.TotalAgreedPrice;
                        for (int i = 0; i < allInstallments.Count; i++)
                        {
                            decimal share = (i == allInstallments.Count - 1)
                                ? remainingPrice
                                : Math.Round(remainingPrice / (allInstallments.Count - i), 2);

                            allInstallments[i].Amount = share;
                            remainingPrice -= share;
                        }
                    }

                    // --- Flowing Balance Redistribution ---
                    decimal carry = 0;
                    for (int i = 0; i < allInstallments.Count; i++)
                    {
                        var inst = allInstallments[i];
                        decimal baseline = inst.Amount;
                        decimal target = Math.Round(baseline + carry, 2);
                        decimal paidOnThis = Math.Round((inst.Payments ?? Enumerable.Empty<Payment>()).Where(p => !p.IsVoided).Sum(p => p.Amount), 2);

                        if (i < allInstallments.Count - 1)
                        {
                            if (paidOnThis > 0 || inst.DueDate < DateTime.Today)
                            {
                                inst.Amount = paidOnThis;
                                carry = Math.Round(target - paidOnThis, 2);
                            }
                            else
                            {
                                inst.Amount = Math.Max(0, target);
                                carry = 0;
                            }
                        }
                        else
                        {
                            // Last Row: align with PaymentService behavior.
                            // If user actually paid on this row, treat row amount as paid and carry the difference.
                            // If no payment, keep planned amount and stop carry (avoid phantom carry).
                            if (paidOnThis > 0)
                            {
                                inst.Amount = paidOnThis;
                                carry = Math.Round(target - paidOnThis, 2);
                            }
                            else
                            {
                                inst.Amount = Math.Max(0, target);
                                carry = 0;
                            }
                        }

                        // Status Determination
                        bool isSatisfied = (inst.Amount > 0 && paidOnThis >= (inst.Amount - 0.05m));
                        if (inst.Amount <= 0) isSatisfied = enrollment.RemainingBalance <= 0;
                        
                        inst.IsPaid = isSatisfied;
                        inst.DisplayNumber = i + 1;
                    }

                    fixedCount++;
                }

                // Save all changes
                await context.SaveChangesAsync();

                // Log the repair action
                if (_activityLogService != null)
                {
                    await _activityLogService.LogActionAsync(
                        "إصلاح الأقساط",
                        "System",
                        "0",
                        $"تم إصلاح {fixedCount} اشتراك بنجاح. تم إنشاء {downPaymentPaymentsBackfilled} دفعة مقدم مفقودة (إصلاح داتا قديمة).");
                }

                return (true, $"تم إصلاح {fixedCount} اشتراك بنجاح. تم إنشاء {downPaymentPaymentsBackfilled} دفعة مقدم مفقودة (إصلاح داتا قديمة).", fixedCount);
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Installment Repair Failed");
            return (false, $"فشل إصلاح الأقساط: {ex.Message}", 0);
        }
    }

    public async Task<(bool Success, string Message)> ExecuteSqlScriptAsync(string scriptPath)
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، تنفيذ سكربت SQL مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            if (!File.Exists(scriptPath)) return (false, "File not found");

            string script = await File.ReadAllTextAsync(scriptPath);
            var connectionString = _configService.GetConnectionString();

            // Split by GO commands as SqlClient doesn't support them natively
            // Regex handles GO on its own line, case insensitive
            var commands = System.Text.RegularExpressions.Regex.Split(
                script,
                @"^\s*GO\s*$",
                System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();

                foreach (var commandText in commands)
                {
                    if (string.IsNullOrWhiteSpace(commandText)) continue;

                    using var command = new SqlCommand(commandText, connection);
                    command.CommandTimeout = 600; // 10 mins
                    command.ExecuteNonQuery();
                }
            });
            
            // Re-sync EF Core context if needed or just return success
            return (true, "تم تنفيذ السكربت بنجاح!");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "SQL Script Execution Failed");
            return (false, $"فشل التنفيذ: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> CompactDatabaseAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، ضغط قاعدة البيانات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            var dbName = _configService.Settings.DatabaseName;
            var connectionString = _configService.GetConnectionString();

            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();
                
                // Shrink database to recover unused space
                var sql = $"DBCC SHRINKDATABASE([{dbName}])";
                using var command = new SqlCommand(sql, connection);
                command.CommandTimeout = 600;
                command.ExecuteNonQuery();
            });

            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("ضغط قاعدة البيانات", "System", "0", "تم إجراء عملية ضغط (Shrink) لقاعدة البيانات.");

            return (true, "تم ضغط قاعدة البيانات بنجاح وتقليل مساحة الملف.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Compact Failed");
            return (false, $"فشل ضغط القاعدة: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> OptimizeDatabaseAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، تحسين قاعدة البيانات مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            var connectionString = _configService.GetConnectionString();

            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();

                // Rebuild all indexes for better performance
                var sql = @"
                    DECLARE @TableName VARCHAR(255)
                    DECLARE @sql NVARCHAR(500)
                    DECLARE TableCursor CURSOR FOR
                    SELECT '[' + SCHEMA_NAME(schema_id) + '].[' + name + ']' FROM sys.tables
                    
                    OPEN TableCursor
                    FETCH NEXT FROM TableCursor INTO @TableName
                    WHILE @@FETCH_STATUS = 0
                    BEGIN
                        SET @sql = 'ALTER INDEX ALL ON ' + @TableName + ' REBUILD'
                        EXEC sp_executesql @sql
                        FETCH NEXT FROM TableCursor INTO @TableName
                    END
                    CLOSE TableCursor
                    DEALLOCATE TableCursor";

                using var command = new SqlCommand(sql, connection);
                command.CommandTimeout = 900;
                command.ExecuteNonQuery();
            });

            if (_activityLogService != null)
                await _activityLogService.LogActionAsync("تحسين الأداء", "System", "0", "تم إعادة بناء الفهارس (Indexes REBUILD) لجميع الجداول.");

            return (true, "تم تحسين أداء قاعدة البيانات وإعادة بناء الفهارس بنجاح.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Optimization Failed");
            return (false, $"فشل تحسين القاعدة: {ex.Message}");
        }

    }

    public async Task<(bool Success, string Message)> PurgeOldActivityLogsAsync(int monthsToKeep = 6)
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، تنظيف السجل مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            var cutoffDate = DateTime.Now.AddMonths(-monthsToKeep);
            var connectionString = _configService.GetConnectionString();

            int deletedCount = 0;
            await Task.Run(() =>
            {
                using var connection = new SqlConnection(connectionString);
                connection.Open();
                
                using var command = new SqlCommand("DELETE FROM ActivityLogs WHERE Timestamp < @cutoff", connection);
                command.Parameters.AddWithValue("@cutoff", cutoffDate);
                deletedCount = command.ExecuteNonQuery();
            });
                
            return (true, $"تم تنظيف السجل بنجاح. تم حذف {deletedCount} سجل قديم (أقدم من {monthsToKeep} أشهر).");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Purge Logs Failed");
            return (false, $"فشل تنظيف السجل: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> ReindexStudentCodesAsync()
    {
        try
        {
            var auth = DenyIfNotAdmin("عذراً، إعادة ترقيم الطلاب مسموح للمدير العام (Admin) فقط.");
            if (!auth.Success) return auth;

            using var context = new AppDbContext(new DbContextOptions<AppDbContext>(), null!, _configService);
            var strategy = context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    // 1. Fetch all students ordered by registration date
                    var students = await context.Students
                        .IgnoreQueryFilters()
                        .OrderBy(s => s.RegistrationDate)
                        .ThenBy(s => s.Id)
                        .ToListAsync();

                    if (!students.Any())
                    {
                        return (true, "لا يوجد طلاب لإعادة ترقيمهم.");
                    }

                    // 2. Assign temporary unique codes to avoid collision if there's a unique index (even if we don't have one, it's safer)
                    // We'll use a prefix like "TMP_"
                    foreach (var s in students)
                    {
                        s.Code = "TEMP_REINDEX_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    }
                    await context.SaveChangesAsync();

                    // 3. Re-assign sequential codes starting from 1
                    int rank = 1;
                    foreach (var s in students)
                    {
                        s.Code = rank.ToString();
                        rank++;
                    }

                    await context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    if (_activityLogService != null)
                    {
                        await _activityLogService.LogActionAsync(
                            "إعادة ترقيم الطلاب",
                            "System",
                            "0",
                            $"Re-indexed {students.Count} student codes sequentially starting from 1.");
                    }

                    return (true, $"تمت إعادة ترقيم {students.Count} طالب بنجاح.");
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    throw new InvalidOperationException($"خطأ أثناء إعادة الترقيم: {ex.Message}", ex);
                }
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Reindex student codes failed");
            return (false, $"فشل إعادة ترقيم الطلاب: {ex.Message}");
        }
    }
}
