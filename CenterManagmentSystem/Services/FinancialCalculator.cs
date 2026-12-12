using System;
using System.Collections.Generic;
using System.Linq;
using CenterManagmentSystem.Models;
using Serilog;

namespace CenterManagmentSystem.Services;

public sealed class FinancialCalculator : IFinancialCalculator
{
    public EnrollmentFinancialSummary CalculateEnrollment(Enrollment enrollment)
    {
        // NOTE: This method assumes TotalAgreedPrice and installment baselines are already reconciled,
        // and is not a substitute for the persisted-state redistribution methods (EnrollmentService.RedistributeInternal
        // or PaymentService.RedistributeInternalAsync).
        var installments = (enrollment.Installments ?? new List<Installment>())
            .OrderBy(i => i.DueDate)
            .ThenBy(i => i.Id)
            .ToList();

        decimal totalAgreed = Math.Max(0, Math.Round(enrollment.TotalAgreedPrice, 2));

        // IMPORTANT: Do not depend on loading Payment entities here.
        // Enrollment.TotalPaid supports snapshots (ApplyFinancialSnapshot) and falls back to calculation if Payments are loaded.
        decimal totalPaid = Math.Max(0, Math.Round(enrollment.TotalPaid, 2));

        decimal downPaymentAgreed = Math.Round(
            installments
                .Where(i => i.IsDownPayment)
                .Sum(i => i.Amount),
            2);

        downPaymentAgreed = Math.Max(0, downPaymentAgreed);

        var lines = AllocateSequentially(installments, totalPaid);

        // Derive down-payment allocation from the sequential allocation lines.
        // This remains correct even when individual Payment entities are not loaded.
        decimal downPaymentPaid = Math.Max(0, Math.Round(
            lines.Where(l => l.IsDownPayment).Sum(l => l.PaidAmount),
            2));

        decimal downPaymentRemaining = Math.Max(0, Math.Round(downPaymentAgreed - downPaymentPaid, 2));

        // Penalties disabled: remaining = agreed - paid
        decimal remainingBalance = Math.Max(0, Math.Round(totalAgreed - totalPaid, 2));

        return new EnrollmentFinancialSummary
        {
            TotalAgreedPrice = totalAgreed,
            TotalPaid = totalPaid,
            RemainingBalance = remainingBalance,

            DownPaymentAgreed = downPaymentAgreed,
            DownPaymentPaid = downPaymentPaid,
            DownPaymentRemaining = downPaymentRemaining,

            Lines = lines
        };
    }

    /// <summary>
    /// Centralizes all installment baseline redistribution and self-healing.
    /// Used by EnrollmentService, PaymentService, and SyncEngineService to ensure zero drift.
    /// </summary>
    public static void Redistribute(Enrollment enrollment, decimal totalPaid, bool autoAdjustDrift = true)
    {
        // Get all installments sorted by due date
        var allInstallments = (enrollment.Installments ?? new List<Installment>())
            .OrderBy(i => i.DueDate)
            .ThenBy(i => i.Id)
            .ToList();

        if (!allInstallments.Any()) return;

        // STEP 1: FINANCIAL INTEGRITY (HEALING)
        // If the price is corrupted (0) but installments have values, installments are the ultimate truth.
        decimal totalFromInstallments = allInstallments.Sum(i => i.Amount);
        if (enrollment.TotalAgreedPrice <= 0 && totalFromInstallments > 0)
        {
            enrollment.TotalAgreedPrice = totalFromInstallments;
            Log.Warning(
                "Self-Healed Enrollment {Id}: TotalAgreedPrice was 0, restored from installments sum = {Sum}",
                enrollment.Id, totalFromInstallments);
        }

        // STEP 2: BASELINE DRIFT DETECTION & CORRECTION
        // If the sum of baselines doesn't match the agreed price, correct ONLY UNPAID non-DP installments.
        // CRITICAL FIX: Paid installment amounts are NEVER modified (they represent historical agreements).
        // CRITICAL: Down payment baselines are NEVER touched during drift correction.
        decimal currentBaselineSum = allInstallments.Sum(i => i.Amount);
        decimal drift = Math.Abs(currentBaselineSum - enrollment.TotalAgreedPrice);
        
        bool shouldAdjust = false;
        if (currentBaselineSum <= 0 && enrollment.TotalAgreedPrice > 0)
        {
            shouldAdjust = true;
        }
        else if (drift > 1.0m)
        {
            if (autoAdjustDrift)
            {
                shouldAdjust = true;
            }
            else
            {
                Log.Warning("Redistribute: Installment sum ({Sum}) differs from TotalAgreedPrice ({Price}) by {Drift}. Not auto-adjusting to preserve user pricing.",
                    currentBaselineSum, enrollment.TotalAgreedPrice, drift);
            }
        }

        if (shouldAdjust)
        {
            Log.Warning(
                "Baseline Drift detected for Enrollment {Id}: BaselineSum={BaselineSum}, AgreedPrice={AgreedPrice}, Drift={Drift}. Adjusting baselines.",
                enrollment.Id, currentBaselineSum, enrollment.TotalAgreedPrice, drift);

            // Separate installments into categories
            var dpInstallments = allInstallments.Where(i => i.IsDownPayment).ToList();
            var paidRegularInstallments = allInstallments.Where(i => !i.IsDownPayment && i.IsPaid).ToList();
            var unpaidRegularInstallments = allInstallments.Where(i => !i.IsDownPayment && !i.IsPaid).ToList();

            // Preserve down payment baselines - they represent a specific agreement
            decimal dpTotal = dpInstallments.Sum(i => i.Amount);
            // CRITICAL FIX: Preserve paid installment amounts - they are historical facts
            decimal paidRegularTotal = paidRegularInstallments.Sum(i => i.Amount);
            
            // The remaining amount should be distributed ONLY among UNPAID regular installments
            decimal remainingForUnpaid = Math.Max(0, enrollment.TotalAgreedPrice - dpTotal - paidRegularTotal);

            if (unpaidRegularInstallments.Count > 0)
            {
                decimal remaining = remainingForUnpaid;
                for (int i = 0; i < unpaidRegularInstallments.Count; i++)
                {
                    decimal share = (i == unpaidRegularInstallments.Count - 1)
                        ? remaining
                        : (remaining > 0 ? Math.Round(remaining / (unpaidRegularInstallments.Count - i), 2) : 0m);
                    unpaidRegularInstallments[i].Amount = share;
                    remaining -= share;
                }
            }
            else if (unpaidRegularInstallments.Count == 0 && paidRegularInstallments.Count == 0 && dpInstallments.Count > 0)
            {
                // Edge case: only down payment installments exist (and none are regular)
                decimal remaining = enrollment.TotalAgreedPrice;
                for (int i = 0; i < dpInstallments.Count; i++)
                {
                    decimal share = (i == dpInstallments.Count - 1)
                        ? remaining
                        : Math.Round(remaining / (dpInstallments.Count - i), 2);
                    dpInstallments[i].Amount = share;
                    remaining -= share;
                }
            }
            // If all regular installments are paid and there are no unpaid ones,
            // we cannot redistribute - the amounts are locked historical records.
        }

        // STEP 4: ALLOCATION RULE (Authoritative)
        AllocateInPlace(allInstallments, totalPaid);
    }

    /// <summary>
    /// Centralized sequential-allocation engine used by both EnrollmentService and PaymentService
    /// to redistribute the total paid amount across the installment entities in place.
    /// </summary>
    public static void AllocateInPlace(List<Installment> installments, decimal totalPaid)
    {
        decimal remainingPaid = Math.Max(0, Math.Round(totalPaid, 2));
        int instCount = 1;

        for (int i = 0; i < installments.Count; i++)
        {
            var inst = installments[i];
            
            // Penalties disabled: baseline only
            decimal baseline = Math.Max(0, Math.Round(inst.Amount, 2));
            decimal totalRequiredForThis = baseline;

            // Sync Amount to match the authoritative baseline
            inst.Amount = baseline;

            // Display numbering: keep down payment as 0, others sequential
            if (inst.IsDownPayment) inst.DisplayNumber = 0;
            else inst.DisplayNumber = instCount++;

            // Allocation covers baseline only (penalties disabled)
            var allocatedToThis = Math.Min(remainingPaid, totalRequiredForThis);
            inst.AllocatedAmount = allocatedToThis; // Authoritative for display
            
            // Mark as paid if base amount is covered
            inst.IsPaid = allocatedToThis >= (totalRequiredForThis - 0.05m);
            
            remainingPaid = Math.Round(remainingPaid - allocatedToThis, 2);
        }

        // If there's any remainingPaid left over (Overpayment / Surplus), allocate it to the last installment
        // so it doesn't disappear from the UI.
        if (remainingPaid > 0 && installments.Count > 0)
        {
            var lastInst = installments.Last();
            lastInst.AllocatedAmount += remainingPaid;
            lastInst.IsPaid = true;
        }
    }

    private static IReadOnlyList<InstallmentFinancialLine> AllocateSequentially(List<Installment> installments, decimal totalPaid)
    {
        // Clone the installments to avoid mutating the original entities during read-only calculations
        var tempInstallments = installments.Select(inst => new Installment
        {
            Id = inst.Id,
            DueDate = inst.DueDate,
            Amount = inst.Amount,
            IsDownPayment = inst.IsDownPayment,
            IsPaid = inst.IsPaid
        }).ToList();

        AllocateInPlace(tempInstallments, totalPaid);

        var result = new List<InstallmentFinancialLine>(tempInstallments.Count);
        foreach (var inst in tempInstallments)
        {
            result.Add(new InstallmentFinancialLine
            {
                InstallmentId = inst.Id,
                DueDate = inst.DueDate,
                IsDownPayment = inst.IsDownPayment,
                DisplayNumber = inst.DisplayNumber,
                RequiredAmount = inst.Amount,
                PaidAmount = inst.AllocatedAmount,
                RemainingAmount = inst.Remaining,
                IsPaid = inst.IsPaid
            });
        }

        return result;
    }
}
