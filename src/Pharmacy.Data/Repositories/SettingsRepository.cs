using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed class SettingsRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public SettingsRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public PharmacySettings GetSettings()
    {
        using var conn = _factory.OpenConnection();
        return ReadSettings(conn, null);
    }

    private static PharmacySettings ReadSettings(SqliteConnection conn, SqliteTransaction? tx)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Key, Value, IsEncrypted FROM AppSettings;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            var raw = reader.GetString(1);
            var isEnc = reader.GetInt32(2) == 1;
            map[key] = isEnc ? SecretProtector.Unprotect(raw) : raw;
        }

        string Get(string k, string fallback = "") => map.TryGetValue(k, out var v) ? v : fallback;

        return new PharmacySettings
        {
            PharmacyName = Get("PharmacyName", "صيدلية الشفاء"),
            Phone = Get("Phone"),
            Address = Get("Address"),
            CurrencySymbol = Get("CurrencySymbol", Money.DefaultSymbol),
            CustomCurrencies = CurrencyCatalog.Parse(Get("CustomCurrencies")),
            ReceiptFooter = Get("ReceiptFooter", "نتمنى لكم دوام الصحة والعافية"),
            PrinterFormat = Get("PrinterFormat", PrinterFormats.Thermal80mm),
            PrinterName = Get("PrinterName"),
            FirstRunCompleted = bool.TryParse(Get("FirstRunCompleted", "false"), out var frc) && frc,
            CloudBaseUrl = Get("CloudBaseUrl"),
            CloudApiToken = Get("CloudApiToken"),
            SyncEnabled = !bool.TryParse(Get("SyncEnabled", "true"), out var se) || se,
            LastAutoBackupDate = Get("LastAutoBackupDate"),
            ExpiryAlertDays = SaleAlertRules.ParseExpiryAlertDays(Get("ExpiryAlertDays")),
            DiscountAlertPercent = SaleAlertRules.ParseDiscountAlertPercent(Get("DiscountAlertPercent")),
            CreditLimitMode = CustomerCreditRules.NormalizeMode(Get("CreditLimitMode")),
            MaxSaleShortageQuantity = SaleShortageRules.ParseMaxQuantity(Get(SaleShortageRules.MaxQuantitySettingKey))
        };
    }

    private static string DescribeChanges(PharmacySettings before, PharmacySettings after) =>
        new ActivityChanges()
            .Text("اسم الصيدلية", before.PharmacyName, after.PharmacyName)
            .Text("الهاتف", before.Phone, after.Phone)
            .Text("العنوان", before.Address, after.Address)
            .Text("رمز العملة", before.CurrencySymbol, after.CurrencySymbol)
            .Text("العملات المخصصة", string.Join("، ", before.CustomCurrencies), string.Join("، ", after.CustomCurrencies))
            .Touched("تذييل الفاتورة", before.ReceiptFooter, after.ReceiptFooter)
            .Text("مقاس الطباعة", before.PrinterFormat, after.PrinterFormat)
            .Text("الطابعة", before.PrinterName, after.PrinterName)
            .Text("نسبة تنبيه الخصم", Number(before.DiscountAlertPercent), Number(after.DiscountAlertPercent))
            .Text("أيام تنبيه الصلاحية", Number(before.ExpiryAlertDays), Number(after.ExpiryAlertDays))
            .Text("تجاوز حد الائتمان", CustomerCreditRules.DescribeMode(before.CreditLimitMode), CustomerCreditRules.DescribeMode(after.CreditLimitMode))
            .Text("أقصى نقص في البيع", Number(before.MaxSaleShortageQuantity), Number(after.MaxSaleShortageQuantity))
            .Text("المزامنة", OnOff(before.SyncEnabled), OnOff(after.SyncEnabled))
            .Text("خادم السحابة", HostOf(before.CloudBaseUrl), HostOf(after.CloudBaseUrl))
            .Touched("مفتاح السحابة", before.CloudApiToken, after.CloudApiToken)
            .Text("الإعداد الأول", before.FirstRunCompleted ? "مكتمل" : "غير مكتمل", after.FirstRunCompleted ? "مكتمل" : "غير مكتمل")
            .ToString();

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string OnOff(bool enabled) => enabled ? "مفعّلة" : "متوقفة";

    /// <summary>Server name only: a pasted URL can carry credentials in its user info or query.</summary>
    private static string HostOf(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ? uri.Authority : "";

    public void SaveSettings(PharmacySettings settings, bool enqueueSync = true, string? actingUserId = null)
    {
        _uow.Execute((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SettingsWrite);
            var before = ReadSettings(conn, tx);
            var now = UtcClock.NowIso();
            var symbol = CurrencyCatalog.Clean(settings.CurrencySymbol);
            if (symbol.Length == 0)
                symbol = Money.DefaultSymbol;
            var customs = CurrencyCatalog.Normalize(settings.CustomCurrencies);
            // The active currency, and one typed before the list existed, always stay available to pick again.
            foreach (var used in new[] { symbol, before.CurrencySymbol })
            {
                if (CurrencyCatalog.All(customs).Any(c => CurrencyCatalog.Same(c.Symbol, used)))
                    continue;
                var known = before.CustomCurrencies.FirstOrDefault(c => CurrencyCatalog.Same(c.Symbol, used));
                if ((known is null || used == symbol) && CurrencyCatalog.TryCreate(customs, known?.Name ?? used, used, out var kept, out _))
                    customs = [.. customs, kept];
            }
            if (!CurrencyCatalog.Same(symbol, before.CurrencySymbol) && (ForeignLedger.IsUsed(conn, tx, null) || CashierCustody.AnyBox(conn, tx)))
                throw new InvalidOperationException("لا يمكن تغيير العملة الأساسية بعد تسجيل صناديق كاشير أو صناديق أو ديون بعملات أجنبية.");
            var removed = before.CustomCurrencies.FirstOrDefault(old =>
                !CurrencyCatalog.All(customs).Any(c => CurrencyCatalog.Same(c.Symbol, old.Symbol)) && ForeignLedger.IsUsed(conn, tx, old.Symbol));
            if (removed is not null)
                throw new InvalidOperationException($"لا يمكن حذف العملة {removed}، لأن صناديق أو ديوناً مسجلة بها.");
            Upsert(conn, tx, "PharmacyName", settings.PharmacyName.Trim(), false, now);
            Upsert(conn, tx, "Phone", settings.Phone.Trim(), false, now);
            Upsert(conn, tx, "Address", settings.Address.Trim(), false, now);
            Upsert(conn, tx, "CurrencySymbol", symbol, false, now);
            Upsert(conn, tx, "CustomCurrencies", CurrencyCatalog.Serialize(customs), false, now);
            Upsert(conn, tx, "ReceiptFooter", settings.ReceiptFooter.Trim(), false, now);
            Upsert(conn, tx, "PrinterFormat", settings.PrinterFormat, false, now);
            Upsert(conn, tx, "PrinterName", settings.PrinterName.Trim(), false, now);
            Upsert(conn, tx, "FirstRunCompleted", settings.FirstRunCompleted ? "true" : "false", false, now);
            Upsert(conn, tx, "CloudBaseUrl", settings.CloudBaseUrl.Trim(), false, now);
            Upsert(conn, tx, "CloudApiToken", SecretProtector.Protect(settings.CloudApiToken.Trim()), true, now);
            Upsert(conn, tx, "SyncEnabled", settings.SyncEnabled ? "true" : "false", false, now);
            Upsert(conn, tx, "LastAutoBackupDate", settings.LastAutoBackupDate, false, now);
            Upsert(conn, tx, "ExpiryAlertDays",
                SaleAlertRules.NormalizeExpiryAlertDays(settings.ExpiryAlertDays).ToString(CultureInfo.InvariantCulture), false, now);
            Upsert(conn, tx, "DiscountAlertPercent",
                SaleAlertRules.NormalizeDiscountAlertPercent(settings.DiscountAlertPercent).ToString(CultureInfo.InvariantCulture), false, now);
            Upsert(conn, tx, "CreditLimitMode", CustomerCreditRules.NormalizeMode(settings.CreditLimitMode), false, now);
            Upsert(conn, tx, SaleShortageRules.MaxQuantitySettingKey,
                SaleShortageRules.NormalizeMaxQuantity(settings.MaxSaleShortageQuantity).ToString(CultureInfo.InvariantCulture), false, now);

            using var syncCmd = conn.CreateCommand();
            syncCmd.Transaction = tx;
            syncCmd.CommandText = "UPDATE SyncState SET CloudBaseUrl = @Url WHERE Id = 1;";
            syncCmd.Parameters.AddWithValue("@Url", settings.CloudBaseUrl.Trim());
            syncCmd.ExecuteNonQuery();

            if (enqueueSync)
            {
                SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.AppSettings, "pharmacy-profile", SyncOperations.Upsert, new
                {
                    settings.PharmacyName,
                    settings.Phone,
                    settings.Address,
                    CurrencySymbol = symbol,
                    settings.ReceiptFooter,
                    UpdatedAtUtc = now
                });
            }

            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.SettingsUpdated,
                DescribeChanges(before, ReadSettings(conn, tx)));
        });
    }

    public void UpdateLastAutoBackupDate(string dateYyyyMmDd)
    {
        _uow.Execute((conn, tx) =>
        {
            Upsert(conn, tx, "LastAutoBackupDate", dateYyyyMmDd, false, UtcClock.NowIso());
        });
    }

    public SyncState GetSyncState()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT PharmacyId, DeviceId, DeviceCode, CloudBaseUrl, LastPushedSeqNo,
                   LastPulledCursor, LastSuccessfulSyncAtUtc, LastSyncError
            FROM SyncState WHERE Id = 1;
            """;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return new SyncState();

        return new SyncState
        {
            PharmacyId = r.GetString(0),
            DeviceId = r.GetString(1),
            DeviceCode = r.GetString(2),
            CloudBaseUrl = r.GetString(3),
            LastPushedSeqNo = r.GetInt64(4),
            LastPulledCursor = r.IsDBNull(5) ? null : r.GetString(5),
            LastSuccessfulSyncAtUtc = r.IsDBNull(6) ? null : r.GetString(6),
            LastSyncError = r.IsDBNull(7) ? null : r.GetString(7)
        };
    }

    /// <summary>
    /// Applies a single Base64-encoded JSON pairing token containing { cloudBaseUrl, cloudApiToken, pharmacyId?, deviceCode? }.
    /// </summary>
    public bool TryApplyPairingToken(string pairingToken, out string errorMessage, string? actingUserId = null)
    {
        errorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(pairingToken))
        {
            errorMessage = "رمز الربط السحابي فارغ.";
            return false;
        }

        try
        {
            var rawJson = pairingToken.Trim().StartsWith('{')
                ? pairingToken.Trim()
                : Encoding.UTF8.GetString(Convert.FromBase64String(pairingToken.Trim()));

            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            var url = root.TryGetProperty("cloudBaseUrl", out var u) ? u.GetString() : null;
            var token = root.TryGetProperty("cloudApiToken", out var t) ? t.GetString() : null;
            var pharmacyId = root.TryGetProperty("pharmacyId", out var p) ? p.GetString() : null;
            var deviceCode = root.TryGetProperty("deviceCode", out var d) ? d.GetString() : null;

            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                errorMessage = "رابط السحابة داخل رمز الربط غير صالح.";
                return false;
            }

            _uow.Execute((conn, tx) =>
            {
                var now = UtcClock.NowIso();
                Upsert(conn, tx, "CloudBaseUrl", url.Trim(), false, now);
                if (!string.IsNullOrWhiteSpace(token))
                    Upsert(conn, tx, "CloudApiToken", SecretProtector.Protect(token.Trim()), true, now);
                Upsert(conn, tx, "SyncEnabled", "true", false, now);

                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE SyncState
                    SET CloudBaseUrl = @Url,
                        PharmacyId = COALESCE(NULLIF(@PharmacyId, ''), PharmacyId),
                        DeviceCode = COALESCE(NULLIF(@DeviceCode, ''), DeviceCode)
                    WHERE Id = 1;
                    """;
                cmd.Parameters.AddWithValue("@Url", url.Trim());
                cmd.Parameters.AddWithValue("@PharmacyId", pharmacyId ?? string.Empty);
                cmd.Parameters.AddWithValue("@DeviceCode", deviceCode ?? string.Empty);
                cmd.ExecuteNonQuery();

                if (!string.IsNullOrWhiteSpace(actingUserId))
                    UserActivityRepository.Insert(conn, tx, actingUserId, UserActivityActions.CloudPairingApplied,
                        string.IsNullOrWhiteSpace(deviceCode)
                            ? $"خادم السحابة: {HostOf(url)}"
                            : $"خادم السحابة: {HostOf(url)}، رمز الجهاز: {deviceCode.Trim()}");
            });

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"تعذر قراءة رمز الربط: {ex.Message}";
            return false;
        }
    }

    private static void Upsert(SqliteConnection conn, SqliteTransaction tx, string key, string value, bool isEncrypted, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@Key, @Value, @Enc, @Now)
            ON CONFLICT(Key) DO UPDATE SET Value = @Value, IsEncrypted = @Enc, UpdatedAtUtc = @Now;
            """;
        cmd.Parameters.AddWithValue("@Key", key);
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Enc", isEncrypted ? 1 : 0);
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.ExecuteNonQuery();
    }
}
