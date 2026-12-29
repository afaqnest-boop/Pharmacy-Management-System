using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class CashierShiftRepository
{
    public const int MaxListedShifts = 500;

    /// <summary>The cashier's own boxes and shift. There is no way to ask for another cashier.</summary>
    public CashierDesk GetDesk(string userId) => Read((conn, tx) =>
    {
        var user = UserAccess.Load(conn, tx, userId);
        if (!OperationAuthorization.IsAllowed(user, PharmacyOperation.CashierShiftUse))
            return new CashierDesk();
        var open = CashierCustody.OpenShiftId(conn, tx, userId);
        return new CashierDesk
        {
            IsActivated = true,
            OpenShift = open is null ? null : LoadShift(conn, tx, open),
            Boxes = LoadBoxes(conn, tx, userId),
            ToCorrect = LoadShifts(conn, tx, new CashierShiftQuery(userId, HandoverStatus: HandoverStatuses.Returned)),
            PendingCount = Convert.ToInt32(Scalar(conn, tx, "SELECT COUNT(*) FROM ShiftHandovers WHERE CashierUserId = @Id AND Status = 'Pending';", userId))
        };
    });

    /// <summary>A cashier always gets only own shifts, whatever the filter says. The manager may see everyone's.</summary>
    public List<CashierShift> ListShifts(CashierShiftQuery query, string actingUserId) => Read((conn, tx) =>
        LoadShifts(conn, tx, SeesAll(conn, tx, actingUserId) ? query : query with { CashierUserId = actingUserId }));

    public CashierShift GetShift(string shiftId, string actingUserId) => Read((conn, tx) =>
    {
        var all = SeesAll(conn, tx, actingUserId);
        var shift = LoadShift(conn, tx, shiftId) ?? throw new InvalidOperationException(CashierShiftRules.ShiftNotFoundMessage);
        return all || shift.CashierUserId == actingUserId ? shift : throw new InvalidOperationException(CashierShiftRules.NotYoursMessage);
    });

    public List<CashierEvent> GetEvents(string shiftId, string actingUserId)
    {
        _ = GetShift(shiftId, actingUserId);
        return Read((conn, tx) =>
        {
            using var cmd = Command(conn, tx, """
                SELECT e.EventType, u.FullName, e.OccurredAtUtc, e.PreviousStatus, e.NewStatus, e.Notes
                FROM CashierEvents e INNER JOIN Users u ON u.Id = e.UserId
                WHERE e.ShiftId = @Id ORDER BY e.OccurredAtUtc, e.rowid;
                """, ("@Id", shiftId));
            using var r = cmd.ExecuteReader();
            var list = new List<CashierEvent>();
            while (r.Read())
                list.Add(new CashierEvent
                {
                    EventType = r.GetString(0), UserName = r.GetString(1), OccurredAtUtc = r.GetString(2),
                    PreviousStatus = Null(r, 3), NewStatus = Null(r, 4), Notes = Null(r, 5)
                });
            return list;
        });
    }

    public List<CashierBox> ListBoxes(string actingUserId) => Read((conn, tx) =>
    {
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
        return LoadBoxes(conn, tx, null);
    });

    /// <summary>Active users with the cashier role, activated or not.</summary>
    public List<CashierSetup> ListCashiers(string actingUserId) => Read((conn, tx) =>
    {
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
        var boxes = LoadBoxes(conn, tx, null);
        using var cmd = Command(conn, tx, """
            SELECT u.Id, COALESCE(u.Code, ''), u.FullName, COALESCE(p.IsActive, 0), p.ChangedAtUtc,
                   (SELECT s.ShiftNumber FROM CashierShifts s WHERE s.CashierUserId = u.Id AND s.Status = 'Open'),
                   (SELECT COUNT(*) FROM ShiftHandovers h WHERE h.CashierUserId = u.Id AND h.Status = 'Pending')
            FROM Users u LEFT JOIN CashierProfiles p ON p.UserId = u.Id
            WHERE u.DeletedAtUtc IS NULL AND ((u.IsActive = 1 AND u.Role = 'Cashier' COLLATE NOCASE) OR p.IsActive = 1)
            ORDER BY COALESCE(p.IsActive, 0) DESC, u.FullName;
            """);
        using var r = cmd.ExecuteReader();
        var list = new List<CashierSetup>();
        while (r.Read())
        {
            var id = r.GetString(0);
            list.Add(new CashierSetup
            {
                UserId = id, UserCode = r.GetString(1), FullName = r.GetString(2), IsActivated = r.GetInt32(3) == 1,
                ActivatedAtUtc = r.GetInt32(3) == 1 ? Null(r, 4) : null, OpenShiftNumber = Null(r, 5), PendingHandovers = r.GetInt32(6),
                Boxes = boxes.Where(b => b.CashierUserId == id).ToList()
            });
        }
        return list;
    });

    /// <summary>Main cash accounts a box may hand over to.</summary>
    public List<FinancialAccount> ListMainAccounts(string actingUserId) => Read((conn, tx) =>
    {
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
        return LoadMainAccounts(conn, tx);
    });

    /// <summary>Cash with cashiers, awaiting approval and in the main cashboxes, one row per currency.</summary>
    public List<CustodyPosition> GetPosition(string actingUserId) => Read((conn, tx) =>
    {
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
        var boxes = LoadBoxes(conn, tx, null);
        var mains = LoadMainAccounts(conn, tx);
        return CashierShiftRules.Currencies.Select(c => new CustodyPosition
        {
            CurrencyCode = c.Symbol,
            WithCashiersMinor = boxes.Where(b => b.CurrencyCode == c.Symbol).Sum(b => b.AvailableMinor),
            ReservedMinor = boxes.Where(b => b.CurrencyCode == c.Symbol).Sum(b => b.ReservedMinor),
            AwaitingMinor = boxes.Where(b => b.CurrencyCode == c.Symbol).Sum(b => b.AwaitingMinor),
            MainMinor = mains.Where(a => CurrencyCatalog.Same(a.CurrencyCode ?? Money.DefaultSymbol, c.Symbol)).Sum(a => a.NativeBalanceMinor)
        }).ToList();
    });

    // ── Loading ─────────────────────────────────────────────────────────────

    /// <summary>One consistent snapshot: every figure of a report comes from the same moment.</summary>
    private T Read<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        return work(conn, tx);
    }

    private static bool SeesAll(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        var user = UserAccess.Load(conn, tx, userId);
        if (OperationAuthorization.IsAllowed(user, PharmacyOperation.CashierBoxesManage))
            return true;
        // A cashier who went back to the shared cashbox may still read the own history.
        if (AccessPolicy.IsActive(user) && AccessPolicy.HasRole(user, UserRoles.Cashier))
            return false;
        throw new InvalidOperationException("ليست لديك صلاحية لهذه العملية.");
    }

    private static CashierBox LoadBox(SqliteConnection conn, SqliteTransaction tx, string id) =>
        LoadBoxes(conn, tx, null, id).FirstOrDefault() ?? throw new InvalidOperationException("صندوق الكاشير غير موجود.");

    private static List<CashierBox> LoadBoxes(SqliteConnection conn, SqliteTransaction tx, string? cashierUserId, string? boxId = null)
    {
        using var cmd = Command(conn, tx, $"""
            SELECT b.Id, b.FinancialAccountId, a.Code, COALESCE(fa.Code, ''), fa.NameAr, b.CurrencyCode, b.MainFinancialAccountId, m.NameAr,
                   b.IsActive, b.RowVersion, g.UserId, u.FullName,
                   EXISTS (SELECT 1 FROM CashierShifts s WHERE s.CashierUserId = g.UserId AND s.Status = 'Open'),
                   {CashierCustody.LedgerSql}, {CashierCustody.AwaitingSql}
            FROM CashierBoxes b
            INNER JOIN FinancialAccounts fa ON fa.Id = b.FinancialAccountId
            INNER JOIN Accounts a ON a.Id = fa.AccountId
            INNER JOIN FinancialAccounts m ON m.Id = b.MainFinancialAccountId
            LEFT JOIN CashierBoxAssignments g ON g.BoxId = b.Id AND g.EndedAtUtc IS NULL
            LEFT JOIN Users u ON u.Id = g.UserId
            WHERE (@User IS NULL OR g.UserId = @User) AND (@Box IS NULL OR b.Id = @Box)
            ORDER BY b.IsActive DESC, u.FullName, CASE b.CurrencyCode WHEN '{Money.DefaultSymbol}' THEN 0 WHEN 'ر.س' THEN 1 ELSE 2 END, fa.NameAr;
            """, ("@User", cashierUserId), ("@Box", boxId));
        using var r = cmd.ExecuteReader();
        var list = new List<CashierBox>();
        while (r.Read())
            list.Add(new CashierBox
            {
                Id = r.GetString(0), FinancialAccountId = r.GetString(1), AccountCode = r.GetString(2), Code = r.GetString(3), NameAr = r.GetString(4),
                CurrencyCode = r.GetString(5), MainFinancialAccountId = r.GetString(6), MainAccountName = r.GetString(7),
                IsActive = r.GetInt32(8) == 1, RowVersion = r.GetInt64(9), CashierUserId = Null(r, 10), CashierName = Null(r, 11),
                HasOpenShift = r.GetInt32(12) == 1, LedgerMinor = r.GetInt64(13), AwaitingMinor = r.GetInt64(14)
            });
        foreach (var box in list)
            box.PendingFloats = LoadFloats(conn, tx, "c.BoxId = @Id AND c.ShiftId IS NULL AND c.CancelledAtUtc IS NULL", box.Id);
        return list;
    }

    private static List<FinancialAccount> LoadMainAccounts(SqliteConnection conn, SqliteTransaction tx)
    {
        var ids = new List<string>();
        using (var cmd = Command(conn, tx, """
            SELECT f.Id FROM FinancialAccounts f
            WHERE f.IsActive = 1 AND f.Kind = 'Cash' AND NOT EXISTS (SELECT 1 FROM CashierBoxes b WHERE b.FinancialAccountId = f.Id)
            ORDER BY f.SortOrder, f.CreatedAtUtc;
            """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                ids.Add(r.GetString(0));
        }
        return ids.Select(id => FinancialAccountRepository.Load(conn, tx, id)!).ToList();
    }

    private static CashierShift? LoadShift(SqliteConnection conn, SqliteTransaction tx, string id) =>
        LoadShifts(conn, tx, new CashierShiftQuery(), id).FirstOrDefault();

    private static List<CashierShift> LoadShifts(SqliteConnection conn, SqliteTransaction tx, CashierShiftQuery q, string? id = null)
    {
        var shifts = new List<CashierShift>();
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cmd = Command(conn, tx, $"""
            SELECT s.Id, s.ShiftNumber, s.CashierUserId, u.FullName, s.BusinessDate, s.OpenedAtUtc, s.ClosedAtUtc, s.ClosedByUserId, c.FullName,
                   s.Status, s.CashierNotes, s.RowVersion, s.SummaryJson
            FROM CashierShifts s
            INNER JOIN Users u ON u.Id = s.CashierUserId
            LEFT JOIN Users c ON c.Id = s.ClosedByUserId
            WHERE (@Id IS NULL OR s.Id = @Id)
              AND (@User IS NULL OR s.CashierUserId = @User)
              AND (@From IS NULL OR s.BusinessDate >= @From) AND (@To IS NULL OR s.BusinessDate <= @To)
              AND (@Status IS NULL OR s.Status = @Status)
              AND (@Currency IS NULL OR EXISTS (SELECT 1 FROM CashierShiftBoxes b WHERE b.ShiftId = s.Id AND b.CurrencyCode = @Currency))
              AND (@Handover IS NULL OR @Handover = (SELECT h.Status FROM ShiftHandovers h WHERE h.ShiftId = s.Id ORDER BY h.RevisionNo DESC LIMIT 1))
            ORDER BY s.OpenedAtUtc DESC, s.ShiftNumber DESC LIMIT {MaxListedShifts};
            """, ("@Id", id), ("@User", q.CashierUserId), ("@From", q.From?.ToString("yyyy-MM-dd")), ("@To", q.To?.ToString("yyyy-MM-dd")),
            ("@Status", q.ShiftStatus), ("@Currency", q.CurrencyCode), ("@Handover", q.HandoverStatus)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                shifts.Add(new CashierShift
                {
                    Id = r.GetString(0), ShiftNumber = r.GetString(1), CashierUserId = r.GetString(2), CashierName = r.GetString(3),
                    BusinessDate = r.GetString(4), OpenedAtUtc = r.GetString(5), ClosedAtUtc = Null(r, 6), ClosedByUserId = Null(r, 7),
                    ClosedByName = Null(r, 8), Status = r.GetString(9), CashierNotes = Null(r, 10), RowVersion = r.GetInt64(11)
                });
                if (Null(r, 12) is { } json)
                    summaries[r.GetString(0)] = json;
            }
        }
        foreach (var shift in shifts)
        {
            shift.Boxes = LoadShiftBoxes(conn, tx, shift);
            shift.OpeningFloats = LoadFloats(conn, tx, "c.ShiftId = @Id", shift.Id);
            shift.Handovers = LoadHandovers(conn, tx, "h.ShiftId = @Id", shift.Id);
            shift.Totals = summaries.TryGetValue(shift.Id, out var json)
                ? JsonSerializer.Deserialize<CashierShiftTotals>(json) ?? new()
                : ComputeTotals(conn, tx, shift.Id);
        }
        return shifts;
    }

    /// <summary>Oldest first: that is the order in which shifts use them.</summary>
    private static List<CashierFloat> LoadFloats(SqliteConnection conn, SqliteTransaction tx, string where, string id)
    {
        using var cmd = Command(conn, tx, $"""
            SELECT c.Id, c.TransferId, t.TransferNumber, m.NameAr, c.CashierUserId, c.BoxId, c.CurrencyCode, c.AmountMinor, c.ApprovedByUserId,
                   u.FullName, c.ApprovedAtUtc, c.ShiftId, c.UsedAtUtc, c.CancelledAtUtc
            FROM CashierFloats c
            INNER JOIN FinancialTransfers t ON t.Id = c.TransferId
            INNER JOIN FinancialAccounts m ON m.Id = t.FromFinancialAccountId
            INNER JOIN Users u ON u.Id = c.ApprovedByUserId
            WHERE {where}
            ORDER BY c.ApprovedAtUtc, t.TransferNumber;
            """, ("@Id", id));
        using var r = cmd.ExecuteReader();
        var list = new List<CashierFloat>();
        while (r.Read())
            list.Add(new CashierFloat
            {
                Id = r.GetString(0), TransferId = r.GetString(1), TransferNumber = r.GetString(2), SourceName = r.GetString(3), CashierUserId = r.GetString(4),
                BoxId = r.GetString(5), CurrencyCode = r.GetString(6), AmountMinor = r.GetInt64(7), ApprovedByUserId = r.GetString(8),
                ApprovedByName = r.GetString(9), ApprovedAtUtc = r.GetString(10), ShiftId = Null(r, 11), UsedAtUtc = Null(r, 12), CancelledAtUtc = Null(r, 13)
            });
        return list;
    }

    private static List<CashierShiftBox> LoadShiftBoxes(SqliteConnection conn, SqliteTransaction tx, CashierShift shift)
    {
        var native = CashierCustody.NativeLine;
        using var cmd = Command(conn, tx, $"""
            SELECT sb.BoxId, f.NameAr, a.Code, sb.CurrencyCode, sb.OpeningMinor, sb.ExpectedMinor, sb.CountedMinor, sb.DifferenceMinor,
                   sb.DifferenceReason, sb.RetainedMinor, sb.BookMinor,
                   COALESCE(SUM(CASE WHEN x.SourceType = 'SalePayment' AND {native} > 0 THEN {native} END), 0),
                   COALESCE(SUM(CASE WHEN x.SourceType = 'SalePayment' AND {native} < 0 THEN -({native}) END), 0),
                   COALESCE(SUM(CASE WHEN x.SourceType IN ('SaleReturn', 'QuickSaleReturn') THEN -({native}) END), 0),
                   COALESCE(SUM(CASE WHEN x.SourceType = 'FinancialTransfer' THEN {native} END), 0),
                   COALESCE(SUM(CASE WHEN x.Id IS NOT NULL THEN {native} END), 0)
            FROM CashierShiftBoxes sb
            INNER JOIN CashierBoxes b ON b.Id = sb.BoxId
            INNER JOIN FinancialAccounts f ON f.Id = b.FinancialAccountId
            INNER JOIN Accounts a ON a.Id = f.AccountId
            LEFT JOIN (SELECT e.Id, e.SourceType FROM CashierShiftEntries k INNER JOIN JournalEntries e ON e.Id = k.JournalEntryId
                       WHERE k.ShiftId = @Id) x ON 1 = 1
            LEFT JOIN JournalLines l ON l.JournalEntryId = x.Id AND l.AccountId = f.AccountId
            WHERE sb.ShiftId = @Id
            GROUP BY sb.BoxId
            ORDER BY CASE sb.CurrencyCode WHEN '{Money.DefaultSymbol}' THEN 0 WHEN 'ر.س' THEN 1 ELSE 2 END;
            """, ("@Id", shift.Id));
        using var r = cmd.ExecuteReader();
        var list = new List<CashierShiftBox>();
        while (r.Read())
            list.Add(new CashierShiftBox
            {
                BoxId = r.GetString(0), BoxName = r.GetString(1), AccountCode = r.GetString(2), CurrencyCode = r.GetString(3),
                OpeningMinor = r.GetInt64(4), ExpectedMinor = r.IsDBNull(5) ? r.GetInt64(4) + r.GetInt64(15) : r.GetInt64(5),
                CountedMinor = r.IsDBNull(6) ? null : r.GetInt64(6), DifferenceMinor = r.IsDBNull(7) ? null : r.GetInt64(7),
                DifferenceReason = Null(r, 8), RetainedMinor = r.GetInt64(9), BookMinor = r.GetInt64(10),
                SalesInMinor = r.GetInt64(11), ChangeOutMinor = r.GetInt64(12), RefundOutMinor = r.GetInt64(13), FloatMinor = r.GetInt64(14)
            });
        return list;
    }

    private static CashierShiftTotals ComputeTotals(SqliteConnection conn, SqliteTransaction tx, string shiftId)
    {
        const string linked = """
            WITH e AS (SELECT j.SourceType, j.SourceId FROM CashierShiftEntries k INNER JOIN JournalEntries j ON j.Id = k.JournalEntryId WHERE k.ShiftId = @Id),
                 sold AS (SELECT s.Id, s.NetTotalMinor FROM e INNER JOIN Sales s ON s.Id = e.SourceId WHERE e.SourceType = 'Sale' AND s.Status <> 'Voided'),
                 paid AS (SELECT p.Id, p.PaymentMethod, p.AmountMinor FROM e INNER JOIN SalePayments p ON p.Id = e.SourceId WHERE e.SourceType = 'SalePayment'),
                 back AS (SELECT r.RefundMinor, r.RefundMethod FROM e INNER JOIN SaleReturns r ON r.Id = e.SourceId WHERE e.SourceType = 'SaleReturn'
                          UNION ALL SELECT q.RefundMinor, q.RefundMethod FROM e INNER JOIN QuickSaleReturns q ON q.Id = e.SourceId WHERE e.SourceType = 'QuickSaleReturn'),
                 onsold AS (SELECT COALESCE(SUM(a.AmountMinor), 0) AS Amount FROM paid INNER JOIN SalePaymentAllocations a ON a.PaymentId = paid.Id
                            INNER JOIN sold ON sold.Id = a.SaleId)
            """;
        using var cmd = Command(conn, tx, linked + """

            SELECT (SELECT COUNT(*) FROM sold), (SELECT COALESCE(SUM(NetTotalMinor), 0) FROM sold),
                   (SELECT COALESCE(SUM(AmountMinor), 0) FROM paid WHERE PaymentMethod = 'Cash'),
                   (SELECT COALESCE(SUM(AmountMinor), 0) FROM paid WHERE PaymentMethod = 'Card'),
                   (SELECT COALESCE(SUM(AmountMinor), 0) FROM paid WHERE PaymentMethod = @Bank),
                   (SELECT COALESCE(SUM(AmountMinor), 0) FROM paid),
                   (SELECT Amount FROM onsold),
                   (SELECT COUNT(*) FROM back), (SELECT COALESCE(SUM(RefundMinor), 0) FROM back WHERE RefundMethod = 'Cash');
            """, ("@Id", shiftId), ("@Bank", PaymentMethods.BankTransfer));
        using var r = cmd.ExecuteReader();
        r.Read();
        var (net, cash, card, bank, all, onSold) = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6));
        return new CashierShiftTotals
        {
            SalesCount = r.GetInt32(0), SalesNetMinor = net, CashMinor = cash, CardMinor = card, BankMinor = bank, OtherMinor = all - cash - card - bank,
            CreditMinor = net - onSold, DebtCollectedMinor = all - onSold, RefundCount = r.GetInt32(7), CashRefundMinor = r.GetInt64(8)
        };
    }

    private static ShiftHandover LoadHandover(SqliteConnection conn, SqliteTransaction tx, string id) =>
        LoadHandovers(conn, tx, "h.Id = @Id", id).FirstOrDefault() ?? throw new InvalidOperationException(CashierShiftRules.HandoverNotFoundMessage);

    private static List<ShiftHandover> LoadHandovers(SqliteConnection conn, SqliteTransaction tx, string where, string id)
    {
        var list = new List<ShiftHandover>();
        using (var cmd = Command(conn, tx, $"""
            SELECT h.Id, h.VoucherNumber, h.ShiftId, h.CashierUserId, h.RevisionNo, h.ReplacesHandoverId, h.Status, h.SubmittedAtUtc, h.CashierNotes,
                   h.DecidedAtUtc, h.DecidedByUserId, u.FullName, h.DecisionNotes, h.JournalEntryId, j.EntryNumber, h.RowVersion
            FROM ShiftHandovers h
            LEFT JOIN Users u ON u.Id = h.DecidedByUserId
            LEFT JOIN JournalEntries j ON j.Id = h.JournalEntryId
            WHERE {where} ORDER BY h.RevisionNo;
            """, ("@Id", id)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                list.Add(new ShiftHandover
                {
                    Id = r.GetString(0), VoucherNumber = r.GetString(1), ShiftId = r.GetString(2), CashierUserId = r.GetString(3), RevisionNo = r.GetInt32(4),
                    ReplacesHandoverId = Null(r, 5), Status = r.GetString(6), SubmittedAtUtc = r.GetString(7), CashierNotes = Null(r, 8),
                    DecidedAtUtc = Null(r, 9), DecidedByUserId = Null(r, 10), DecidedByName = Null(r, 11), DecisionNotes = Null(r, 12),
                    JournalEntryId = Null(r, 13), JournalEntryNumber = Null(r, 14), RowVersion = r.GetInt64(15)
                });
        }
        foreach (var voucher in list)
        {
            using var cmd = Command(conn, tx, $"""
                SELECT l.BoxId, f.NameAr, l.CurrencyCode, l.ExpectedMinor, l.CountedMinor, l.DifferenceMinor, l.DifferenceReason, l.RetainedMinor,
                       l.BookMinor, l.HandoverMinor, l.ReceivedMinor, m.NameAr
                FROM ShiftHandoverLines l
                INNER JOIN CashierBoxes b ON b.Id = l.BoxId
                INNER JOIN FinancialAccounts f ON f.Id = b.FinancialAccountId
                LEFT JOIN FinancialAccounts m ON m.Id = l.MainFinancialAccountId
                WHERE l.HandoverId = @Id
                ORDER BY CASE l.CurrencyCode WHEN '{Money.DefaultSymbol}' THEN 0 WHEN 'ر.س' THEN 1 ELSE 2 END;
                """, ("@Id", voucher.Id));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                voucher.Lines.Add(new ShiftHandoverLine
                {
                    BoxId = r.GetString(0), BoxName = r.GetString(1), CurrencyCode = r.GetString(2), ExpectedMinor = r.GetInt64(3), CountedMinor = r.GetInt64(4),
                    DifferenceMinor = r.GetInt64(5), DifferenceReason = Null(r, 6), RetainedMinor = r.GetInt64(7), BookMinor = r.GetInt64(8),
                    HandoverMinor = r.GetInt64(9), ReceivedMinor = r.IsDBNull(10) ? null : r.GetInt64(10), MainAccountName = Null(r, 11)
                });
        }
        return list;
    }

    private static string? Null(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
