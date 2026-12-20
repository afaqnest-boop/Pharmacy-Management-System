using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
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
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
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
            CreditLimitMode = CustomerCreditRules.NormalizeMode(Get("CreditLimitMode"))
        };
    }

    public void SaveSettings(PharmacySettings settings, bool enqueueSync = true, string? actingUserId = null)
    {
        _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SettingsWrite);
            var now = UtcClock.NowIso();
            Upsert(conn, tx, "PharmacyName", settings.PharmacyName.Trim(), false, now);
            Upsert(conn, tx, "Phone", settings.Phone.Trim(), false, now);
            Upsert(conn, tx, "Address", settings.Address.Trim(), false, now);
            Upsert(conn, tx, "CurrencySymbol", string.IsNullOrWhiteSpace(settings.CurrencySymbol) ? Money.DefaultSymbol : settings.CurrencySymbol.Trim(), false, now);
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
                    settings.CurrencySymbol,
                    settings.ReceiptFooter,
                    UpdatedAtUtc = now
                });
            }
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
    public bool TryApplyPairingToken(string pairingToken, out string errorMessage)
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
