using Pharmacy.Core.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

public sealed class CashboxService
{
    private readonly CashboxRepository _cashbox;
    private readonly AccountingReportRepository _reports;

    public CashboxService(CashboxRepository cashbox, AccountingReportRepository reports)
    {
        _cashbox = cashbox;
        _reports = reports;
    }

    public CashboxSnapshot GetSnapshot() => _cashbox.GetSnapshot();
    public CashStatement GetStatement(DateTime from, DateTime to, string? userId = null) => _cashbox.GetStatement(from, to, userId);
    public List<VoucherCategory> ListCategories(string? kind = null) => _cashbox.ListCategories(kind);
    public List<CashVoucher> ListVouchers(int limit = 80) => _cashbox.ListVouchers(limit);
    public OpeningPreview PreviewOpening(long countedCashMinor) => _cashbox.PreviewOpening(countedCashMinor);
    public OpeningPreview ConfirmOpening(OpeningConfirmRequest request) => _cashbox.ConfirmOpening(request);
    public CashVoucher PostVoucher(CashVoucherRequest request) => _cashbox.PostVoucher(request);
    public CashVoucher ReverseVoucher(CashVoucherReverseRequest request) => _cashbox.ReverseVoucher(request);
    public CashReconciliationRecord RecordCount(CashCountRequest request) => _cashbox.RecordCount(request);
    public CashReconciliationRecord Approve(string id, string userId) => _cashbox.Approve(id, userId);
    public List<CashReconciliationRecord> ListReconciliations(int limit = 40) => _cashbox.ListReconciliations(limit);
    public IntegrityReport CheckIntegrity() => _reports.CheckIntegrity();
    public List<FinancialHealthFinding> GetFinancialHealth() => _reports.GetFinancialHealth();
    public List<TrialBalanceRow> GetTrialBalance() => _reports.GetTrialBalance();
    public IncomeStatement GetIncomeStatement(DateTime from, DateTime to) => _reports.GetIncomeStatement(from, to);
    public List<LedgerLineRow> GetAccountLedger(string code, DateTime from, DateTime to) => _reports.GetAccountLedger(code, from, to);
    public long GetAccountOpeningMinor(string code, DateTime from) => _reports.GetAccountOpeningMinor(code, from);
    public long CashInToday() => _reports.CashInToday();
    public long ExpensesToday() => _reports.ExpensesToday();
    public DailyCashSummary GetDailyCashSummary(DateTime day) => _reports.GetDailyCashSummary(day);
    public List<ChannelTotalRow> GetNonCashSummary(DateTime from, DateTime to) => _reports.GetNonCashSummary(from, to);
    public List<EmployeeCashRow> GetEmployeeCashAccountability(DateTime from, DateTime to) => _reports.GetEmployeeCashAccountability(from, to);
    public CashStatement GetStatement(ReportPeriod period, string? foreignCashAccountId = null) =>
        _cashbox.GetStatement(period, foreignCashAccountId: foreignCashAccountId);
    public IncomeStatement GetIncomeStatement(ReportPeriod period) => _reports.GetIncomeStatement(period);
    public List<LedgerLineRow> GetAccountLedger(string code, ReportPeriod period) => _reports.GetAccountLedger(code, period);
    public long GetAccountOpeningMinor(string code, ReportPeriod period) => _reports.GetAccountOpeningMinor(code, period);
    public DailyCashSummary GetDailyCashSummary(ReportPeriod period) => _reports.GetDailyCashSummary(period);
    public List<ChannelTotalRow> GetNonCashSummary(ReportPeriod period) => _reports.GetNonCashSummary(period);
    public List<EmployeeCashRow> GetEmployeeCashAccountability(ReportPeriod period) => _reports.GetEmployeeCashAccountability(period);
    public UnifiedLedgerResult GetUnifiedLedger(UnifiedLedgerQuery query) => _reports.GetUnifiedLedger(query);
}
