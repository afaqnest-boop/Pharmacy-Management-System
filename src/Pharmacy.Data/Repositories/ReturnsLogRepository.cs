using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Reports;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

/// <summary>
/// Unified read of invoice, quick, and purchase returns. Each document is listed once;
/// quick-return sale allocations are not expanded into extra rows.
/// </summary>
public sealed class ReturnsLogRepository
{
    private readonly SqliteConnectionFactory _factory;

    public ReturnsLogRepository(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    public ReturnsLogReport GetLog(ReturnsLogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (fromIso, toIso) = ToUtcRange(query.LocalFrom, query.LocalTo);
        var kind = string.IsNullOrWhiteSpace(query.Kind) ? null : query.Kind.Trim();
        var account = string.IsNullOrWhiteSpace(query.FinancialAccountId) ? null : query.FinancialAccountId.Trim();
        var search = (query.Search ?? "").Trim();

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Kind, Id, ReturnNumber, ReturnDateUtc, PartyName, PartyCode,
                   FinancialAccountId, AccountName, AccountIsActive,
                   MerchandiseValueMinor, DebtCancelledMinor, RefundMinor,
                   EmployeeName, EmployeeCode, SourceDocumentId, SourceDocumentNumber, ReturnReason, SupplierCreditMinor
            FROM (
                SELECT
                    'SaleReturn' AS Kind,
                    r.Id,
                    r.ReturnNumber,
                    r.ReturnDateUtc,
                    COALESCE(NULLIF(TRIM(c.Name), ''), NULLIF(TRIM(s.CustomerName), ''), 'عميل نقدي') AS PartyName,
                    c.Code AS PartyCode,
                    r.FinancialAccountId,
                    fa.NameAr AS AccountName,
                    fa.IsActive AS AccountIsActive,
                    r.MerchandiseValueMinor,
                    r.DebtCancelledMinor,
                    r.RefundMinor,
                    COALESCE(u.FullName, '') AS EmployeeName,
                    u.Code AS EmployeeCode,
                    r.SaleId AS SourceDocumentId,
                    s.InvoiceNumber AS SourceDocumentNumber,
                    r.ReturnReason,
                    0 AS SupplierCreditMinor
                FROM SaleReturns r
                INNER JOIN Sales s ON s.Id = r.SaleId
                LEFT JOIN Customers c ON c.Id = s.CustomerId
                LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
                LEFT JOIN Users u ON u.Id = r.RecordedByUserId

                UNION ALL

                SELECT
                    'QuickSaleReturn',
                    r.Id,
                    r.ReturnNumber,
                    r.ReturnDateUtc,
                    COALESCE(NULLIF(TRIM(c.Name), ''), 'مرتجع سريع'),
                    c.Code,
                    r.FinancialAccountId,
                    fa.NameAr,
                    fa.IsActive,
                    r.MerchandiseValueMinor,
                    r.DebtCancelledMinor,
                    r.RefundMinor,
                    COALESCE(u.FullName, ''),
                    u.Code,
                    NULL,
                    NULL,
                    r.ReturnReason,
                    0
                FROM QuickSaleReturns r
                LEFT JOIN Customers c ON c.Id = r.CustomerId
                LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
                LEFT JOIN Users u ON u.Id = r.RecordedByUserId

                UNION ALL

                SELECT
                    'PurchaseReturn',
                    r.Id,
                    r.ReturnNumber,
                    r.ReturnDateUtc,
                    COALESCE(NULLIF(TRIM(sup.Name), ''), 'مورد غير محدد'),
                    sup.Code,
                    r.FinancialAccountId,
                    fa.NameAr,
                    fa.IsActive,
                    r.MerchandiseValueMinor,
                    r.DebtCancelledMinor,
                    r.RefundMinor,
                    COALESCE(u.FullName, ''),
                    u.Code,
                    r.PurchaseId,
                    p.InvoiceNumber,
                    r.ReturnReason,
                    r.SupplierCreditMinor
                FROM PurchaseReturns r
                INNER JOIN Purchases p ON p.Id = r.PurchaseId
                LEFT JOIN Suppliers sup ON sup.Id = p.SupplierId
                LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
                LEFT JOIN Users u ON u.Id = r.RecordedByUserId
            )
            WHERE ReturnDateUtc >= @From AND ReturnDateUtc < @To
              AND (@Kind IS NULL OR Kind = @Kind)
              AND (
                    @Account IS NULL
                    OR (@Account = @None AND FinancialAccountId IS NULL AND SupplierCreditMinor = 0)
                    OR FinancialAccountId = @Account
                  )
              AND (
                    @Search = ''
                    OR ReturnNumber LIKE @Like
                    OR PartyName LIKE @Like
                    OR IFNULL(PartyCode, '') LIKE @Like
                    OR EmployeeName LIKE @Like
                    OR IFNULL(EmployeeCode, '') LIKE @Like
                    OR IFNULL(SourceDocumentNumber, '') LIKE @Like
                    OR ReturnReason LIKE @Like
                  )
            ORDER BY ReturnDateUtc DESC, ReturnNumber DESC;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        cmd.Parameters.AddWithValue("@Kind", (object?)kind ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Account", (object?)account ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@None", ReturnsLogKinds.UnspecifiedAccount);
        cmd.Parameters.AddWithValue("@Search", search);
        cmd.Parameters.AddWithValue("@Like", "%" + search + "%");

        var rows = new List<ReturnsLogRow>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var rowKind = reader.GetString(0);
                rows.Add(new ReturnsLogRow
                {
                    Kind = rowKind,
                    KindLabel = ReturnsLogKinds.Label(rowKind),
                    Id = reader.GetString(1),
                    ReturnNumber = reader.GetString(2),
                    ReturnDateUtc = reader.GetString(3),
                    PartyName = reader.GetString(4),
                    PartyCode = reader.IsDBNull(5) ? null : reader.GetString(5),
                    FinancialAccountId = reader.IsDBNull(6) ? null : reader.GetString(6),
                    FinancialAccountNameAr = reader.IsDBNull(7) ? null : reader.GetString(7),
                    FinancialAccountIsActive = reader.IsDBNull(8) || reader.GetInt64(8) != 0,
                    MerchandiseValueMinor = reader.GetInt64(9),
                    DebtCancelledMinor = reader.GetInt64(10),
                    RefundMinor = reader.GetInt64(11),
                    EmployeeName = reader.GetString(12),
                    EmployeeCode = reader.IsDBNull(13) ? null : reader.GetString(13),
                    SourceDocumentId = reader.IsDBNull(14) ? null : reader.GetString(14),
                    SourceDocumentNumber = reader.IsDBNull(15) ? null : reader.GetString(15),
                    ReturnReason = reader.IsDBNull(16) ? "" : reader.GetString(16),
                    SupplierCreditMinor = reader.GetInt64(17)
                });
            }
        }

        return new ReturnsLogReport
        {
            Rows = rows,
            AccountTotals = rows
                .GroupBy(r => r.FinancialAccountId ?? r.FinancialAccountNameAr ?? "", StringComparer.Ordinal)
                .Select(group =>
                {
                    var first = group.First();
                    return new ReturnsLogAccountTotal
                    {
                        FinancialAccountId = first.FinancialAccountId,
                        AccountLabel = FinancialAccountDisplay.AccountColumn(
                            first.FinancialAccountId,
                            first.FinancialAccountNameAr,
                            first.FinancialAccountIsActive),
                        ReturnCount = group.Count(),
                        RefundMinor = group.Sum(r => r.RefundMinor)
                    };
                })
                .OrderBy(t => t.AccountLabel, StringComparer.CurrentCulture)
                .ToList()
        };
    }

    public List<ReturnsLogAccountOption> ListAccounts()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, NameAr, IsActive
            FROM FinancialAccounts
            ORDER BY NameAr, Code;
            """;
        var list = new List<ReturnsLogAccountOption>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ReturnsLogAccountOption
            {
                Id = reader.GetString(0),
                NameAr = reader.GetString(1),
                IsActive = reader.GetInt64(2) != 0
            });
        }

        return list;
    }

    private static (string FromUtcIso, string ToUtcExclusiveIso) ToUtcRange(DateTime localFrom, DateTime localTo)
    {
        var startLocal = DateTime.SpecifyKind(localFrom.Date, DateTimeKind.Local);
        var endLocal = DateTime.SpecifyKind(localTo.Date, DateTimeKind.Local);
        if (endLocal < startLocal)
            (startLocal, endLocal) = (endLocal, startLocal);
        return (UtcClock.ToIso(startLocal.ToUniversalTime()), UtcClock.ToIso(endLocal.Date.AddDays(1).ToUniversalTime()));
    }
}
