using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Sync;

public sealed class HttpSyncTransport : ISyncTransport, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsRepository _settingsRepository;
    private readonly HttpClient _httpClient;

    public HttpSyncTransport(SettingsRepository settingsRepository, HttpClient? httpClient = null)
    {
        _settingsRepository = settingsRepository;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
    }

    public bool IsConfigured
    {
        get
        {
            var s = _settingsRepository.GetSettings();
            return TryBuildBaseUri(s.CloudBaseUrl, out _)
                && !string.IsNullOrWhiteSpace(s.CloudApiToken);
        }
    }

    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        var s = _settingsRepository.GetSettings();
        if (!TryBuildBaseUri(s.CloudBaseUrl, out var baseUri) || string.IsNullOrWhiteSpace(s.CloudApiToken))
            return false;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "/api/v1/health"));
            ApplyAuth(req, s.CloudApiToken);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<SyncPushResponse> PushBatchAsync(SyncPushRequest request, CancellationToken ct = default)
    {
        var s = _settingsRepository.GetSettings();
        if (!TryBuildBaseUri(s.CloudBaseUrl, out var baseUri))
            throw new InvalidOperationException("رابط المزامنة السحابية غير مُعد أو غير صالح.");

        var json = JsonSerializer.Serialize(request, JsonOptions);
        var compressed = CompressGzip(Encoding.UTF8.GetBytes(json));

        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "/api/v1/sync/push"));
        ApplyAuth(req, s.CloudApiToken);
        req.Content = new ByteArrayContent(compressed);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Content.Headers.ContentEncoding.Add("gzip");

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new HttpRequestException("فشل المصادقة مع الخادم. تحقق من مفتاح الأمان ثم أعد المحاولة.");

            throw new HttpRequestException($"فشل إرسال الدفعة للسحابة (HTTP {(int)resp.StatusCode}).");
        }

        return JsonSerializer.Deserialize<SyncPushResponse>(body, JsonOptions)
            ?? new SyncPushResponse();
    }

    public async Task<SyncPullResponse> PullDeltasAsync(
        string pharmacyId,
        string deviceId,
        string? cursor,
        CancellationToken ct = default)
    {
        var s = _settingsRepository.GetSettings();
        if (!TryBuildBaseUri(s.CloudBaseUrl, out var baseUri))
            return new SyncPullResponse();

        var qs = $"/api/v1/sync/pull?pharmacyId={Uri.EscapeDataString(pharmacyId)}&deviceId={Uri.EscapeDataString(deviceId)}";
        if (!string.IsNullOrWhiteSpace(cursor))
            qs += $"&cursor={Uri.EscapeDataString(cursor)}";

        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, qs));
        ApplyAuth(req, s.CloudApiToken);

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.NoContent)
            return new SyncPullResponse();

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"فشل جلب التحديثات من السحابة (HTTP {(int)resp.StatusCode}): {body}");

        return JsonSerializer.Deserialize<SyncPullResponse>(body, JsonOptions)
            ?? new SyncPullResponse();
    }

    private static bool TryBuildBaseUri(string rawUrl, out Uri baseUri)
    {
        baseUri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        if (!Uri.TryCreate(rawUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var uri))
            return false;

        // Enforce HTTPS except for local development hosts
        var isLocal = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1";
        if (uri.Scheme != Uri.UriSchemeHttps && !(isLocal && uri.Scheme == Uri.UriSchemeHttp))
            return false;

        baseUri = uri;
        return true;
    }

    private static void ApplyAuth(HttpRequestMessage req, string token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }
    }

    private static byte[] CompressGzip(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(raw, 0, raw.Length);
        }
        return ms.ToArray();
    }

    public void Dispose() => _httpClient.Dispose();
}
