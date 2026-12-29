using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

/// <summary>
/// General transfers between financial accounts. Each transfer is an immutable row plus one balanced
/// journal entry (debit destination, credit source); a reversal is a second row and a reversing entry.
/// Cashbox vouchers and their historical transfers are not touched.
/// </summary>
public sealed class FinancialTransferRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public FinancialTransferRepository(SqliteConnectionFactory factory)
        : this(factory, new SqliteUnitOfWork(factory))
    {
    }

    public FinancialTransferRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public List<FinancialTransfer> List(DateTime fromDate, DateTime toDate, string? financialAccountId = null) =>
        List(ReportPeriod.Days(fromDate, toDate), financialAccountId);

    public List<FinancialTransfer> List(ReportPeriod period, string? financialAccountId = null)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = SelectSql + $"""
            WHERE {period.In("t.BusinessDate", "t.TransferDateUtc")}
              AND (@Account IS NULL OR t.FromFinancialAccountId = @Account OR t.ToFinancialAccountId = @Account)
            ORDER BY t.BusinessDate DESC, t.CreatedAtUtc DESC, t.TransferNumber DESC;
            """;
        period.Bind(cmd);
        cmd.Parameters.AddWithValue("@Account", string.IsNullOrWhiteSpace(financialAccountId) ? DBNull.Value : financialAccountId);
        var list = new List<FinancialTransfer>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(Map(reader));
        return list;
    }

    public FinancialTransfer? GetById(string id)
    {
        using var conn = _factory.OpenConnection();
        return Load(conn, null, id);
    }

    public FinancialTransferDateBounds GetDateBounds()
    {
        using var conn = _factory.OpenConnection();
        var today = DateTime.Today;
        var cutover = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.CutoverUtc);
        var closed = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.ClosedThroughBusinessDate);
        var min = today.AddYears(-5);
        if (!string.IsNullOrWhiteSpace(cutover) && ParseDay(LedgerWriter.BusinessDate(cutover)) is { } cut && cut > min)
            min = cut;
        if (ParseDay(closed) is { } closedDay && closedDay.AddDays(1) > min)
            min = closedDay.AddDays(1);
        return new FinancialTransferDateBounds
        {
            MinDate = min > today ? today : min,
            MaxDate = today,
            AccountingEnabled = !string.IsNullOrWhiteSpace(cutover)
        };
    }

    public FinancialTransfer Create(FinancialTransferRequest request)
    {
        var nowLocal = DateTime.Now;
        FinancialTransferRules.Validate(request, nowLocal.Date);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsTransfer);
            CashierCustody.RequireUsableBy(conn, tx, request.FromFinancialAccountId, shiftRefund: false);
            CashierCustody.RequireUsableBy(conn, tx, request.ToFinancialAccountId, shiftRefund: false);
            return CreateInTx(conn, tx, request, actor, nowLocal);
        });
    }

    /// <summary>For a caller that already checked its own permission and holds the write transaction.</summary>
    internal static FinancialTransfer CreateInTx(
        SqliteConnection conn, SqliteTransaction tx, FinancialTransferRequest request, User actor, DateTime nowLocal, bool movesCashierCustody = false,
        bool reservesCashierFloat = false)
    {
            var existingId = FindIdByClientRequest(conn, tx, request.ClientRequestId);
            if (existingId is not null)
                return Load(conn, tx, existingId)!;

            var cutover = LedgerWriter.ReadSetting(conn, tx, AccountingSettingKeys.CutoverUtc);
            if (string.IsNullOrWhiteSpace(cutover))
                throw new InvalidOperationException(FinancialTransferRules.AccountingDisabledMessage);

            var transferDate = (request.TransferDate ?? nowLocal).Date;
            var dateError = FinancialTransferRules.DateError(
                transferDate,
                nowLocal.Date,
                LedgerWriter.ReadSetting(conn, tx, AccountingSettingKeys.ClosedThroughBusinessDate),
                LedgerWriter.BusinessDate(cutover));
            if (dateError is not null)
                throw new InvalidOperationException(dateError);

            var source = LoadEligible(conn, tx, request.FromFinancialAccountId);
            var destination = LoadEligible(conn, tx, request.ToFinancialAccountId);
            if (source.AccountId == destination.AccountId)
                throw new InvalidOperationException(FinancialTransferRules.SameAccountMessage);
            RequireCashboxOpenedIfInvolved(conn, tx, source, destination);

            var negative = FinancialTransferRules.NegativeBalanceError(source, request.AmountMinor, LedgerWriter.CurrencySymbol(conn, tx));
            if (negative is not null)
                throw new InvalidOperationException(negative);

            var received = FinancialTransferRules.ReceivedAmount(source, destination, request.AmountMinor, request.ReceivedMinor);
            var rate = FinancialTransferRules.ImpliedRate(source, destination, request.AmountMinor, received);
            // Base value entering the destination: the base side when there is one, otherwise the cost of what left.
            var baseMinor = !source.IsForeign ? request.AmountMinor
                : !destination.IsForeign ? received
                : ForeignLedger.CarryingValue(conn, tx, source.AccountCode, request.AmountMinor);
            if (rate is { } used)
                ForeignLedger.RememberRate(conn, tx, source.CurrencyCode ?? destination.CurrencyCode!, used);

            var entryDateUtc = FinancialTransferRules.EntryDateUtc(transferDate, nowLocal);
            var transfer = new FinancialTransfer
            {
                Id = Guid.NewGuid().ToString("D"),
                TransferNumber = NextNumber(conn, tx, "FTR", entryDateUtc),
                FromFinancialAccountId = source.Id,
                ToFinancialAccountId = destination.Id,
                FromAccountId = source.AccountId,
                ToAccountId = destination.AccountId,
                FromAccountName = source.NameAr,
                ToAccountName = destination.NameAr,
                FromAccountCode = source.AccountCode,
                ToAccountCode = destination.AccountCode,
                AmountMinor = request.AmountMinor,
                ReceivedMinor = received,
                BaseMinor = baseMinor,
                ExchangeRate = rate,
                FromCurrencyCode = source.CurrencyCode,
                ToCurrencyCode = destination.CurrencyCode,
                TransferDateUtc = entryDateUtc,
                BusinessDate = LedgerWriter.BusinessDate(entryDateUtc),
                Reference = request.Reference,
                Notes = request.Notes,
                ResponsibleUserId = actor.Id,
                ResponsibleFullName = actor.FullName,
                ClientRequestId = request.ClientRequestId,
                CreatedAtUtc = UtcClock.NowIso()
            };

            // Queued before the journal entry so a receiver sees the transfer before lines that reference it.
            EnqueueAppend(conn, tx, transfer);

            var description = $"تحويل {transfer.TransferNumber}: من {source.NameAr} إلى {destination.NameAr}"
                + (transfer.Reference is null ? "" : " — " + transfer.Reference);
            transfer.JournalEntryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.FinancialTransfer,
                SourceId = transfer.Id,
                SourcePurpose = JournalPurposes.Post,
                Description = description,
                ResponsibleUserId = actor.Id,
                EntryDateUtc = entryDateUtc,
                ClientRequestId = "ftr:" + transfer.ClientRequestId,
                MovesCashierCustody = movesCashierCustody,
                ReservesCashierFloat = reservesCashierFloat,
                Lines = PostingRules.CurrencyTransfer(
                    source.AccountCode,
                    FinancialTransferRules.MethodForKind(source.Kind),
                    source.IsForeign ? transfer.AmountMinor : null,
                    destination.AccountCode,
                    FinancialTransferRules.MethodForKind(destination.Kind),
                    destination.IsForeign ? transfer.ReceivedMinor : null,
                    baseMinor)
            }) ?? throw new InvalidOperationException(FinancialTransferRules.AccountingDisabledMessage);

            Insert(conn, tx, transfer);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialTransferRecorded,
                $"{transfer.TransferNumber}: {source.NameAr} → {destination.NameAr} {AmountText(transfer, LedgerWriter.CurrencySymbol(conn, tx))}");
            return Load(conn, tx, transfer.Id)!;
    }

    public FinancialTransfer Reverse(FinancialTransferReverseRequest request)
    {
        FinancialTransferRules.Validate(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsTransfer);

            var existingId = FindIdByClientRequest(conn, tx, request.ClientRequestId);
            if (existingId is not null)
                return Load(conn, tx, existingId)!;

            var original = Load(conn, tx, request.TransferId.Trim())
                ?? throw new InvalidOperationException(FinancialTransferRules.NotFoundMessage);
            if (original.IsReversal)
                throw new InvalidOperationException(FinancialTransferRules.ReverseOfReverseMessage);
            if (original.IsReversed)
                throw new InvalidOperationException(FinancialTransferRules.AlreadyReversedMessage);

            CashierCustody.RequireUsableBy(conn, tx, original.FromFinancialAccountId, shiftRefund: false);
            CashierCustody.RequireUsableBy(conn, tx, original.ToFinancialAccountId, shiftRefund: false);

            // Money flows back: the original destination is now the credited side.
            var source = FinancialAccountRepository.Load(conn, tx, original.ToFinancialAccountId)
                ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
            var destination = FinancialAccountRepository.Load(conn, tx, original.FromFinancialAccountId)
                ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
            if (!source.IsActive || !destination.IsActive)
                throw new InvalidOperationException(FinancialTransferRules.InactiveAccountForReversalMessage);
            RequireCashboxOpenedIfInvolved(conn, tx, source, destination);

            var negative = FinancialTransferRules.NegativeBalanceError(source, original.ReceivedMinor, LedgerWriter.CurrencySymbol(conn, tx));
            if (negative is not null)
                throw new InvalidOperationException(negative);

            var originalEntry = original.JournalEntryId
                ?? throw new InvalidOperationException("قيد التحويل الأصلي غير موجود.");

            var now = UtcClock.NowIso();
            var reversal = new FinancialTransfer
            {
                Id = Guid.NewGuid().ToString("D"),
                TransferNumber = NextNumber(conn, tx, "RFT", now),
                FromFinancialAccountId = source.Id,
                ToFinancialAccountId = destination.Id,
                FromAccountId = source.AccountId,
                ToAccountId = destination.AccountId,
                FromAccountName = source.NameAr,
                ToAccountName = destination.NameAr,
                FromAccountCode = source.AccountCode,
                ToAccountCode = destination.AccountCode,
                AmountMinor = original.ReceivedMinor,
                ReceivedMinor = original.AmountMinor,
                BaseMinor = original.FromCurrencyCode is null ? original.AmountMinor : original.BaseMinor,
                ExchangeRate = original.ExchangeRate,
                FromCurrencyCode = original.ToCurrencyCode,
                ToCurrencyCode = original.FromCurrencyCode,
                TransferDateUtc = now,
                BusinessDate = LedgerWriter.BusinessDate(now),
                Reference = original.TransferNumber,
                ResponsibleUserId = actor.Id,
                ResponsibleFullName = actor.FullName,
                ClientRequestId = request.ClientRequestId,
                ReversesTransferId = original.Id,
                ReversalReason = request.Reason,
                CreatedAtUtc = now
            };

            EnqueueAppend(conn, tx, reversal);

            reversal.JournalEntryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.FinancialTransfer,
                SourceId = reversal.Id,
                SourcePurpose = JournalPurposes.Reverse,
                Description = $"عكس {original.TransferNumber}: {request.Reason}",
                ResponsibleUserId = actor.Id,
                EntryDateUtc = now,
                ReversesEntryId = originalEntry,
                ClientRequestId = "ftr:" + reversal.ClientRequestId,
                Lines = PostingRules.Reverse(LedgerWriter.LoadLines(conn, tx, originalEntry))
            }) ?? throw new InvalidOperationException(FinancialTransferRules.AccountingDisabledMessage);

            Insert(conn, tx, reversal);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialTransferReversed,
                $"{original.TransferNumber} ← {reversal.TransferNumber}: {request.Reason}");
            return Load(conn, tx, reversal.Id)!;
        });
    }

    /// <summary>Loads an account and confirms both its financial row and ledger account may carry a transfer.</summary>
    private static FinancialAccount LoadEligible(SqliteConnection conn, SqliteTransaction tx, string financialAccountId)
    {
        var account = FinancialAccountRepository.Load(conn, tx, financialAccountId)
            ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
        var inactive = FinancialTransferRules.InactiveError(account);
        if (inactive is not null)
            throw new InvalidOperationException(inactive);

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT IsActive, IsPostable, Type FROM Accounts WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", account.AccountId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()
            || reader.GetInt32(0) != 1
            || reader.GetInt32(1) != 1
            || !string.Equals(reader.GetString(2), AccountTypes.Asset, StringComparison.Ordinal))
            throw new InvalidOperationException($"الحساب «{account.NameAr}» غير صالح للتحويل.");
        return account;
    }

    private static void RequireCashboxOpenedIfInvolved(SqliteConnection conn, SqliteTransaction tx, FinancialAccount a, FinancialAccount b)
    {
        var touchesCashbox = a.AccountCode == AccountCodes.Cash || b.AccountCode == AccountCodes.Cash;
        if (touchesCashbox && !LedgerWriter.CashboxOpened(conn, tx))
            throw new InvalidOperationException(FinancialTransferRules.CashboxNotOpenedMessage);
    }

    private static string NextNumber(SqliteConnection conn, SqliteTransaction tx, string prefix, string dateUtc)
    {
        var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
        var year = UtcClock.ParseUtc(dateUtc).Year;
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"{prefix}_{year}");
            var number = $"{prefix}-{deviceCode}-{year}-{seq:D6}";
            using var exists = conn.CreateCommand();
            exists.Transaction = tx;
            exists.CommandText = "SELECT 1 FROM FinancialTransfers WHERE TransferNumber = @Number LIMIT 1;";
            exists.Parameters.AddWithValue("@Number", number);
            if (exists.ExecuteScalar() is null)
                return number;
        }

        throw new InvalidOperationException("تعذر توليد رقم فريد للتحويل.");
    }

    private static void EnqueueAppend(SqliteConnection conn, SqliteTransaction tx, FinancialTransfer t) =>
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.FinancialTransfer, t.Id, SyncOperations.Append, new
        {
            t.Id,
            t.TransferNumber,
            t.FromFinancialAccountId,
            t.ToFinancialAccountId,
            t.FromAccountCode,
            t.ToAccountCode,
            t.AmountMinor,
            t.ReceivedMinor,
            t.BaseMinor,
            t.FromCurrencyCode,
            t.ToCurrencyCode,
            ExchangeRate = t.ExchangeRate is { } rate ? ExchangeRules.RateText(rate) : null,
            t.TransferDateUtc,
            t.BusinessDate,
            t.Reference,
            t.Notes,
            t.ResponsibleUserId,
            t.ClientRequestId,
            t.ReversesTransferId,
            t.ReversalReason
        });

    private static void Insert(SqliteConnection conn, SqliteTransaction tx, FinancialTransfer t)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO FinancialTransfers (
                Id, TransferNumber, FromFinancialAccountId, ToFinancialAccountId, FromAccountId, ToAccountId,
                AmountMinor, TransferDateUtc, BusinessDate, Reference, Notes, ResponsibleUserId, ClientRequestId,
                JournalEntryId, ReversesTransferId, ReversalReason, CreatedAtUtc, ReceivedMinor, BaseMinor, ExchangeRate)
            VALUES (
                @Id, @Number, @FromFin, @ToFin, @From, @To,
                @Amount, @Date, @Business, @Reference, @Notes, @UserId, @ClientRequestId,
                @Entry, @Reverses, @Reason, @Created, @Received, @Base, @Rate);
            """;
        cmd.Parameters.AddWithValue("@Id", t.Id);
        cmd.Parameters.AddWithValue("@Number", t.TransferNumber);
        cmd.Parameters.AddWithValue("@FromFin", t.FromFinancialAccountId);
        cmd.Parameters.AddWithValue("@ToFin", t.ToFinancialAccountId);
        cmd.Parameters.AddWithValue("@From", t.FromAccountId);
        cmd.Parameters.AddWithValue("@To", t.ToAccountId);
        cmd.Parameters.AddWithValue("@Amount", t.AmountMinor);
        cmd.Parameters.AddWithValue("@Received", t.ReceivedMinor);
        cmd.Parameters.AddWithValue("@Base", t.BaseMinor);
        cmd.Parameters.AddWithValue("@Rate", t.ExchangeRate is { } rate ? ExchangeRules.RateText(rate) : DBNull.Value);
        cmd.Parameters.AddWithValue("@Date", t.TransferDateUtc);
        cmd.Parameters.AddWithValue("@Business", t.BusinessDate);
        cmd.Parameters.AddWithValue("@Reference", (object?)t.Reference ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Notes", (object?)t.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UserId", t.ResponsibleUserId);
        cmd.Parameters.AddWithValue("@ClientRequestId", t.ClientRequestId);
        cmd.Parameters.AddWithValue("@Entry", (object?)t.JournalEntryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Reverses", (object?)t.ReversesTransferId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Reason", (object?)t.ReversalReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Created", t.CreatedAtUtc);
        cmd.ExecuteNonQuery();
    }

    private static string? FindIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM FinancialTransfers WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static string AmountText(FinancialTransfer t, string baseSymbol)
    {
        var sent = Money.FormatPlain(t.AmountMinor, t.FromCurrencyCode ?? baseSymbol);
        return t.FromCurrencyCode == t.ToCurrencyCode
            ? sent
            : $"{sent} مقابل {Money.FormatPlain(t.ReceivedMinor, t.ToCurrencyCode ?? baseSymbol)}";
    }

    private static DateTime? ParseDay(string? value) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    internal static FinancialTransfer? Load(SqliteConnection conn, SqliteTransaction? tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = SelectSql + "WHERE t.Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private const string SelectSql = """
        SELECT t.Id, t.TransferNumber, t.FromFinancialAccountId, t.ToFinancialAccountId, t.FromAccountId, t.ToAccountId,
               ff.NameAr, ft.NameAr, af.Code, at.Code, t.AmountMinor, t.TransferDateUtc, t.BusinessDate,
               t.Reference, t.Notes, t.ResponsibleUserId, COALESCE(u.FullName, ''), t.ClientRequestId, t.JournalEntryId,
               t.ReversesTransferId, o.TransferNumber, t.ReversalReason, r.Id, r.TransferNumber, t.CreatedAtUtc,
               ff.Code, ft.Code, COALESCE(t.ReceivedMinor, t.AmountMinor), COALESCE(t.BaseMinor, t.AmountMinor), t.ExchangeRate,
               ff.CurrencyCode, ft.CurrencyCode
        FROM FinancialTransfers t
        INNER JOIN FinancialAccounts ff ON ff.Id = t.FromFinancialAccountId
        INNER JOIN FinancialAccounts ft ON ft.Id = t.ToFinancialAccountId
        INNER JOIN Accounts af ON af.Id = t.FromAccountId
        INNER JOIN Accounts at ON at.Id = t.ToAccountId
        LEFT JOIN Users u ON u.Id = t.ResponsibleUserId
        LEFT JOIN FinancialTransfers o ON o.Id = t.ReversesTransferId
        LEFT JOIN FinancialTransfers r ON r.ReversesTransferId = t.Id

        """;

    private static FinancialTransfer Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        TransferNumber = r.GetString(1),
        FromFinancialAccountId = r.GetString(2),
        ToFinancialAccountId = r.GetString(3),
        FromAccountId = r.GetString(4),
        ToAccountId = r.GetString(5),
        FromAccountName = r.GetString(6),
        ToAccountName = r.GetString(7),
        FromAccountCode = r.GetString(8),
        ToAccountCode = r.GetString(9),
        AmountMinor = r.GetInt64(10),
        TransferDateUtc = r.GetString(11),
        BusinessDate = r.GetString(12),
        Reference = r.IsDBNull(13) ? null : r.GetString(13),
        Notes = r.IsDBNull(14) ? null : r.GetString(14),
        ResponsibleUserId = r.GetString(15),
        ResponsibleFullName = r.GetString(16),
        ClientRequestId = r.GetString(17),
        JournalEntryId = r.IsDBNull(18) ? null : r.GetString(18),
        ReversesTransferId = r.IsDBNull(19) ? null : r.GetString(19),
        ReversesTransferNumber = r.IsDBNull(20) ? null : r.GetString(20),
        ReversalReason = r.IsDBNull(21) ? null : r.GetString(21),
        ReversedByTransferId = r.IsDBNull(22) ? null : r.GetString(22),
        ReversedByTransferNumber = r.IsDBNull(23) ? null : r.GetString(23),
        CreatedAtUtc = r.GetString(24),
        FromFinancialAccountCode = r.FieldCount > 25 && !r.IsDBNull(25) ? r.GetString(25) : string.Empty,
        ToFinancialAccountCode = r.FieldCount > 26 && !r.IsDBNull(26) ? r.GetString(26) : string.Empty,
        ReceivedMinor = r.GetInt64(27),
        BaseMinor = r.GetInt64(28),
        ExchangeRate = r.IsDBNull(29) ? null : ExchangeRules.ParseRate(r.GetString(29)),
        FromCurrencyCode = r.IsDBNull(30) ? null : r.GetString(30),
        ToCurrencyCode = r.IsDBNull(31) ? null : r.GetString(31)
    };
}
