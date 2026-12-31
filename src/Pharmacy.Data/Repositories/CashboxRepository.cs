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

public sealed class CashboxRepository
{
    public const string MainCashboxId = "cashbox-main";
    public const string AlreadyOpenedMessage = "الصندوق مفتوح مسبقاً.";
    public const string NotOpenedMessage = "افتح الصندوق بعد مطابقة الأرصدة الافتتاحية.";
    public const string AlreadyReversedMessage = "هذا السند معكوس مسبقاً.";
    public const string ReverseOfReverseMessage = "لا يمكن عكس سند عكسي.";
    public const string DayCloseExistsMessage = "تم إقفال هذا اليوم مسبقاً.";
    public const string AlreadyApprovedMessage = "هذه التسوية معتمدة مسبقاً.";

    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public CashboxRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public CashboxSnapshot GetSnapshot()
    {
        using var conn = _factory.OpenConnection();
        return new CashboxSnapshot
        {
            Id = MainCashboxId,
            NameAr = "الصندوق الرئيسي",
            IsOpened = LedgerWriter.CashboxOpened(conn, null),
            CurrentBalanceMinor = LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash),
            CutoverUtc = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.CutoverUtc),
            ClosedThroughBusinessDate = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.ClosedThroughBusinessDate)
        };
    }

    public CashStatement GetStatement(DateTime localFrom, DateTime localTo, string? responsibleUserId = null) =>
        GetStatement(ReportPeriod.Days(localFrom, localTo), responsibleUserId);

    /// <param name="foreignCashAccountId">A foreign cash box, listed in its own currency; null lists the main cashbox.</param>
    public CashStatement GetStatement(ReportPeriod period, string? responsibleUserId = null, string? foreignCashAccountId = null)
    {
        using var conn = _factory.OpenConnection();
        var box = foreignCashAccountId is null ? null : LoadForeignCashAccount(conn, null, foreignCashAccountId);
        var code = box?.AccountCode ?? AccountCodes.Cash;
        var (moneyIn, moneyOut) = box is null
            ? ("l.DebitMinor", "l.CreditMinor")
            : ("MAX(COALESCE(l.ForeignMinor, 0), 0)", "MAX(-COALESCE(l.ForeignMinor, 0), 0)");
        var statement = new CashStatement { CurrencyCode = box?.CurrencyCode };

        using (var open = conn.CreateCommand())
        {
            open.CommandText = $"""
                SELECT COALESCE(SUM({moneyIn}), 0) - COALESCE(SUM({moneyOut}), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND {period.Before("e.BusinessDate", "e.EntryDateUtc")};
                """;
            open.Parameters.AddWithValue("@Code", code);
            period.Bind(open);
            statement.OpeningMinor = Convert.ToInt64(open.ExecuteScalar());
        }

        using var cmd = conn.CreateCommand();
        var userFilter = string.IsNullOrWhiteSpace(responsibleUserId) ? "" : "AND e.ResponsibleUserId = @UserId";
        cmd.CommandText = $"""
            SELECT e.EntryDateUtc, e.BusinessDate, e.JournalSeq, {moneyIn}, {moneyOut},
                   e.Description, l.PaymentMethod, COALESCE(u.FullName, ''), e.SourceType, e.SourceId,
                   CASE e.SourceType
                       WHEN 'Sale' THEN (SELECT InvoiceNumber FROM Sales WHERE Id = e.SourceId)
                       WHEN 'SaleVoid' THEN (SELECT InvoiceNumber FROM Sales WHERE Id = e.SourceId)
                       WHEN 'SalePayment' THEN (SELECT PaymentNumber FROM SalePayments WHERE Id = e.SourceId)
                       WHEN 'SaleReturn' THEN (SELECT ReturnNumber FROM SaleReturns WHERE Id = e.SourceId)
                       WHEN 'QuickSaleReturn' THEN (SELECT ReturnNumber FROM QuickSaleReturns WHERE Id = e.SourceId)
                       WHEN 'Purchase' THEN (SELECT InvoiceNumber FROM Purchases WHERE Id = e.SourceId)
                       WHEN 'PurchasePayment' THEN (SELECT PaymentNumber FROM PurchasePayments WHERE Id = e.SourceId)
                       WHEN 'PurchaseReturn' THEN (SELECT ReturnNumber FROM PurchaseReturns WHERE Id = e.SourceId)
                       WHEN 'SupplierCreditReceipt' THEN (SELECT ReceiptNumber FROM SupplierCreditMovements WHERE Id = e.SourceId)
                       WHEN 'CashVoucher' THEN (SELECT VoucherNumber FROM CashVouchers WHERE Id = e.SourceId)
                       WHEN 'FinancialTransfer' THEN (SELECT TransferNumber FROM FinancialTransfers WHERE Id = e.SourceId)
                       WHEN 'ShiftHandover' THEN (SELECT VoucherNumber FROM ShiftHandovers WHERE Id = e.SourceId)
                       WHEN 'CashReconciliation' THEN (SELECT ReconciliationNumber FROM CashReconciliations WHERE Id = e.SourceId)
                       WHEN 'StockMovement' THEN (SELECT AdjustmentNumber FROM StockMovements WHERE Id = e.SourceId)
                       WHEN 'FinancialAccountOpening' THEN (SELECT Code FROM FinancialAccounts WHERE Id = e.SourceId)
                       ELSE e.EntryNumber
                   END AS RefNumber
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE a.Code = @Code
              AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
              {userFilter}
            ORDER BY e.JournalSeq, l.LineNo;
            """;
        cmd.Parameters.AddWithValue("@Code", code);
        period.Bind(cmd);
        if (!string.IsNullOrWhiteSpace(responsibleUserId))
            cmd.Parameters.AddWithValue("@UserId", responsibleUserId);

        var running = statement.OpeningMinor;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var debit = reader.GetInt64(3);
            var credit = reader.GetInt64(4);
            var amount = debit > 0 ? debit : credit;
            running += debit - credit;
            statement.Rows.Add(new CashStatementRow
            {
                EntryDateUtc = reader.GetString(0),
                BusinessDate = reader.GetString(1),
                JournalSeq = reader.GetInt64(2),
                Direction = debit > 0 ? "وارد" : "صادر",
                AmountMinor = amount,
                Reason = reader.GetString(5),
                PaymentMethod = reader.IsDBNull(6) ? PaymentMethods.Cash : reader.GetString(6),
                ResponsibleName = reader.GetString(7),
                SourceType = reader.GetString(8),
                SourceId = reader.GetString(9),
                ReferenceNumber = reader.FieldCount > 10 && !reader.IsDBNull(10) ? reader.GetString(10) : string.Empty,
                RunningBalanceMinor = running
            });
        }

        statement.ClosingMinor = running;
        return statement;
    }

    public List<VoucherCategory> ListCategories(string? kind = null)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.Id, c.Kind, c.NameAr, a.Code, c.IsSystem, c.IsActive
            FROM VoucherCategories c
            INNER JOIN Accounts a ON a.Id = c.AccountId
            WHERE c.IsActive = 1 AND (@Kind IS NULL OR c.Kind = @Kind)
            ORDER BY c.Kind, c.NameAr;
            """;
        cmd.Parameters.AddWithValue("@Kind", (object?)kind ?? DBNull.Value);
        var list = new List<VoucherCategory>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new VoucherCategory
            {
                Id = reader.GetString(0),
                Kind = reader.GetString(1),
                NameAr = reader.GetString(2),
                AccountCode = reader.GetString(3),
                IsSystem = reader.GetInt32(4) == 1,
                IsActive = reader.GetInt32(5) == 1
            });
        }

        return list;
    }

    public List<CashVoucher> ListVouchers(int limit = 80)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT v.Id, v.VoucherNumber, v.VoucherType, v.VoucherDateUtc, v.BusinessDate, v.AmountMinor,
                   v.PaymentMethod, v.CategoryId, c.NameAr, v.PartyName, v.Description, v.ResponsibleUserId,
                   COALESCE(u.FullName, ''), v.ClientRequestId, v.ReversesVoucherId, v.ReversalReason, v.JournalEntryId,
                   v.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code, COALESCE(u.Code, ''),
                   v.CurrencyCode, v.ForeignMinor, v.ExchangeRate
            FROM CashVouchers v
            INNER JOIN VoucherCategories c ON c.Id = v.CategoryId
            LEFT JOIN Users u ON u.Id = v.ResponsibleUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = v.FinancialAccountId
            ORDER BY v.VoucherDateUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);
        var list = new List<CashVoucher>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(MapVoucher(reader));
        return list;
    }

    public OpeningPreview PreviewOpening(long countedCashMinor)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var preview = BuildOpeningPreview(conn, tx, countedCashMinor);
        tx.Commit();
        return preview;
    }

    public OpeningPreview ConfirmOpening(OpeningConfirmRequest request)
    {
        if (request.CountedCashMinor < 0)
            throw new ArgumentException("المبلغ المعدود لا يمكن أن يكون سالباً.");
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException("أدخل معرف طلب الافتتاح.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.CashboxOpen);
            if (LedgerWriter.CashboxOpened(conn, tx))
                throw new InvalidOperationException(AlreadyOpenedMessage);

            var preview = BuildOpeningPreview(conn, tx, request.CountedCashMinor);
            if (preview.OpeningCashMinor < 0)
                throw new InvalidOperationException("النقد المعدود أقل من حركة الصندوق منذ القطع. لن يُعتمد رصيد افتتاحي سالب ولن يُختلق رصيد تاريخي.");
            var lines = PostingRules.Opening(
                preview.OpeningCashMinor,
                preview.OpeningReceivablesMinor,
                preview.OpeningInventoryMinor,
                preview.OpeningPayablesMinor);

            LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.Opening,
                SourceId = MainCashboxId,
                SourcePurpose = JournalPurposes.Opening,
                Description = "أرصدة افتتاحية للصندوق والحسابات",
                ResponsibleUserId = actor.Id,
                ClientRequestId = request.ClientRequestId.Trim(),
                IsOpeningBalance = true,
                Lines = lines
            });

            LedgerWriter.WriteSetting(conn, tx, AccountingSettingKeys.CashboxOpened, "true");
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CashboxOpened,
                $"نقد معدود {Money.FormatPlain(request.CountedCashMinor, LedgerWriter.CurrencySymbol(conn, tx))}");
            preview.AlreadyOpened = true;
            return preview;
        });
    }

    public CashVoucher PostVoucher(CashVoucherRequest request)
    {
        CashVoucherRules.ValidateCreate(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var operation = request.VoucherType == CashVoucherTypes.Receipt
                ? PharmacyOperation.CashReceiptWrite
                : PharmacyOperation.CashPaymentWrite;
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, operation);
            var existing = FindVoucherByClientRequest(conn, tx, request.ClientRequestId.Trim());
            if (existing is not null)
                return existing;

            var category = LoadCategory(conn, tx, request.VoucherType == CashVoucherTypes.Transfer ? "cat-xfer"
                : string.IsNullOrWhiteSpace(request.CategoryId) ? FindOrAddCategory(conn, tx, request.VoucherType, request.CategoryName)
                : request.CategoryId);
            if (request.VoucherType != CashVoucherTypes.Transfer && category.Kind != request.VoucherType)
                throw new ArgumentException("تصنيف السند لا يطابق نوعه.");

            var now = UtcClock.NowIso();
            var voucherId = Guid.NewGuid().ToString("D");
            var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(now).Year;
            var prefix = request.VoucherType switch
            {
                CashVoucherTypes.Payment => "PAY",
                CashVoucherTypes.Transfer => "TRF",
                _ => "RCV"
            };
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"{prefix}_{year}");
            var method = request.VoucherType == CashVoucherTypes.Transfer ? PaymentMethods.Cash : request.PaymentMethod.Trim();
            ResolvedPaymentAccount? resolved = null;
            var amountMinor = request.AmountMinor;
            decimal? rate = null;
            if (request.VoucherType == CashVoucherTypes.Transfer)
            {
                if (request.ForeignMinor is not null)
                    throw new ArgumentException(CashVoucherRules.ForeignAmountNotAllowedMessage);
            }
            else
            {
                resolved = FinancialAccountPaymentResolver.Resolve(
                    conn, tx, method, request.FinancialAccountId, request.AmountMinor,
                    outgoing: request.VoucherType == CashVoucherTypes.Payment, allowForeign: true);
                if (resolved.CurrencyCode is { } currency)
                {
                    var foreignMinor = request.ForeignMinor ?? throw new ArgumentException(CashVoucherRules.ForeignAmountRequiredMessage);
                    // Only the manager chooses a rate; everyone else uses the one the manager set.
                    if (actor.Role != UserRoles.Admin)
                        SaleRateStore.RequireMatch(conn, tx, currency, request.ExchangeRate);
                    rate = ExchangeRules.ValidateRate(request.ExchangeRate);
                    amountMinor = ExchangeRules.ToBase(foreignMinor, rate.Value);
                    ForeignLedger.RememberRate(conn, tx, currency, rate.Value);
                }
                else if (request.ForeignMinor is not null)
                {
                    throw new ArgumentException(CashVoucherRules.ForeignAmountNotAllowedMessage);
                }
            }

            List<JournalLineDraft> lines = request.VoucherType switch
            {
                CashVoucherTypes.Receipt => PostingRules.ReceiptVoucher(amountMinor, method, category.AccountCode, resolved!.AccountCode),
                CashVoucherTypes.Payment => PostingRules.PaymentVoucher(amountMinor, method, category.AccountCode, resolved!.AccountCode),
                _ => PostingRules.Transfer(amountMinor, request.CashToBank)
            };
            if (resolved?.CurrencyCode is not null)
                PostingRules.WithForeign(lines, resolved.AccountCode, request.ForeignMinor!.Value);

            var entryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.CashVoucher,
                SourceId = voucherId,
                Description = request.Description.Trim(),
                ResponsibleUserId = actor.Id,
                EntryDateUtc = now,
                ClientRequestId = "voucher:" + request.ClientRequestId.Trim(),
                Lines = lines
            });

            var voucher = new CashVoucher
            {
                Id = voucherId,
                VoucherNumber = $"{prefix}-{deviceCode}-{year}-{seq:D6}",
                VoucherType = request.VoucherType,
                VoucherDateUtc = now,
                BusinessDate = LedgerWriter.BusinessDate(now),
                AmountMinor = amountMinor,
                CurrencyCode = resolved?.CurrencyCode,
                ForeignMinor = resolved?.CurrencyCode is null ? null : request.ForeignMinor,
                ExchangeRate = rate,
                PaymentMethod = method,
                FinancialAccountId = resolved?.FinancialAccountId,
                LedgerAccountCode = resolved?.AccountCode,
                CategoryId = category.Id,
                CategoryNameAr = category.NameAr,
                PartyName = string.IsNullOrWhiteSpace(request.PartyName) ? null : request.PartyName.Trim(),
                Description = request.Description.Trim(),
                ResponsibleUserId = actor.Id,
                ResponsibleCode = actor.Code,
                ResponsibleFullName = actor.FullName,
                ClientRequestId = request.ClientRequestId.Trim(),
                JournalEntryId = entryId
            };
            InsertVoucher(conn, tx, voucher);

            var action = request.VoucherType switch
            {
                CashVoucherTypes.Payment => UserActivityActions.CashPaymentRecorded,
                CashVoucherTypes.Transfer => UserActivityActions.CashTransferRecorded,
                _ => UserActivityActions.CashReceiptRecorded
            };
            UserActivityRepository.Insert(conn, tx, actor.Id, action, voucher.VoucherNumber);
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashVoucher, voucher.Id, SyncOperations.Append, voucher);
            FinancialAccountLabelLookup.Apply(conn, tx, voucher);
            return voucher;
        });
    }

    public CashVoucher ReverseVoucher(CashVoucherReverseRequest request)
    {
        CashVoucherRules.ValidateReverse(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.CashVoucherReverse);
            var existing = FindVoucherByClientRequest(conn, tx, request.ClientRequestId.Trim());
            if (existing is not null)
                return existing;

            var original = LoadVoucher(conn, tx, request.VoucherId.Trim())
                ?? throw new InvalidOperationException("السند غير موجود.");
            if (!string.IsNullOrWhiteSpace(original.ReversesVoucherId))
                throw new InvalidOperationException(ReverseOfReverseMessage);
            if (HasReversal(conn, tx, original.Id))
                throw new InvalidOperationException(AlreadyReversedMessage);

            var originalEntry = original.JournalEntryId
                ?? LedgerWriter.FindEntryId(conn, tx, JournalSourceTypes.CashVoucher, original.Id, JournalPurposes.Post)
                ?? throw new InvalidOperationException("قيد السند غير موجود.");

            var now = UtcClock.NowIso();
            var voucherId = Guid.NewGuid().ToString("D");
            var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(now).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"REV_{year}");

            var entryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.CashVoucher,
                SourceId = voucherId,
                SourcePurpose = JournalPurposes.Reverse,
                Description = "عكس " + original.VoucherNumber + ": " + request.Reason.Trim(),
                ResponsibleUserId = actor.Id,
                EntryDateUtc = now,
                ReversesEntryId = originalEntry,
                ClientRequestId = "voucher:" + request.ClientRequestId.Trim(),
                Lines = PostingRules.Reverse(LedgerWriter.LoadLines(conn, tx, originalEntry))
            });

            var reversal = new CashVoucher
            {
                Id = voucherId,
                VoucherNumber = $"REV-{deviceCode}-{year}-{seq:D6}",
                VoucherType = original.VoucherType,
                VoucherDateUtc = now,
                BusinessDate = LedgerWriter.BusinessDate(now),
                AmountMinor = original.AmountMinor,
                CurrencyCode = original.CurrencyCode,
                ForeignMinor = original.ForeignMinor,
                ExchangeRate = original.ExchangeRate,
                PaymentMethod = original.PaymentMethod,
                FinancialAccountId = original.FinancialAccountId,
                CategoryId = original.CategoryId,
                CategoryNameAr = original.CategoryNameAr,
                PartyName = original.PartyName,
                Description = "عكس " + original.VoucherNumber,
                ResponsibleUserId = actor.Id,
                ResponsibleCode = actor.Code,
                ResponsibleFullName = actor.FullName,
                ClientRequestId = request.ClientRequestId.Trim(),
                ReversesVoucherId = original.Id,
                ReversalReason = request.Reason.Trim(),
                JournalEntryId = entryId
            };
            InsertVoucher(conn, tx, reversal);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CashVoucherReversed,
                $"{original.VoucherNumber}: {request.Reason.Trim()}");
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashVoucher, reversal.Id, SyncOperations.Append, reversal);
            FinancialAccountLabelLookup.Apply(conn, tx, reversal);
            return reversal;
        });
    }

    public CashReconciliationRecord RecordCount(CashCountRequest request)
    {
        CashReconciliationRules.ValidateCount(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.CashCountWrite);
            var existing = FindReconciliationByClientRequest(conn, tx, request.ClientRequestId.Trim());
            if (existing is not null)
                return existing;
            CashierCustody.RequireUsableBy(conn, tx, request.FinancialAccountId, shiftRefund: false);
            var foreign = string.IsNullOrWhiteSpace(request.FinancialAccountId)
                || request.FinancialAccountId == FinancialAccountPaymentRules.SharedCashboxAccountId
                    ? null
                    : LoadForeignCashAccount(conn, tx, request.FinancialAccountId.Trim());
            if (foreign is null && !LedgerWriter.CashboxOpened(conn, tx))
                throw new InvalidOperationException(NotOpenedMessage);
            if (foreign is not null && request.IsDayClose)
                throw new ArgumentException("إقفال اليوم يكون على الصندوق الرئيسي.");

            var now = UtcClock.NowIso();
            var businessDate = LedgerWriter.BusinessDate(now);
            if (request.IsDayClose && DayCloseExists(conn, tx, businessDate))
                throw new InvalidOperationException(DayCloseExistsMessage);

            var through = LedgerWriter.MaxJournalSeq(conn, tx);
            var expected = foreign is null
                ? LedgerWriter.CashBalanceThrough(conn, tx, through)
                : ForeignLedger.Balance(conn, tx, foreign.AccountCode, through).Foreign;
            var reconciliationNumber = EntityCodeAllocator.NextCashReconciliation(conn, tx);
            var record = new CashReconciliationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                ReconciliationNumber = reconciliationNumber,
                BusinessDate = businessDate,
                CountedAtUtc = now,
                CountedByUserId = actor.Id,
                ThroughJournalSeq = through,
                ExpectedMinor = expected,
                CountedMinor = request.CountedMinor,
                DifferenceMinor = CashReconciliationRules.Difference(request.CountedMinor, expected),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                IsDayClose = request.IsDayClose,
                FinancialAccountId = foreign?.Id,
                CurrencyCode = foreign?.CurrencyCode
            };

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO CashReconciliations (
                    Id, ReconciliationNumber, CashboxId, BusinessDate, CountedAtUtc, CountedByUserId, ThroughJournalSeq,
                    ExpectedMinor, CountedMinor, DifferenceMinor, DenominationsJson, Notes,
                    IsDayClose, ClientRequestId, CreatedAtUtc, FinancialAccountId)
                VALUES (
                    @Id, @ReconciliationNumber, @Cashbox, @Date, @Now, @UserId, @Seq,
                    @Expected, @Counted, @Diff, @Denom, @Notes,
                    @Close, @Client, @Now, @FinancialAccountId);
                """;
            ins.Parameters.AddWithValue("@Id", record.Id);
            ins.Parameters.AddWithValue("@ReconciliationNumber", record.ReconciliationNumber);
            ins.Parameters.AddWithValue("@FinancialAccountId", (object?)record.FinancialAccountId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Cashbox", MainCashboxId);
            ins.Parameters.AddWithValue("@Date", record.BusinessDate);
            ins.Parameters.AddWithValue("@Now", now);
            ins.Parameters.AddWithValue("@UserId", actor.Id);
            ins.Parameters.AddWithValue("@Seq", record.ThroughJournalSeq);
            ins.Parameters.AddWithValue("@Expected", record.ExpectedMinor);
            ins.Parameters.AddWithValue("@Counted", record.CountedMinor);
            ins.Parameters.AddWithValue("@Diff", record.DifferenceMinor);
            ins.Parameters.AddWithValue("@Denom", (object?)request.DenominationsJson ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Notes", (object?)record.Notes ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Close", record.IsDayClose ? 1 : 0);
            ins.Parameters.AddWithValue("@Client", request.ClientRequestId.Trim());
            ins.ExecuteNonQuery();

            var currency = foreign?.CurrencyCode ?? LedgerWriter.CurrencySymbol(conn, tx);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CashCountRecorded,
                $"{record.ReconciliationNumber}: متوقع {Money.FormatPlain(expected, currency)} معدود {Money.FormatPlain(request.CountedMinor, currency)}");
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashReconciliation, record.Id, SyncOperations.Append, record);
            return record;
        });
    }

    public CashReconciliationRecord Approve(string reconciliationId, string actingUserId)
    {
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashReconciliationApprove);
            var record = LoadReconciliation(conn, tx, reconciliationId)
                ?? throw new InvalidOperationException("التسوية غير موجودة.");
            if (!string.IsNullOrWhiteSpace(record.ApprovedAtUtc))
                throw new InvalidOperationException(AlreadyApprovedMessage);

            var recLabel = string.IsNullOrWhiteSpace(record.ReconciliationNumber) ? record.BusinessDate : record.ReconciliationNumber;
            string? adjustmentId = null;
            if (record.DifferenceMinor != 0)
            {
                var baseDesc = record.DifferenceMinor < 0 ? "عجز الصندوق" : "زيادة الصندوق";
                adjustmentId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
                {
                    SourceType = JournalSourceTypes.CashReconciliation,
                    SourceId = record.Id,
                    Description = $"{baseDesc} ({recLabel})",
                    ResponsibleUserId = actor.Id,
                    Lines = record.FinancialAccountId is null
                        ? PostingRules.Reconciliation(record.DifferenceMinor)
                        : ForeignDifferenceLines(conn, tx, record)
                });
            }

            var now = UtcClock.NowIso();
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE CashReconciliations
                    SET ApprovedByUserId = @UserId, ApprovedAtUtc = @Now, AdjustmentEntryId = @Entry
                    WHERE Id = @Id AND ApprovedAtUtc IS NULL;
                    """;
                upd.Parameters.AddWithValue("@UserId", actor.Id);
                upd.Parameters.AddWithValue("@Now", now);
                upd.Parameters.AddWithValue("@Entry", (object?)adjustmentId ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Id", record.Id);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(AlreadyApprovedMessage);
            }

            if (record.IsDayClose)
            {
                LedgerWriter.WriteSetting(conn, tx, AccountingSettingKeys.ClosedThroughBusinessDate, record.BusinessDate);
                UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.DayClosed, record.BusinessDate);
            }

            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CashReconciliationApproved, recLabel);
            record.ApprovedByUserId = actor.Id;
            record.ApprovedAtUtc = now;
            record.AdjustmentEntryId = adjustmentId;
            return record;
        });
    }

    private static FinancialAccount LoadForeignCashAccount(SqliteConnection conn, SqliteTransaction? tx, string id)
    {
        var account = FinancialAccountRepository.Load(conn, tx, id)
            ?? throw new ArgumentException(FinancialAccountRules.NotFoundMessage);
        return account is { IsForeign: true, IsActive: true, Kind: FinancialAccountKinds.Cash }
            ? account
            : throw new ArgumentException("هذه العملية متاحة للصندوق الرئيسي والصناديق النشطة بعملة أجنبية.");
    }

    /// <summary>A shortage leaves at the average cost; a surplus enters at that cost, or at the last rate when the box is empty.</summary>
    private static List<JournalLineDraft> ForeignDifferenceLines(SqliteConnection conn, SqliteTransaction tx, CashReconciliationRecord record)
    {
        var account = LoadForeignCashAccount(conn, tx, record.FinancialAccountId!);
        var amount = Math.Abs(record.DifferenceMinor);
        long value;
        if (record.DifferenceMinor < 0)
            value = ForeignLedger.CarryingValue(conn, tx, account.AccountCode, amount);
        else if (account is { ForeignBalanceMinor: > 0, BalanceMinor: > 0 })
            value = Math.Max(1, (long)Math.Round((decimal)account.BalanceMinor * amount / account.ForeignBalanceMinor, MidpointRounding.AwayFromZero));
        else if (ForeignLedger.LoadRates(conn, tx).TryGetValue(account.CurrencyCode!, out var rate))
            value = ExchangeRules.ToBase(amount, rate);
        else
            throw new InvalidOperationException("لا يوجد سعر صرف سابق لهذه العملة لتقييم الزيادة. سجّل تحويلاً إلى الصندوق أولاً.");
        return PostingRules.ForeignReconciliation(account.AccountCode, record.DifferenceMinor, value);
    }

    public List<CashReconciliationRecord> ListReconciliations(int limit = 40)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, BusinessDate, CountedAtUtc, CountedByUserId, ThroughJournalSeq,
                   ExpectedMinor, CountedMinor, DifferenceMinor, Notes, IsDayClose,
                   ApprovedByUserId, ApprovedAtUtc, AdjustmentEntryId, ReconciliationNumber, FinancialAccountId,
                   (SELECT f.CurrencyCode FROM FinancialAccounts f WHERE f.Id = FinancialAccountId)
            FROM CashReconciliations
            ORDER BY CountedAtUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);
        var list = new List<CashReconciliationRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(MapReconciliation(reader));
        return list;
    }

    private static OpeningPreview BuildOpeningPreview(SqliteConnection conn, SqliteTransaction tx, long countedCashMinor)
    {
        var ledgerCash = LedgerWriter.AccountBalance(conn, tx, AccountCodes.Cash);
        var ledgerReceivables = LedgerWriter.AccountBalance(conn, tx, AccountCodes.Receivables);
        var ledgerPayables = -LedgerWriter.AccountBalance(conn, tx, AccountCodes.Payables);
        var ledgerInventory = LedgerWriter.AccountBalance(conn, tx, AccountCodes.Inventory);
        var preview = new OpeningPreview
        {
            CutoverUtc = LedgerWriter.ReadSetting(conn, tx, AccountingSettingKeys.CutoverUtc) ?? "",
            CountedCashMinor = countedCashMinor,
            LedgerCashSinceCutoverMinor = ledgerCash,
            OpeningCashMinor = countedCashMinor - ledgerCash,
            LedgerReceivablesMinor = ledgerReceivables,
            LedgerPayablesMinor = ledgerPayables,
            LedgerInventoryMinor = ledgerInventory,
            InventoryMinor = Scalar(conn, tx, "SELECT COALESCE(SUM(QuantityRemaining * UnitCostMinor), 0) FROM MedicineBatches WHERE QuantityRemaining > 0;"),
            ReceivablesDerivedMinor = Scalar(conn, tx, "SELECT " + ReceivablesSql.Derived + ";"),
            ReceivablesCachedMinor = Scalar(conn, tx, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Customers WHERE DeletedAtUtc IS NULL;"),
            PayablesDerivedMinor = Scalar(conn, tx, """
                SELECT (SELECT COALESCE(SUM(AmountMinor - PaidAmountMinor), 0) FROM SupplierOpeningBalances)
                    + COALESCE(SUM(
                    CASE WHEN p.TotalCostMinor - p.PaidAmountMinor - COALESCE((
                        SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0) > 0
                    THEN p.TotalCostMinor - p.PaidAmountMinor - COALESCE((
                        SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0)
                    ELSE 0 END), 0)
                FROM Purchases p;
                """),
            PayablesCachedMinor = Scalar(conn, tx, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Suppliers WHERE DeletedAtUtc IS NULL;"),
            AlreadyOpened = LedgerWriter.CashboxOpened(conn, tx)
        };

        preview.OpeningReceivablesMinor = preview.ReceivablesDerivedMinor - preview.LedgerReceivablesMinor;
        preview.OpeningPayablesMinor = preview.PayablesDerivedMinor - preview.LedgerPayablesMinor;
        preview.OpeningInventoryMinor = preview.InventoryMinor - preview.LedgerInventoryMinor;
        preview.EquityPlugMinor = preview.OpeningCashMinor + preview.OpeningReceivablesMinor + preview.OpeningInventoryMinor - preview.OpeningPayablesMinor;
        var currency = LedgerWriter.CurrencySymbol(conn, tx);
        if (preview.ReceivablesDerivedMinor != preview.ReceivablesCachedMinor)
            preview.Discrepancies.Add($"ذمم العملاء المشتقة {Money.FormatPlain(preview.ReceivablesDerivedMinor, currency)} تختلف عن الرصيد المخزّن {Money.FormatPlain(preview.ReceivablesCachedMinor, currency)}.");
        if (preview.PayablesDerivedMinor != preview.PayablesCachedMinor)
            preview.Discrepancies.Add($"ذمم الموردين المشتقة {Money.FormatPlain(preview.PayablesDerivedMinor, currency)} تختلف عن الرصيد المخزّن {Money.FormatPlain(preview.PayablesCachedMinor, currency)}.");
        if (preview.OpeningCashMinor < 0)
            preview.Discrepancies.Add("النقد المعدود أقل من حركة الصندوق منذ القطع. لن يُختلق رصيد تاريخي.");
        preview.Discrepancies.Add("الأرصدة الافتتاحية تُحسب من المستندات الحالية ولا تُعاد بناء قيود تاريخية.");
        return preview;
    }

    private static long Scalar(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>The category with this name, or a new one posted to other income or other expenses.</summary>
    private static string FindOrAddCategory(SqliteConnection conn, SqliteTransaction tx, string kind, string? typedName)
    {
        var name = CashVoucherRules.CleanCategoryName(typedName);
        if (name.Length > CashVoucherRules.MaxCategoryLength)
            throw new ArgumentException(CashVoucherRules.CategoryTooLongMessage);
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT Id FROM VoucherCategories WHERE Kind = @Kind AND NameAr = @Name COLLATE NOCASE ORDER BY IsActive DESC, IsSystem DESC LIMIT 1;";
            find.Parameters.AddWithValue("@Kind", kind);
            find.Parameters.AddWithValue("@Name", name);
            if (find.ExecuteScalar() is string existing)
                return existing;
        }

        var id = "cat-" + Guid.NewGuid().ToString("N");
        using var add = conn.CreateCommand();
        add.Transaction = tx;
        add.CommandText = """
            INSERT INTO VoucherCategories (Id, Kind, NameAr, AccountId, IsSystem, IsActive)
            SELECT @Id, @Kind, @Name, a.Id, 0, 1 FROM Accounts a WHERE a.Code = @Code;
            """;
        add.Parameters.AddWithValue("@Id", id);
        add.Parameters.AddWithValue("@Kind", kind);
        add.Parameters.AddWithValue("@Name", name);
        add.Parameters.AddWithValue("@Code", kind == CashVoucherTypes.Receipt ? AccountCodes.OtherIncome : AccountCodes.OtherExpense);
        add.ExecuteNonQuery();
        return id;
    }

    private static VoucherCategory LoadCategory(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT c.Id, c.Kind, c.NameAr, a.Code, c.IsSystem, c.IsActive
            FROM VoucherCategories c
            INNER JOIN Accounts a ON a.Id = c.AccountId
            WHERE c.Id = @Id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new ArgumentException("تصنيف السند غير موجود.");
        return new VoucherCategory
        {
            Id = reader.GetString(0),
            Kind = reader.GetString(1),
            NameAr = reader.GetString(2),
            AccountCode = reader.GetString(3),
            IsSystem = reader.GetInt32(4) == 1,
            IsActive = reader.GetInt32(5) == 1
        };
    }

    private static void InsertVoucher(SqliteConnection conn, SqliteTransaction tx, CashVoucher voucher)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO CashVouchers (
                Id, VoucherNumber, VoucherType, VoucherDateUtc, BusinessDate, AmountMinor, PaymentMethod,
                CategoryId, PartyName, Description, ResponsibleUserId, ClientRequestId,
                ReversesVoucherId, ReversalReason, JournalEntryId, CreatedAtUtc, FinancialAccountId,
                CurrencyCode, ForeignMinor, ExchangeRate)
            VALUES (
                @Id, @Number, @Type, @Date, @Business, @Amount, @Method,
                @Category, @Party, @Description, @UserId, @Client,
                @Reverses, @Reason, @Entry, @Date, @FinancialAccountId,
                @Currency, @Foreign, @Rate);
            """;
        cmd.Parameters.AddWithValue("@Id", voucher.Id);
        cmd.Parameters.AddWithValue("@Number", voucher.VoucherNumber);
        cmd.Parameters.AddWithValue("@Type", voucher.VoucherType);
        cmd.Parameters.AddWithValue("@Date", voucher.VoucherDateUtc);
        cmd.Parameters.AddWithValue("@Business", voucher.BusinessDate);
        cmd.Parameters.AddWithValue("@Amount", voucher.AmountMinor);
        cmd.Parameters.AddWithValue("@Method", voucher.PaymentMethod);
        cmd.Parameters.AddWithValue("@Category", voucher.CategoryId);
        cmd.Parameters.AddWithValue("@Party", (object?)voucher.PartyName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Description", voucher.Description);
        cmd.Parameters.AddWithValue("@UserId", voucher.ResponsibleUserId);
        cmd.Parameters.AddWithValue("@Client", (object?)voucher.ClientRequestId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Reverses", (object?)voucher.ReversesVoucherId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Reason", (object?)voucher.ReversalReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Entry", (object?)voucher.JournalEntryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@FinancialAccountId", (object?)voucher.FinancialAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Currency", (object?)voucher.CurrencyCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Foreign", (object?)voucher.ForeignMinor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Rate", voucher.ExchangeRate is { } rate ? ExchangeRules.RateText(rate) : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static CashVoucher? FindVoucherByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM CashVouchers WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        var id = cmd.ExecuteScalar()?.ToString();
        return id is null ? null : LoadVoucher(conn, tx, id);
    }

    private static CashVoucher? LoadVoucher(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT v.Id, v.VoucherNumber, v.VoucherType, v.VoucherDateUtc, v.BusinessDate, v.AmountMinor,
                   v.PaymentMethod, v.CategoryId, c.NameAr, v.PartyName, v.Description, v.ResponsibleUserId,
                   COALESCE(u.FullName, ''), v.ClientRequestId, v.ReversesVoucherId, v.ReversalReason, v.JournalEntryId,
                   v.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code, COALESCE(u.Code, ''),
                   v.CurrencyCode, v.ForeignMinor, v.ExchangeRate
            FROM CashVouchers v
            INNER JOIN VoucherCategories c ON c.Id = v.CategoryId
            LEFT JOIN Users u ON u.Id = v.ResponsibleUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = v.FinancialAccountId
            WHERE v.Id = @Id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapVoucher(reader) : null;
    }

    private static bool HasReversal(SqliteConnection conn, SqliteTransaction tx, string voucherId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM CashVouchers WHERE ReversesVoucherId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", voucherId);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool DayCloseExists(SqliteConnection conn, SqliteTransaction tx, string businessDate)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM CashReconciliations WHERE CashboxId = @Box AND BusinessDate = @Date AND IsDayClose = 1 LIMIT 1;";
        cmd.Parameters.AddWithValue("@Box", MainCashboxId);
        cmd.Parameters.AddWithValue("@Date", businessDate);
        return cmd.ExecuteScalar() is not null;
    }

    private static CashReconciliationRecord? FindReconciliationByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM CashReconciliations WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        var id = cmd.ExecuteScalar()?.ToString();
        return id is null ? null : LoadReconciliation(conn, tx, id);
    }

    private static CashReconciliationRecord? LoadReconciliation(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, BusinessDate, CountedAtUtc, CountedByUserId, ThroughJournalSeq,
                   ExpectedMinor, CountedMinor, DifferenceMinor, Notes, IsDayClose,
                   ApprovedByUserId, ApprovedAtUtc, AdjustmentEntryId, ReconciliationNumber, FinancialAccountId,
                   (SELECT f.CurrencyCode FROM FinancialAccounts f WHERE f.Id = FinancialAccountId)
            FROM CashReconciliations WHERE Id = @Id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapReconciliation(reader) : null;
    }

    private static CashVoucher MapVoucher(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        VoucherNumber = reader.GetString(1),
        VoucherType = reader.GetString(2),
        VoucherDateUtc = reader.GetString(3),
        BusinessDate = reader.GetString(4),
        AmountMinor = reader.GetInt64(5),
        PaymentMethod = reader.GetString(6),
        CategoryId = reader.GetString(7),
        CategoryNameAr = reader.GetString(8),
        PartyName = reader.IsDBNull(9) ? null : reader.GetString(9),
        Description = reader.GetString(10),
        ResponsibleUserId = reader.GetString(11),
        ResponsibleFullName = reader.GetString(12),
        ClientRequestId = reader.IsDBNull(13) ? null : reader.GetString(13),
        ReversesVoucherId = reader.IsDBNull(14) ? null : reader.GetString(14),
        ReversalReason = reader.IsDBNull(15) ? null : reader.GetString(15),
        JournalEntryId = reader.IsDBNull(16) ? null : reader.GetString(16),
        FinancialAccountId = reader.FieldCount > 17 && !reader.IsDBNull(17) ? reader.GetString(17) : null,
        FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(reader, 18),
        FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(reader, 19),
        FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(reader, 20),
        ResponsibleCode = reader.FieldCount > 21 && !reader.IsDBNull(21) ? reader.GetString(21) : null,
        CurrencyCode = reader.IsDBNull(22) ? null : reader.GetString(22),
        ForeignMinor = reader.IsDBNull(23) ? null : reader.GetInt64(23),
        ExchangeRate = reader.IsDBNull(24) ? null : ExchangeRules.ParseRate(reader.GetString(24))
    };

    private static CashReconciliationRecord MapReconciliation(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        BusinessDate = reader.GetString(1),
        CountedAtUtc = reader.GetString(2),
        CountedByUserId = reader.GetString(3),
        ThroughJournalSeq = reader.GetInt64(4),
        ExpectedMinor = reader.GetInt64(5),
        CountedMinor = reader.GetInt64(6),
        DifferenceMinor = reader.GetInt64(7),
        Notes = reader.IsDBNull(8) ? null : reader.GetString(8),
        IsDayClose = reader.GetInt32(9) == 1,
        ApprovedByUserId = reader.IsDBNull(10) ? null : reader.GetString(10),
        ApprovedAtUtc = reader.IsDBNull(11) ? null : reader.GetString(11),
        AdjustmentEntryId = reader.IsDBNull(12) ? null : reader.GetString(12),
        ReconciliationNumber = reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : string.Empty,
        FinancialAccountId = reader.IsDBNull(14) ? null : reader.GetString(14),
        CurrencyCode = reader.IsDBNull(15) ? null : reader.GetString(15)
    };
}
