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
/// Financial accounts over the existing ledger. Balances are summed from the journal
/// (same formula as <c>LedgerWriter.AccountBalance</c>) — there is no second ledger.
/// </summary>
public sealed class FinancialAccountRepository
{
    public const string CodeSequenceName = "FinancialAccountCode";

    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public FinancialAccountRepository(SqliteConnectionFactory factory)
        : this(factory, new SqliteUnitOfWork(factory))
    {
    }

    public FinancialAccountRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public List<FinancialAccount> List(bool includeInactive = true)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = SelectSql + """
            WHERE (@All = 1 OR f.IsActive = 1)
            GROUP BY f.Id
            ORDER BY f.IsActive DESC, f.SortOrder, a.Code;
            """;
        cmd.Parameters.AddWithValue("@All", includeInactive ? 1 : 0);
        var list = new List<FinancialAccount>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(Map(reader));
        return list;
    }

    /// <summary>Which cash accounts this user may pick: own boxes for a cashier on shifts, otherwise none of the cashier boxes.</summary>
    internal (bool OnShifts, Dictionary<string, (string? UserId, bool Open, long Available)> Boxes) CashierAccess(string userId)
    {
        using var conn = _factory.OpenConnection();
        return (CashierCustody.IsOnShifts(conn, null, userId),
            CashierCustody.LoadBoxes(conn, null).ToDictionary(b => b.FinancialAccountId,
                b => (b.UserId, b.ShiftId is not null, CashierCustody.Available(conn, null, b.Id)), StringComparer.Ordinal));
    }

    public decimal? LastRate(string currency)
    {
        using var conn = _factory.OpenConnection();
        return ForeignLedger.LoadRates(conn, null).TryGetValue(CurrencyCatalog.Clean(currency), out var rate) ? rate : null;
    }

    /// <summary>Rates set by the manager for the point of sale, by currency symbol.</summary>
    public IReadOnlyDictionary<string, decimal> SaleRates()
    {
        using var conn = _factory.OpenConnection();
        return SaleRateStore.Load(conn, null);
    }

    /// <summary>Replaces the given rates; zero removes one, which stops the point of sale from taking that currency.</summary>
    public void SetSaleRates(IReadOnlyDictionary<string, decimal> rates, string actingUserId) =>
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.FinancialAccountsManage);
            var baseSymbol = LedgerWriter.CurrencySymbol(conn, tx);
            var saved = SaleRateStore.Load(conn, tx);
            var changes = new ActivityChanges();
            foreach (var (symbol, value) in rates)
            {
                if (ExchangeRules.ForeignOrNull(symbol, baseSymbol) is not { } currency)
                    continue;
                var before = saved.TryGetValue(currency, out var old) ? ExchangeRules.RateText(old) : "غير محدد";
                if (value == 0)
                    saved.Remove(currency);
                else
                    saved[currency] = ExchangeRules.ValidateRate(value);
                changes.Text("سعر صرف " + currency, before, value == 0 ? "غير محدد" : ExchangeRules.RateText(saved[currency]));
            }
            var text = changes.ToString();
            if (text.Length == 0)
                return true;
            SaleRateStore.Save(conn, tx, saved, UtcClock.NowIso());
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.SettingsUpdated, text);
            return true;
        });

    public FinancialAccount? GetById(string id)
    {
        using var conn = _factory.OpenConnection();
        return Load(conn, null, id);
    }

    public FinancialAccount Create(FinancialAccountCreateRequest request)
    {
        FinancialAccountRules.NormalizeAndValidate(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsManage);
            return CreateInTx(conn, tx, request, actor);
        });
    }

    /// <summary>For a caller that already checked its own permission and holds the write transaction.</summary>
    internal static FinancialAccount CreateInTx(SqliteConnection conn, SqliteTransaction tx, FinancialAccountCreateRequest request, User actor)
    {
            var existingId = FindIdByClientRequest(conn, tx, request.ClientRequestId);
            if (existingId is not null)
                return Load(conn, tx, existingId)!;

            var baseSymbol = LedgerWriter.CurrencySymbol(conn, tx);
            var currency = ExchangeRules.ForeignOrNull(request.CurrencyCode, baseSymbol);
            var openingBase = currency is null || request.OpeningBalanceMinor == 0
                ? request.OpeningBalanceMinor
                : ExchangeRules.ToBase(request.OpeningBalanceMinor, request.ExchangeRate);

            if (ActiveNameExists(conn, tx, request.NameAr, null))
                throw new InvalidOperationException(FinancialAccountRules.DuplicateNameMessage);

            var (_, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var code = AllocateCode(conn, tx, request.Kind, deviceId);
            var humanCode = EntityCodeAllocator.NextFinancialAccount(conn, tx, isSystem: false);
            var now = UtcClock.NowIso();
            var accountId = "acct-" + Guid.NewGuid().ToString("D");
            var financialId = "fin-" + Guid.NewGuid().ToString("D");

            using (var acct = conn.CreateCommand())
            {
                acct.Transaction = tx;
                acct.CommandText = """
                    INSERT INTO Accounts (
                        Id, Code, NameAr, Type, NormalSide, ParentId, IsSystem, IsPostable, IsActive, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Code, @Name, @Type, @Side, NULL, 0, 1, 1, @Now, @Now);
                    """;
                acct.Parameters.AddWithValue("@Id", accountId);
                acct.Parameters.AddWithValue("@Code", code);
                acct.Parameters.AddWithValue("@Name", request.NameAr);
                acct.Parameters.AddWithValue("@Type", AccountTypes.Asset);
                acct.Parameters.AddWithValue("@Side", AccountSides.Debit);
                acct.Parameters.AddWithValue("@Now", now);
                acct.ExecuteNonQuery();
            }

            using (var fin = conn.CreateCommand())
            {
                fin.Transaction = tx;
                fin.CommandText = """
                    INSERT INTO FinancialAccounts (
                        Id, Code, AccountId, Kind, NameAr, BankName, AccountNumber, Notes, DefaultPaymentMethod,
                        AllowNegativeBalance, IsSystem, IsActive, SortOrder, ClientRequestId, RowVersion,
                        CreatedByUserId, UpdatedByUserId, CreatedAtUtc, UpdatedAtUtc, CurrencyCode)
                    VALUES (
                        @Id, @HumanCode, @AccountId, @Kind, @Name, @Bank, @Number, @Notes, NULL,
                        @AllowNegative, 0, 1, 100, @ClientRequestId, 1,
                        @UserId, @UserId, @Now, @Now, @Currency);
                    """;
                fin.Parameters.AddWithValue("@Currency", (object?)currency ?? DBNull.Value);
                fin.Parameters.AddWithValue("@Id", financialId);
                fin.Parameters.AddWithValue("@HumanCode", humanCode);
                fin.Parameters.AddWithValue("@AccountId", accountId);
                fin.Parameters.AddWithValue("@Kind", request.Kind);
                fin.Parameters.AddWithValue("@Name", request.NameAr);
                fin.Parameters.AddWithValue("@Bank", (object?)request.BankName ?? DBNull.Value);
                fin.Parameters.AddWithValue("@Number", (object?)request.AccountNumber ?? DBNull.Value);
                fin.Parameters.AddWithValue("@Notes", (object?)request.Notes ?? DBNull.Value);
                fin.Parameters.AddWithValue("@AllowNegative", request.AllowNegativeBalance ? 1 : 0);
                fin.Parameters.AddWithValue("@ClientRequestId", request.ClientRequestId);
                fin.Parameters.AddWithValue("@UserId", actor.Id);
                fin.Parameters.AddWithValue("@Now", now);
                fin.ExecuteNonQuery();
            }

            // Queued before the opening entry so the receiver knows the account before any line references it.
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.FinancialAccount, financialId, SyncOperations.Upsert, new
            {
                Id = financialId,
                Code = humanCode,
                AccountId = accountId,
                AccountCode = code,
                request.NameAr,
                request.Kind,
                request.BankName,
                request.AccountNumber,
                request.Notes,
                AllowNegativeBalance = request.AllowNegativeBalance,
                OpeningBalanceMinor = openingBase,
                CurrencyCode = currency,
                ForeignOpeningMinor = currency is null ? (long?)null : request.OpeningBalanceMinor,
                IsActive = true,
                RowVersion = 1L,
                request.ClientRequestId
            });

            if (request.OpeningBalanceMinor != 0)
            {
                var entryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
                {
                    SourceType = JournalSourceTypes.FinancialAccountOpening,
                    SourceId = financialId,
                    SourcePurpose = JournalPurposes.Opening,
                    Description = "رصيد افتتاحي للحساب المالي: " + request.NameAr,
                    ResponsibleUserId = actor.Id,
                    EntryDateUtc = now,
                    ClientRequestId = "fin-open:" + request.ClientRequestId,
                    IsOpeningBalance = true,
                    Lines = currency is null
                        ? PostingRules.FinancialAccountOpening(code, openingBase)
                        : PostingRules.WithForeign(PostingRules.FinancialAccountOpening(code, openingBase), code, request.OpeningBalanceMinor)
                }) ?? throw new InvalidOperationException(FinancialAccountRules.OpeningNotPostedMessage);

                using var link = conn.CreateCommand();
                link.Transaction = tx;
                link.CommandText = "UPDATE FinancialAccounts SET OpeningJournalEntryId = @Entry WHERE Id = @Id;";
                link.Parameters.AddWithValue("@Entry", entryId);
                link.Parameters.AddWithValue("@Id", financialId);
                link.ExecuteNonQuery();
            }

            if (currency is not null && request.OpeningBalanceMinor > 0)
                ForeignLedger.RememberRate(conn, tx, currency, request.ExchangeRate);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialAccountCreated,
                $"{request.NameAr} ({humanCode} / {code}) رصيد افتتاحي {Money.FormatPlain(request.OpeningBalanceMinor, currency ?? baseSymbol)}");
            return Load(conn, tx, financialId)!;
    }

    public FinancialAccount Update(FinancialAccountUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsManage);
            var current = Load(conn, tx, request.Id) ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
            if (current.RowVersion != request.ExpectedRowVersion)
                throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);

            FinancialAccountRules.NormalizeAndValidate(request, current.Kind);
            if (current.IsActive && ActiveNameExists(conn, tx, request.NameAr, current.Id))
                throw new InvalidOperationException(FinancialAccountRules.DuplicateNameMessage);

            var now = UtcClock.NowIso();
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE FinancialAccounts
                    SET NameAr = @Name, BankName = @Bank, AccountNumber = @Number, Notes = @Notes,
                        RowVersion = RowVersion + 1, UpdatedByUserId = @UserId, UpdatedAtUtc = @Now
                    WHERE Id = @Id AND RowVersion = @Expected;
                    """;
                upd.Parameters.AddWithValue("@Name", request.NameAr);
                upd.Parameters.AddWithValue("@Bank", (object?)request.BankName ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Number", (object?)request.AccountNumber ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Notes", (object?)request.Notes ?? DBNull.Value);
                upd.Parameters.AddWithValue("@UserId", actor.Id);
                upd.Parameters.AddWithValue("@Now", now);
                upd.Parameters.AddWithValue("@Id", current.Id);
                upd.Parameters.AddWithValue("@Expected", request.ExpectedRowVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);
            }

            if (!current.IsSystem)
            {
                using var acct = conn.CreateCommand();
                acct.Transaction = tx;
                acct.CommandText = "UPDATE Accounts SET NameAr = @Name, UpdatedAtUtc = @Now WHERE Id = @Id AND IsSystem = 0;";
                acct.Parameters.AddWithValue("@Name", request.NameAr);
                acct.Parameters.AddWithValue("@Now", now);
                acct.Parameters.AddWithValue("@Id", current.AccountId);
                acct.ExecuteNonQuery();
            }

            var updated = Load(conn, tx, current.Id)!;
            EnqueueUpsert(conn, tx, updated);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialAccountUpdated,
                $"{current.NameAr} → {updated.NameAr} ({updated.Code} / {updated.AccountCode})");
            return updated;
        });
    }

    public FinancialAccount Deactivate(FinancialAccountDeactivateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsManage);
            var current = Load(conn, tx, request.Id) ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
            if (current.RowVersion != request.ExpectedRowVersion)
                throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);

            if (CashierCustody.IsActiveBox(conn, tx, current.Id) || CashierCustody.ReceivesHandovers(conn, tx, current.Id))
                throw new InvalidOperationException("الحساب مرتبط بصناديق الكاشير. أوقف صندوق الكاشير أولاً من شاشة «صناديق الكاشير».");
            var reason = FinancialAccountRules.DeactivationBlockReason(current, LedgerWriter.CurrencySymbol(conn, tx));
            if (reason is not null)
                throw new InvalidOperationException(reason);

            var now = UtcClock.NowIso();
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE FinancialAccounts
                    SET IsActive = 0, DeactivatedAtUtc = @Now, DeactivatedByUserId = @UserId,
                        RowVersion = RowVersion + 1, UpdatedByUserId = @UserId, UpdatedAtUtc = @Now
                    WHERE Id = @Id AND RowVersion = @Expected AND IsSystem = 0 AND IsActive = 1;
                    """;
                upd.Parameters.AddWithValue("@Now", now);
                upd.Parameters.AddWithValue("@UserId", actor.Id);
                upd.Parameters.AddWithValue("@Id", current.Id);
                upd.Parameters.AddWithValue("@Expected", request.ExpectedRowVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);
            }

            var updated = Load(conn, tx, current.Id)!;
            EnqueueUpsert(conn, tx, updated);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialAccountDeactivated,
                $"{updated.NameAr} ({updated.Code} / {updated.AccountCode})");
            return updated;
        });
    }

    /// <summary>Puts a stopped account back into use. Its ledger account was never touched, so only the flag changes.</summary>
    public FinancialAccount Activate(FinancialAccountActivateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.FinancialAccountsManage);
            var current = Load(conn, tx, request.Id) ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
            if (current.RowVersion != request.ExpectedRowVersion)
                throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);
            if (current.IsActive)
                throw new InvalidOperationException("الحساب نشط مسبقاً.");
            // Its name may have been given to another account in the meantime.
            if (ActiveNameExists(conn, tx, current.NameAr, current.Id))
                throw new InvalidOperationException(FinancialAccountRules.DuplicateNameMessage);

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE FinancialAccounts
                    SET IsActive = 1, DeactivatedAtUtc = NULL, DeactivatedByUserId = NULL,
                        RowVersion = RowVersion + 1, UpdatedByUserId = @UserId, UpdatedAtUtc = @Now
                    WHERE Id = @Id AND RowVersion = @Expected AND IsActive = 0;
                    """;
                upd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
                upd.Parameters.AddWithValue("@UserId", actor.Id);
                upd.Parameters.AddWithValue("@Id", current.Id);
                upd.Parameters.AddWithValue("@Expected", request.ExpectedRowVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);
            }

            var updated = Load(conn, tx, current.Id)!;
            EnqueueUpsert(conn, tx, updated);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.FinancialAccountActivated,
                $"{updated.NameAr} ({updated.Code} / {updated.AccountCode})");
            return updated;
        });
    }

    /// <summary>
    /// Allocates the next device-scoped code. The local sequence alone is enough on one device;
    /// the existence check covers restored databases whose sequence fell behind.
    /// </summary>
    internal static string AllocateCode(SqliteConnection conn, SqliteTransaction tx, string kind, string deviceId)
    {
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, CodeSequenceName);
            var code = FinancialAccountRules.ComposeAccountCode(kind, deviceId, seq);
            using var exists = conn.CreateCommand();
            exists.Transaction = tx;
            exists.CommandText = "SELECT 1 FROM Accounts WHERE Code = @Code LIMIT 1;";
            exists.Parameters.AddWithValue("@Code", code);
            if (exists.ExecuteScalar() is null)
                return code;
        }

        throw new InvalidOperationException("تعذر توليد رمز فريد للحساب.");
    }

    private static void EnqueueUpsert(SqliteConnection conn, SqliteTransaction tx, FinancialAccount account) =>
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.FinancialAccount, account.Id, SyncOperations.Upsert, new
        {
            account.Id,
            account.Code,
            account.AccountId,
            account.AccountCode,
            account.NameAr,
            account.Kind,
            account.BankName,
            account.AccountNumber,
            account.Notes,
            account.AllowNegativeBalance,
            account.CurrencyCode,
            account.IsActive,
            account.DeactivatedAtUtc,
            account.RowVersion
        });

    private static string? FindIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM FinancialAccounts WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static bool ActiveNameExists(SqliteConnection conn, SqliteTransaction tx, string name, string? exceptId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT 1 FROM FinancialAccounts
            WHERE IsActive = 1 AND NameAr = @Name AND (@Except IS NULL OR Id <> @Except)
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Name", name);
        cmd.Parameters.AddWithValue("@Except", (object?)exceptId ?? DBNull.Value);
        return cmd.ExecuteScalar() is not null;
    }

    internal static FinancialAccount? Load(SqliteConnection conn, SqliteTransaction? tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = SelectSql + """
            WHERE f.Id = @Id
            GROUP BY f.Id;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private const string SelectSql = """
        SELECT f.Id, f.AccountId, a.Code, f.NameAr, f.Kind, f.BankName, f.AccountNumber,
               f.DefaultPaymentMethod, f.AllowNegativeBalance, f.IsSystem, f.IsActive,
               COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0),
               f.Notes, f.OpeningJournalEntryId, f.ClientRequestId, f.RowVersion,
               f.CreatedByUserId, f.UpdatedByUserId, f.DeactivatedAtUtc, f.DeactivatedByUserId,
               EXISTS (SELECT 1 FROM Cashboxes c WHERE c.AccountId = f.AccountId),
               f.Code, f.CurrencyCode, COALESCE(SUM(l.ForeignMinor), 0)
        FROM FinancialAccounts f
        INNER JOIN Accounts a ON a.Id = f.AccountId
        LEFT JOIN JournalLines l ON l.AccountId = a.Id

        """;

    private static FinancialAccount Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        AccountId = r.GetString(1),
        AccountCode = r.GetString(2),
        NameAr = r.GetString(3),
        Kind = r.GetString(4),
        BankName = r.IsDBNull(5) ? null : r.GetString(5),
        AccountNumber = r.IsDBNull(6) ? null : r.GetString(6),
        DefaultPaymentMethod = r.IsDBNull(7) ? null : r.GetString(7),
        AllowNegativeBalance = r.GetInt32(8) == 1,
        IsSystem = r.GetInt32(9) == 1,
        IsActive = r.GetInt32(10) == 1,
        BalanceMinor = r.GetInt64(11),
        Notes = r.IsDBNull(12) ? null : r.GetString(12),
        OpeningJournalEntryId = r.IsDBNull(13) ? null : r.GetString(13),
        ClientRequestId = r.IsDBNull(14) ? null : r.GetString(14),
        RowVersion = r.GetInt64(15),
        CreatedByUserId = r.IsDBNull(16) ? null : r.GetString(16),
        UpdatedByUserId = r.IsDBNull(17) ? null : r.GetString(17),
        DeactivatedAtUtc = r.IsDBNull(18) ? null : r.GetString(18),
        DeactivatedByUserId = r.IsDBNull(19) ? null : r.GetString(19),
        IsLinkedToCashbox = r.GetInt32(20) == 1,
        Code = r.FieldCount > 21 && !r.IsDBNull(21) ? r.GetString(21) : string.Empty,
        CurrencyCode = r.IsDBNull(22) ? null : r.GetString(22),
        ForeignBalanceMinor = r.GetInt64(23)
    };
}
