using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CenterManagmentSystem.Models;
using Serilog;

namespace CenterManagmentSystem.Services;

public interface IAutoBackupService
{
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync();
}

public sealed class AutoBackupService : IAutoBackupService
{
    private readonly IConfigService _config;
    private readonly IMaintenanceService _maintenance;

    private CancellationTokenSource? _cts;
    private Task? _runner;

    public AutoBackupService(IConfigService config, IMaintenanceService maintenance)
    {
        _config = config;
        _maintenance = maintenance;
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        var settings = _config.Settings;

        if (!settings.EnableAutoBackup)
        {
            Log.Information("AutoBackup: disabled in settings");
            return Task.CompletedTask;
        }

        if (!ShouldRunOnThisMachine(settings))
        {
            Log.Information("AutoBackup: not enabled for this machine (server-only toggle off / server auto-detect mismatch)");
            return Task.CompletedTask;
        }

        if (_runner != null)
            return Task.CompletedTask;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runner = Task.Run(() => RunAsync(_cts.Token), _cts.Token);

        Log.Information("AutoBackup: background runner started");
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        try
        {
            if (_cts == null || _runner == null)
                return;

            _cts.Cancel();
            await _runner.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error(ex, "AutoBackup: failed to stop runner");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _runner = null;
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        // Delay a bit so startup DB initialization doesn't compete with backup.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!token.IsCancellationRequested)
        {
            try
            {
                await EnsureBackupIfDueAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "AutoBackup: unexpected error in cycle");
            }

            // Poll every 30 minutes; we only do work when due.
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(30), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task EnsureBackupIfDueAsync(CancellationToken token)
    {
        var settings = _config.Settings;

        if (!settings.EnableAutoBackup || !ShouldRunOnThisMachine(settings))
            return;

        var intervalDays = Math.Clamp(settings.AutoBackupIntervalDays, 1, 30);
        var retention = Math.Clamp(settings.AutoBackupRetentionCount, 1, 365);

        var backupDir = ResolveBackupDirectory(settings);
        Directory.CreateDirectory(backupDir);

        var stampFile = Path.Combine(backupDir, ".last_backup_utc.txt");
        var nowUtc = DateTime.UtcNow;

        if (TryReadLastBackupUtc(stampFile, out var lastUtc))
        {
            if ((nowUtc - lastUtc) < TimeSpan.FromDays(intervalDays))
                return;
        }

        var dbName = settings.DatabaseName;
        var fileName = $"{SanitizeFileName(dbName)}_{DateTime.Now:yyyy-MM-dd_HH-mm}.bak";
        var fullPath = Path.Combine(backupDir, fileName);

        Log.Information("AutoBackup: starting backup to {Path}", fullPath);

        var (success, message) = await _maintenance.PerformSilentAutoBackupAsync(fullPath).ConfigureAwait(false);
        if (!success)
        {
            Log.Warning("AutoBackup: backup failed: {Message}", message);
            return;
        }

        TryWriteLastBackupUtc(stampFile, nowUtc);
        ApplyRetention(backupDir, retention);

        Log.Information("AutoBackup: backup completed successfully: {Path}", fullPath);
    }

    private static string ResolveBackupDirectory(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.AutoBackupDirectory))
            return settings.AutoBackupDirectory;

        try
        {
            var d = new DriveInfo("D");
            if (d.IsReady)
                return Path.Combine("D:\\", "AlBayanTrainingSystem", "Backups");
        }
        catch
        {
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(programData, "AlBayanTrainingSystem", "Backups");
    }

    private static bool ShouldRunOnThisMachine(AppSettings settings)
    {
        if (settings.AutoBackupRunOnThisMachine)
            return true;

        return IsThisMachineTheDbServer(settings.ServerName);
    }

    private static bool IsThisMachineTheDbServer(string? serverName)
    {
        var host = ExtractHost(serverName);
        if (string.IsNullOrWhiteSpace(host))
            return false;

        if (host == "." || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals("127.0.0.1"))
            return true;

        try
        {
            var localIps = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();

            // If the server is specified by machine name, treat it as local when it matches.
            var machineName = Environment.MachineName;
            if (host.Equals(machineName, StringComparison.OrdinalIgnoreCase))
                return true;

            // If it's an IP, compare directly.
            if (IPAddress.TryParse(host, out var ip))
                return localIps.Any(a => a.Equals(ip));

            // If it's a hostname, resolve and compare to local IPs.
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

    private static bool TryReadLastBackupUtc(string stampFile, out DateTime lastUtc)
    {
        lastUtc = default;
        try
        {
            if (!File.Exists(stampFile))
                return false;

            var text = File.ReadAllText(stampFile).Trim();
            if (DateTime.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
            {
                lastUtc = dt;
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteLastBackupUtc(string stampFile, DateTime utc)
    {
        try
        {
            File.WriteAllText(stampFile, utc.ToString("O", CultureInfo.InvariantCulture));
        }
        catch
        {
        }
    }

    private static void ApplyRetention(string backupDir, int keep)
    {
        try
        {
            var files = Directory
                .EnumerateFiles(backupDir, "*.bak", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            foreach (var f in files.Skip(keep))
            {
                try { f.Delete(); } catch { }
            }
        }
        catch
        {
        }
    }

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "CenterDB";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(ch => !invalid.Contains(ch)).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "CenterDB" : cleaned;
    }
}
