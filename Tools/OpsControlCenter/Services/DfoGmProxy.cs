using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace OpsControlCenter.Services;

// 仅访问本机回环 127.0.0.1:23103 的 DfoServer 内置 GM Web 接口，由控制中心统一做外网鉴权与审计。
public sealed class DfoGmProxy
{
    private readonly OpsControlOptions options;
    private readonly HttpClient http;

    public DfoGmProxy(OpsControlOptions options)
    {
        this.options = options;
        http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    private string Url(string path) => options.GmWebBaseUrl.TrimEnd('/') + path;

    public async Task<(bool Reachable, int StatusCode, string Body)> GetRawAsync(string path, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Url(path));
            using var resp = await http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            return (true, (int)resp.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, 503, JsonSerializer.Serialize(new { ok = false, error = "游戏服务端未运行或 GM 端口不可达: " + ex.Message }));
        }
    }

    public async Task<(bool Reachable, int StatusCode, string Body)> PostRawAsync(string path, string jsonBody, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Url(path))
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-GM-Request", "1");
            req.Headers.Add("Origin", options.GmWebBaseUrl);
            using var resp = await http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            return (true, (int)resp.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, 503, JsonSerializer.Serialize(new { ok = false, error = "游戏服务端未运行或 GM 端口不可达: " + ex.Message }));
        }
    }

    public async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct = default)
    {
        var (ok, status, body) = await GetRawAsync(path, ct);
        if (!ok || status >= 400 || string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { return null; }
    }

    public async Task<(bool Ok, string Detail)> PostJsonAsync(string path, object payload, CancellationToken ct = default)
    {
        string json = JsonSerializer.Serialize(payload, OpsControlOptions.Json);
        var (reachable, status, body) = await PostRawAsync(path, json, ct);
        if (!reachable) return (false, "服务端未运行");
        try
        {
            using var doc = JsonDocument.Parse(body);
            bool ok = status < 400 && (!doc.RootElement.TryGetProperty("ok", out var okProp) || okProp.ValueKind != JsonValueKind.False);
            if (!ok && doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString() ?? body);
            return (ok, body);
        }
        catch (JsonException)
        {
            return (status < 400, body);
        }
    }

    public Task<(bool Ok, string Detail)> RegisterAccountAsync(string account, string password, CancellationToken ct = default)
        => PostJsonAsync("/api/accounts/register", new { account, password, revision = 0L, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> VerifyAccountAsync(string account, string password, CancellationToken ct = default)
        => PostJsonAsync("/api/accounts/verify", new { account, password, revision = 0L, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> ChangePasswordAsync(string account, string newPassword, long revision, CancellationToken ct = default)
        => PostJsonAsync("/api/accounts/password", new { account, password = newPassword, revision, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> SetAccountDisabledAsync(string account, bool disabled, long revision, CancellationToken ct = default)
        => PostJsonAsync("/api/accounts/status", new { account, disabled, revision, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> MailItemAsync(string account, string name, int itemId, int count, int upgrade = 0, int refine = 0, CancellationToken ct = default)
        => PostJsonAsync("/api/mail/item", new { account, name, itemId, count, upgrade, refine, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> MailGoldAsync(string account, string name, uint gold, string text, CancellationToken ct = default)
        => PostJsonAsync("/api/mail/gold", new { account, name, gold, text, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> AddCurrencyAsync(string account, string name, string key, int amount, CancellationToken ct = default)
        => PostJsonAsync("/api/currency", new { account, name, key, op = "add", amount, confirm = true }, ct);

    public Task<(bool Ok, string Detail)> BroadcastAsync(string target, string message, CancellationToken ct = default)
        => PostJsonAsync("/api/broadcast", new { target, message, confirm = true }, ct);
}
