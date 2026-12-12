using CenterManagmentSystem.DTOs;
using CenterManagmentSystem.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CenterManagmentSystem.Services
{
    public interface IFinancialReportPrintService
    {
        Task PrintFinancialReportAsync(IEnumerable<FinancialRecord> records, string title, decimal totalIncome, decimal totalExpense, decimal netProfit, string printedBy);
        Task PrintDailySheetAsync(IEnumerable<DailyTransaction> transactions, string title, decimal totalIncome, decimal totalExpense, decimal netBalance, decimal treasuryBalance, decimal walletBalance, string printedBy);
    }
}
