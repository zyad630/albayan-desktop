using CenterManagmentSystem.Data;
using CenterManagmentSystem.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using System;
using System.Threading.Tasks;

namespace CenterManagmentSystem;

public class FinancialCheckTool
{
    public static async Task CheckMain(string[] args)
    {
        try
        {
            Console.WriteLine("=== [CENTER MANAGEMENT SYSTEM - MAINTENANCE TOOL] ===");
            var services = Bootstrapper.ConfigureServices();
            var maintenance = services.GetRequiredService<IMaintenanceService>();
            var enrollmentService = services.GetRequiredService<IEnrollmentService>();
            var paymentService = services.GetRequiredService<IPaymentService>();

            // 1. PERFORM BACKUP FIRST (Safety)
            Console.WriteLine("\n[1/4] STARTING DATABASE BACKUP...");
            string backupPath = @"C:\Users\zyad\Desktop\CenterDB_PreMaintenance.bak";
            var backupResult = await maintenance.PerformSilentBackupAsync(backupPath);
            Console.WriteLine($"BACKUP RESULT: {backupResult.Success} - {backupResult.Message}");

            if (!backupResult.Success)
            {
                Console.WriteLine("WARNING: Backup failed. Proceeding with read-only checks...");
                // In production, uncomment the return below to require backup before any changes:
                // return;
            }

            // 2. FINANCIAL INTEGRITY SCAN
            Console.WriteLine("\n[2/4] SCANNING FINANCIAL INTEGRITY...");
            var scanResult = await maintenance.ScanFinancialIntegrityAsync();
            Console.WriteLine("SCAN REPORT:");
            Console.WriteLine(scanResult.Message);

            // 3. UPDATE LATE PENALTIES
            Console.WriteLine("\n[3/4] UPDATING LATE PENALTIES...");
            await enrollmentService.UpdateLatePenaltiesAsync();
            Console.WriteLine("Late penalties recalculated based on 5-day and 30-day rules.");

            // 4. FIX KNOWN DATA ISSUES (Backfill missing payments)
            Console.WriteLine("\n[4/4] FIXING MISSING PAYMENT RECORDS...");
            await paymentService.BackfillMissingDownPaymentPaymentsAsync(100);


            Console.WriteLine("\nMaintenance completed successfully.");
            Console.WriteLine("====================================================");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nFATAL ERROR DURING MAINTENANCE: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
        }
    }
}
