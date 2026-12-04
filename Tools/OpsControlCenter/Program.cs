using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Net.Http.Headers;
using OpsControlCenter;
using OpsControlCenter.Services;

var options = OpsControlOptions.Load(args, out string configPath);
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(options.ListenUrl);
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 1024L * 1024 * 1024; // 1 GiB for PVF / Server Update / Backup ZIP uploads
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(f =>
{
    f.MultipartBodyLengthLimit = 1024L * 1024 * 1024;
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(sp => new OpsDatabase(options.OpsDataDir));
builder.Services.AddSingleton<DfoGmProxy>();
builder.Services.AddSingleton<ServerProcessManager>();
builder.Services.AddSingleton<CatalogIconService>();
builder.Services.AddSingleton<UpdateManifestService>();
builder.Services.AddSingleton<SqliteBackupService>();
builder.Services.AddSingleton<SystemTelemetryService>();
builder.Services.AddSingleton<ServerConsoleService>();
builder.Services.AddSingleton<GmWorkbenchService>();
builder.Services.AddSingleton<FruitMachineService>();
builder.Services.AddSingleton<ActivitySchedulerService>();
builder.Services.AddSingleton<PublicRateLimiter>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SqliteBackupService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemTelemetryService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ActivitySchedulerService>());
builder.Services.AddHostedService<AbyssSyncService>();
builder.Services.AddHostedService<DfoServerWatchdogService>();

var app = builder.Build();
var db = app.Services.GetRequiredService<OpsDatabase>();
var (createdAdmin, initPwd) = db.EnsureDefaultAdmin();
if (createdAdmin)
{
    Console.WriteLine($"[OpsControlCenter] 首次初始化管理员账号: admin / {initPwd} （请登录后立即修改密码）");
}
Console.WriteLine($"[OpsControlCenter] 监听地址: {options.ListenUrl} | 代理目标: {options.GmWebBaseUrl} | 控制库: {db.DbPath}");

app.UseStaticFiles();

app.MapGet("/", (IWebHostEnvironment env) =>
{
    string gmPath = Path.Combine(env.WebRootPath, "gm.html");
    if (File.Exists(gmPath)) return Results.File(gmPath, "text/html; charset=utf-8");
    string idxPath = Path.Combine(env.WebRootPath, "index.html");
    return File.Exists(idxPath) ? Results.File(idxPath, "text/html; charset=utf-8") : Results.NotFound();
});

app.MapGet("/gm", (IWebHostEnvironment env) =>
{
    string gmPath = Path.Combine(env.WebRootPath, "gm.html");
    return File.Exists(gmPath) ? Results.File(gmPath, "text/html; charset=utf-8") : Results.NotFound();
});

// =========================================================================
// Helper functions
// =========================================================================
var accountRegex = new Regex("^[A-Za-z0-9_.-]{3,30}$", RegexOptions.Compiled);
var playerSessions = new ConcurrentDictionary<string, (string Account, DateTimeOffset ExpiresUtc)>(StringComparer.Ordinal);

string IssuePlayerToken(string account)
{
    if (playerSessions.Count > 4096)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in playerSessions)
            if (kv.Value.ExpiresUtc <= now) playerSessions.TryRemove(kv.Key, out _);
    }
    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    playerSessions[token] = (account.ToLowerInvariant(), DateTimeOffset.UtcNow.AddHours(12));
    return token;
}

bool ValidatePlayerToken(HttpContext ctx, string expectedAccount)
{
    string? token = ctx.Request.Headers["X-Player-Token"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(token) || !playerSessions.TryGetValue(token, out var session))
        return false;
    if (session.ExpiresUtc <= DateTimeOffset.UtcNow)
    {
        playerSessions.TryRemove(token, out _);
        return false;
    }
    return string.Equals(session.Account, expectedAccount.Trim().ToLowerInvariant(), StringComparison.Ordinal);
}

string ClientIp(HttpContext ctx)
{
    var remote = ctx.Connection.RemoteIpAddress;
    if (remote is { IsIPv4MappedToIPv6: true }) remote = remote.MapToIPv4();
    // 仅本机反向代理时采信 X-Forwarded-For，防止公网直接连接伪造请求头绕过 IP 封禁/限流。
    if (remote is not null && IPAddress.IsLoopback(remote))
    {
        string? fwd = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(fwd)) return fwd.Split(',')[0].Trim();
    }
    return remote?.ToString() ?? "unknown";
}

string? GetAdminUser(HttpContext ctx)
{
    string? token = ctx.Request.Cookies["ops_session"];
    if (string.IsNullOrWhiteSpace(token))
    {
        string? auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            token = auth["Bearer ".Length..].Trim();
    }
    return db.ValidateAdminToken(token);
}

static string Md5HexLower(string input)
    => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

static IResult RawJson(int statusCode, string rawBody)
    => Results.Text(rawBody, "application/json; charset=utf-8", statusCode: statusCode);

// =========================================================================
// Auth Middleware for /api/admin/* (except /api/admin/login)
// =========================================================================
app.Use(async (ctx, next) =>
{
    string path = ctx.Request.Path.Value ?? "";
    if (path.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase) &&
        !path.Equals("/api/admin/login", StringComparison.OrdinalIgnoreCase) &&
        !path.Equals("/api/admin/pair-login", StringComparison.OrdinalIgnoreCase))
    {
        string? admin = GetAdminUser(ctx);
        if (admin is null)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "未登录或会话已过期" });
            return;
        }
        ctx.Items["admin"] = admin;
    }
    await next();
});

// =========================================================================
// Admin Authentication Endpoints
// =========================================================================
app.MapPost("/api/admin/login", (HttpContext ctx, LoginReq req) =>
{
    var (ok, token, err) = db.AdminLogin(req.Username ?? "", req.Password ?? "", ClientIp(ctx));
    if (!ok || token is null)
    {
        db.AppendAudit(req.Username ?? "unknown", "admin-login", ClientIp(ctx), err ?? "failed", false);
        return Results.Json(new { ok = false, error = err }, statusCode: 401);
    }
    ctx.Response.Cookies.Append("ops_session", token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict,
        Expires = DateTimeOffset.UtcNow.AddHours(12)
    });
    db.AppendAudit(req.Username!, "admin-login", ClientIp(ctx), "OK", true);
    return Results.Json(new { ok = true, username = req.Username, token });
});

app.MapPost("/api/admin/pair-login", (HttpContext ctx, PairLoginReq req) =>
{
    var (ok, token, err) = db.AdminPairLogin(req.PairingCode ?? "", ClientIp(ctx));
    if (!ok || token is null)
    {
        db.AppendAudit("pairing", "admin-pair-login", ClientIp(ctx), err ?? "failed", false);
        return Results.Json(new { ok = false, error = err }, statusCode: 401);
    }
    ctx.Response.Cookies.Append("ops_session", token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict,
        Expires = DateTimeOffset.UtcNow.AddHours(12)
    });
    db.AppendAudit("admin", "admin-pair-login", ClientIp(ctx), "OK", true);
    return Results.Json(new { ok = true, username = "admin", token });
});

app.MapPost("/api/admin/logout", (HttpContext ctx) =>
{
    string? token = ctx.Request.Cookies["ops_session"];
    if (!string.IsNullOrEmpty(token)) db.LogoutAdmin(token);
    ctx.Response.Cookies.Delete("ops_session");
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/me", (HttpContext ctx) =>
    Results.Json(new { ok = true, username = ctx.Items["admin"] as string }));

app.MapPost("/api/admin/password", (HttpContext ctx, AdminPwdReq req) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!db.ChangeAdminPassword(admin, req.OldPassword ?? "", req.NewPassword ?? "", out string err))
        return Results.Json(new { ok = false, error = err }, statusCode: 400);
    db.AppendAudit(admin, "admin-password", admin, "changed", true);
    return Results.Json(new { ok = true });
});

// =========================================================================
// 1. Overview, Process Control, Logs, Config, Hot Backups
// =========================================================================
app.MapGet("/api/admin/overview", async (ServerProcessManager pm, DfoGmProxy proxy, SqliteBackupService bk, CatalogIconService cat, UpdateManifestService upd, CancellationToken ct) =>
{
    var (reachable, _, statusJson) = await proxy.GetRawAsync("/api/status", ct);
    JsonElement? gameStatus = null;
    if (reachable) { try { gameStatus = JsonSerializer.Deserialize<JsonElement>(statusJson); } catch { } }
    return Results.Json(new
    {
        ok = true,
        serverName = options.ServerName,
        process = pm.GetProcessSummary(),
        gameReachable = reachable,
        gameStatus,
        catalogReady = cat.IsCatalogReady,
        backupCount = bk.ListBackups().Length,
        updateFiles = upd.Current.Files.Length,
        clientVersion = options.ClientVersion,
        registerPolicy = db.GetRegisterPolicy()
    });
});

app.MapPost("/api/admin/process/{action}", async (HttpContext ctx, string action, ServerProcessManager pm) =>
{
    string admin = (string)ctx.Items["admin"]!;
    (bool ok, string msg) = action.ToLowerInvariant() switch
    {
        "start" => pm.Start(),
        "stop" => await pm.StopGracefulAsync(),
        "restart" => await pm.RestartAsync(),
        _ => (false, "未知操作")
    };
    db.AppendAudit(admin, "process-" + action, "DfoServer", msg, ok);
    return Results.Json(new { ok, message = msg });
});

app.MapGet("/api/admin/logs", (ServerProcessManager pm, int? limit, string? q, string? source) =>
{
    int lim = Math.Clamp(limit ?? 200, 10, 1000);
    string[] lines = source == "jsonl" ? pm.TailServerJsonl(lim, q) : pm.GetRecentLogs(lim, q);
    return Results.Json(new { ok = true, lines });
});

app.MapGet("/api/admin/settings", () => Results.Json(new { ok = true, configPath, options }));

app.MapPost("/api/admin/settings", (HttpContext ctx, OpsControlOptions updated) =>
{
    string admin = (string)ctx.Items["admin"]!;
    options.ServerName = updated.ServerName;
    options.DfoServerExecutable = updated.DfoServerExecutable;
    options.DfoServerWorkDir = updated.DfoServerWorkDir;
    options.PvfPath = updated.PvfPath;
    options.GameDataDir = updated.GameDataDir;
    options.PublicGameIp = updated.PublicGameIp;
    options.ChannelPort = updated.ChannelPort;
    options.GamePort = updated.GamePort;
    options.ChannelEntryPortBase = updated.ChannelEntryPortBase;
    options.GmPort = updated.GmPort;
    options.GmWebPort = updated.GmWebPort;
    options.MaxGameConnections = updated.MaxGameConnections;
    options.MinClearMs = updated.MinClearMs;
    options.FastClearAction = updated.FastClearAction;
    options.CatalogDbPath = updated.CatalogDbPath;
    options.IconIndexPath = updated.IconIndexPath;
    options.IconsPackPath = updated.IconsPackPath;
    options.ClientUpdateDir = updated.ClientUpdateDir;
    options.ClientVersion = updated.ClientVersion;
    options.AutoBackupEnabled = updated.AutoBackupEnabled;
    options.AutoBackupIntervalMinutes = updated.AutoBackupIntervalMinutes;
    options.AutoBackupKeepCount = updated.AutoBackupKeepCount;
    options.Save(configPath);
    db.AppendAudit(admin, "save-control-settings", configPath, "saved", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/backups", (SqliteBackupService bk) => Results.Json(new { ok = true, backups = bk.ListBackups(), nextAutoBackupUtc = bk.NextAutoBackupUtc }));
app.MapPost("/api/admin/backups/now", (HttpContext ctx, SqliteBackupService bk) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, file) = bk.RunHotBackupNow("manual");
    db.AppendAudit(admin, "manual-backup", file ?? "-", msg, ok);
    return Results.Json(new { ok, message = msg, file });
});

// =========================================================================
// 2. Proxied DfoServer GM Endpoints (Online, Accounts, Characters, Mail, Configs, Broadcast)
// =========================================================================
app.MapGet("/api/admin/gm/{*subpath}", async (string subpath, HttpContext ctx, DfoGmProxy proxy, CancellationToken ct) =>
{
    string qs = ctx.Request.QueryString.Value ?? "";
    var (_, status, body) = await proxy.GetRawAsync("/api/" + subpath + qs, ct);
    return RawJson(status, body);
});

app.MapPost("/api/admin/gm/{*subpath}", async (string subpath, HttpContext ctx, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    string raw = await reader.ReadToEndAsync(ct);
    // 自动补齐 confirm:true（外层已通过管理员认证 + 面板二次确认）
    string payload = raw;
    try
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
        if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("confirm", out _))
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw) ?? [];
            dict["confirm"] = JsonSerializer.SerializeToElement(true);
            payload = JsonSerializer.Serialize(dict);
        }
    }
    catch { }
    var (reachable, status, body) = await proxy.PostRawAsync("/api/" + subpath, payload, ct);
    db.AppendAudit(admin, "gm-post:" + subpath, "-", status < 400 ? "OK" : body, reachable && status < 400);
    return RawJson(status, body);
});

// =========================================================================
// 3. Icon-Backed Item Catalog
// =========================================================================
app.MapGet("/api/admin/catalog/search", (CatalogIconService cat, string? q, string? kind, string? rarity, int? page, int? pageSize) =>
    Results.Json(new { ok = true, items = cat.Search(q, kind, rarity, page ?? 1, pageSize ?? 40) }));

app.MapGet("/api/admin/catalog/icon/{id:int}", (CatalogIconService cat, int id) =>
{
    byte[]? png = cat.TryGetIconPng(id);
    if (png is null) return Results.NotFound();
    return Results.File(png, "image/png");
});

// =========================================================================
// 4. Launcher Notices, Registration Policy, Invites, CDKs, Bans, Privilege, Abyss, Updates, Audit
// =========================================================================
app.MapGet("/api/admin/notices", () => Results.Json(new { ok = true, notices = db.ListNotices() }));
app.MapPost("/api/admin/notices", (HttpContext ctx, NoticeReq req) =>
{
    long id = db.AddNotice(req.Title ?? "公告", req.Content ?? "", req.Category ?? "notice", req.Pinned);
    db.AppendAudit((string)ctx.Items["admin"]!, "add-notice", id.ToString(), req.Title ?? "", true);
    return Results.Json(new { ok = true, id });
});
app.MapDelete("/api/admin/notices/{id:long}", (HttpContext ctx, long id) =>
{
    db.DeleteNotice(id);
    db.AppendAudit((string)ctx.Items["admin"]!, "delete-notice", id.ToString(), "deleted", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/register-policy", () => Results.Json(new { ok = true, policy = db.GetRegisterPolicy() }));
app.MapPost("/api/admin/register-policy", (HttpContext ctx, RegisterPolicy policy) =>
{
    db.SaveRegisterPolicy(policy);
    db.AppendAudit((string)ctx.Items["admin"]!, "save-register-policy", policy.Mode, $"maxPerIp={policy.MaxPerIp},bonus={policy.BonusPoints}", true);
    return Results.Json(new { ok = true, policy });
});

app.MapGet("/api/admin/invites", () => Results.Json(new { ok = true, invites = db.ListInvites() }));
app.MapPost("/api/admin/invites", (HttpContext ctx, CreateInviteReq req) =>
{
    var codes = db.CreateInvites(req.Count <= 0 ? 1 : req.Count, req.MaxUses <= 0 ? 1 : req.MaxUses,
        req.RewardCera, req.RewardItemId, req.RewardItemQty, req.Note ?? "", req.CustomCode);
    db.AppendAudit((string)ctx.Items["admin"]!, "create-invites", $"count={codes.Count}", string.Join(',', codes.Take(5)), true);
    return Results.Json(new { ok = true, codes });
});
app.MapPost("/api/admin/invites/{code}/toggle", (HttpContext ctx, string code, ToggleReq req) =>
{
    db.SetInviteDisabled(code, req.Disabled);
    db.AppendAudit((string)ctx.Items["admin"]!, "toggle-invite", code, $"disabled={req.Disabled}", true);
    return Results.Json(new { ok = true });
});
app.MapDelete("/api/admin/invites/{code}", (HttpContext ctx, string code) =>
{
    db.DeleteInvite(code);
    db.AppendAudit((string)ctx.Items["admin"]!, "delete-invite", code, "deleted", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/cdks", () => Results.Json(new { ok = true, campaigns = db.ListCampaigns(), redemptions = db.ListRedemptions(300) }));
app.MapPost("/api/admin/cdks", (HttpContext ctx, CreateCdkReq req) =>
{
    string itemsJson = JsonSerializer.Serialize(req.Items ?? [], OpsControlOptions.Json);
    var (campId, codes) = db.CreateCampaign(req.Name ?? "福利活动", req.Mode ?? "word_code", req.WordCode,
        req.GenerateCount <= 0 ? 10 : req.GenerateCount, req.MaxPerAccount <= 0 ? 1 : req.MaxPerAccount,
        req.MaxTotal, req.ExpiresAt, req.Gold, req.Cera, req.TokenCera, itemsJson, Math.Max(0, req.PrivilegeDays));
    db.AppendAudit((string)ctx.Items["admin"]!, "create-cdk", campId.ToString(), $"{req.Name} ({req.Mode}, codes={codes.Count}, privDays={req.PrivilegeDays})", true);
    return Results.Json(new { ok = true, campaignId = campId, codes });
});
app.MapPut("/api/admin/cdks/{id:long}", (HttpContext ctx, long id, UpdateCdkReq req) =>
{
    string itemsJson = JsonSerializer.Serialize(req.Items ?? [], OpsControlOptions.Json);
    bool updated = db.UpdateCampaign(id, req.Name ?? "福利活动", req.MaxPerAccount <= 0 ? 1 : req.MaxPerAccount,
        req.MaxTotal, req.ExpiresAt, req.Gold, req.Cera, req.TokenCera, itemsJson, Math.Max(0, req.PrivilegeDays));
    if (!updated) return Results.Json(new { ok = false, error = "活动不存在" }, statusCode: 404);
    db.AppendAudit((string)ctx.Items["admin"]!, "update-cdk", id.ToString(), req.Name ?? "", true);
    return Results.Json(new { ok = true });
});
app.MapDelete("/api/admin/cdks/{id:long}", (HttpContext ctx, long id) =>
{
    db.DeleteCampaign(id);
    db.AppendAudit((string)ctx.Items["admin"]!, "delete-cdk", id.ToString(), "deleted", true);
    return Results.Json(new { ok = true });
});
app.MapGet("/api/admin/cdks/{id:long}/codes", (long id) => Results.Json(new { ok = true, codes = db.ListCampaignCodes(id) }));
app.MapPost("/api/admin/cdks/{id:long}/codes/{code}/revoke", (HttpContext ctx, long id, string code) =>
{
    bool ok = db.RevokeCampaignCode(id, code);
    db.AppendAudit((string)ctx.Items["admin"]!, "revoke-cdk-code", $"{id}:{code}", ok ? "revoked" : "not_found_or_used", ok);
    return Results.Json(new { ok, error = ok ? null : "该兑换码不存在或已被使用" }, statusCode: ok ? 200 : 400);
});
app.MapGet("/api/admin/cdks/{id:long}/export", (long id, string? format) =>
{
    var camp = db.GetCampaignById(id);
    if (camp is null) return Results.NotFound();
    var codes = db.ListCampaignCodes(id);
    bool isCsv = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);
    var sb = new StringBuilder();
    if (isCsv)
    {
        sb.AppendLine("code,campaign,status,used_by_account,used_character");
        if (camp.Mode == "word_code" && !string.IsNullOrEmpty(camp.WordCode))
            sb.AppendLine($"\"{camp.WordCode}\",\"{camp.Name}\",\"{(camp.Enabled ? "active" : "disabled")}\",\"\",\"\"");
        else
            foreach (var c in codes)
            {
                string st = c.UsedByAccount == "[REVOKED]" ? "revoked" : (c.UsedByAccount is not null ? "used" : "unused");
                sb.AppendLine($"\"{c.Code}\",\"{camp.Name}\",\"{st}\",\"{c.UsedByAccount ?? ""}\",\"{c.UsedCharacter ?? ""}\"");
            }
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", $"cdk_{id}.csv");
    }
    if (camp.Mode == "word_code" && !string.IsNullOrEmpty(camp.WordCode))
        sb.AppendLine(camp.WordCode);
    else
        foreach (var c in codes)
            sb.AppendLine(c.UsedByAccount is null ? c.Code : $"{c.Code}\t[{c.UsedByAccount}/{c.UsedCharacter}]");
    return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/plain; charset=utf-8", $"cdk_{id}.txt");
});
app.MapPost("/api/admin/cdks/redemptions/{id:long}/retry", async (HttpContext ctx, long id, DfoGmProxy proxy, ActivitySchedulerService sched, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var red = db.GetRedemptionById(id);
    if (red is null) return Results.Json(new { ok = false, error = "兑换记录不存在" }, statusCode: 404);
    var camp = db.GetCampaignById(red.CampaignId);
    if (camp is null) return Results.Json(new { ok = false, error = "原活动已删除，无法补发" }, statusCode: 400);

    var errors = new List<string>();
    if (camp.PrivilegeDays > 0)
    {
        db.GrantPrivilegeCard(red.Account, camp.PrivilegeDays, $"CDK补发[{camp.Name}]", additive: true);
        await sched.SyncPrivilegeAccountsNowAsync(ct);
    }
    if (camp.Gold > 0)
    {
        var (ok, d) = await proxy.MailGoldAsync(red.Account, red.CharacterName, camp.Gold, $"CDK补发[{camp.Name}]", ct);
        if (!ok) errors.Add("金币:" + d);
    }
    if (camp.Cera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(red.Account, red.CharacterName, "cera", camp.Cera, ct);
        if (!ok) errors.Add("点券:" + d);
    }
    if (camp.TokenCera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(red.Account, red.CharacterName, "token-cera", camp.TokenCera, ct);
        if (!ok) errors.Add("代币券:" + d);
    }
    try
    {
        var items = JsonSerializer.Deserialize<CdkItemSpec[]>(camp.ItemsJson, OpsControlOptions.Json) ?? [];
        foreach (var item in items)
        {
            if (item.ItemId <= 0 || item.Count <= 0) continue;
            var (ok, d) = await proxy.MailItemAsync(red.Account, red.CharacterName, item.ItemId, item.Count, item.Upgrade, item.Refine, ct);
            if (!ok) errors.Add($"道具{item.ItemId}:" + d);
        }
    }
    catch (Exception ex) { errors.Add("道具解析:" + ex.Message); }

    bool allOk = errors.Count == 0;
    db.UpdateRedemptionStatus(red.Id, allOk ? "delivered" : "partial_failed", allOk ? "GM补发成功" : string.Join("; ", errors));
    db.AppendAudit(admin, "cdk-retry-mail", $"{red.Account}/{red.CharacterName}", $"redemption={red.Id}, ok={allOk}", allOk);
    return Results.Json(new { ok = allOk, message = allOk ? "补发成功！" : "补发部分异常: " + string.Join("; ", errors) });
});
app.MapPost("/api/admin/cdks/{id:long}/toggle", (HttpContext ctx, long id, ToggleReq req) =>
{
    db.ToggleCampaign(id, !req.Disabled);
    db.AppendAudit((string)ctx.Items["admin"]!, "toggle-cdk", id.ToString(), $"enabled={!req.Disabled}", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/bans", () => Results.Json(new { ok = true, bans = db.ListBans() }));
app.MapPost("/api/admin/bans", async (HttpContext ctx, CreateBanReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    long? exp = req.DurationHours is > 0 ? DateTimeOffset.UtcNow.AddHours(req.DurationHours.Value).ToUnixTimeSeconds() : null;
    long id = db.AddBan(req.TargetType ?? "account", req.TargetValue ?? "", req.Reason ?? "", exp, admin);
    // 如果是账号封禁，同时通知 DfoServer 断开在线连接
    if (string.Equals(req.TargetType, "account", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(req.TargetValue))
    {
        await proxy.PostJsonAsync("/api/disconnect", new { account = req.TargetValue.Trim(), confirm = true }, ct);
    }
    db.AppendAudit(admin, "add-ban", $"{req.TargetType}:{req.TargetValue}", req.Reason ?? "", true);
    return Results.Json(new { ok = true, id });
});
app.MapPost("/api/admin/bans/{id:long}/revoke", (HttpContext ctx, long id) =>
{
    db.RevokeBan(id);
    db.AppendAudit((string)ctx.Items["admin"]!, "revoke-ban", id.ToString(), "revoked", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/privilege", () => Results.Json(new { ok = true, accounts = db.ListPrivilegeAccounts() }));
app.MapPost("/api/admin/privilege/grant", async (HttpContext ctx, GrantPrivilegeReq req, ActivitySchedulerService sched, CancellationToken ct) =>
{
    db.GrantPrivilegeCard(req.Account ?? "", req.Days, req.Note ?? "");
    await sched.SyncPrivilegeAccountsNowAsync(ct);
    db.AppendAudit((string)ctx.Items["admin"]!, "grant-privilege", req.Account ?? "", $"days={req.Days?.ToString() ?? "perm"}", true);
    return Results.Json(new { ok = true });
});
app.MapPost("/api/admin/privilege/revoke", async (HttpContext ctx, RevokePrivilegeReq req, ActivitySchedulerService sched, CancellationToken ct) =>
{
    db.RevokePrivilegeCard(req.Account ?? "");
    await sched.SyncPrivilegeAccountsNowAsync(ct);
    db.AppendAudit((string)ctx.Items["admin"]!, "revoke-privilege", req.Account ?? "", "revoked", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/abyss-ranking", (string? week) =>
    Results.Json(new { ok = true, weeks = db.ListAbyssWeeks(), currentWeek = week ?? OpsDatabase.CurrentIsoWeekUtc8(), rows = db.QueryAbyssRanking(week, 100) }));

app.MapGet("/api/admin/power-ranking", async (DfoGmProxy proxy, GmWorkbenchService gmSvc, int? limit, CancellationToken ct) =>
{
    var (enabled, banned) = gmSvc.GetCombatRankingPolicy();
    var (_, status, body) = await proxy.GetRawAsync($"/api/rankings/power?limit={Math.Clamp(limit ?? 100, 1, 200)}", ct);
    if (status >= 400) return RawJson(status, body);
    try
    {
        using var doc = JsonDocument.Parse(body);
        var list = new List<object>();
        if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            int rank = 0;
            foreach (var el in arr.EnumerateArray())
            {
                string cname = el.TryGetProperty("characterName", out var cn) ? (cn.GetString() ?? "") : "";
                bool isBanned = banned.Contains(cname);
                rank++;
                list.Add(new
                {
                    rank,
                    characterName = cname,
                    account = el.TryGetProperty("account", out var ap) ? ap.GetString() : "",
                    profession = el.TryGetProperty("profession", out var pp) ? pp.GetString() : "",
                    level = el.TryGetProperty("level", out var lp) ? lp.GetInt32() : 0,
                    power = el.TryGetProperty("power", out var pw) ? pw.GetInt32() : 0,
                    online = el.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True,
                    bannedFromRank = isBanned
                });
            }
        }
        return Results.Json(new { ok = true, enabled, data = list }, OpsControlOptions.Json);
    }
    catch
    {
        return RawJson(status, body);
    }
});

// =========================================================================
// 4B. GM v51 完整工作台扩展接口（7 大模块 + 16 项设置 100% 实装）
// =========================================================================
app.MapGet("/api/admin/gm-accounts-workspace", async (DfoGmProxy proxy, CancellationToken ct) =>
{
    using var acctDoc = await proxy.GetJsonAsync("/api/accounts-detail", ct);
    using var charDoc = await proxy.GetJsonAsync("/api/characters-all", ct);
    using var onlineDoc = await proxy.GetJsonAsync("/api/online", ct);
    using var profDoc = await proxy.GetJsonAsync("/api/professions", ct);

    var loginMap = db.GetAccountLoginMap();
    var activeBans = db.ListBans(activeOnly: true).Where(b => b.TargetType == "account")
        .Select(b => b.TargetValue).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var privSet = db.GetActivePrivilegeAccountList().ToHashSet(StringComparer.OrdinalIgnoreCase);

    var accounts = new List<object>();
    var ipCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    if (acctDoc is not null && acctDoc.RootElement.ValueKind == JsonValueKind.Array)
    {
        foreach (var el in acctDoc.RootElement.EnumerateArray())
        {
            string acct = el.GetProperty("account").GetString() ?? "";
            string ip = loginMap.TryGetValue(acct, out var li) ? li.LastIp : "";
            if (!string.IsNullOrEmpty(ip)) ipCounts[ip] = ipCounts.GetValueOrDefault(ip) + 1;
        }
        foreach (var el in acctDoc.RootElement.EnumerateArray())
        {
            string acct = el.GetProperty("account").GetString() ?? "";
            loginMap.TryGetValue(acct, out var li);
            string ip = li?.LastIp ?? "";
            accounts.Add(new
            {
                account = acct,
                disabled = el.GetProperty("disabled").GetBoolean(),
                revision = el.GetProperty("revision").GetInt64(),
                characters = el.GetProperty("characters").GetInt32(),
                cera = el.GetProperty("cera").GetInt32(),
                tokenCera = el.GetProperty("tokenCera").GetInt32(),
                online = el.GetProperty("online").GetBoolean(),
                lastIp = ip,
                lastLoginAt = li?.LastLoginAt ?? 0,
                sameIpCount = string.IsNullOrEmpty(ip) ? 0 : ipCounts.GetValueOrDefault(ip),
                banned = activeBans.Contains(acct),
                hasPrivilege = privSet.Contains(acct)
            });
        }
    }

    JsonElement charactersEl = charDoc is not null ? charDoc.RootElement.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
    JsonElement professionsEl = profDoc is not null && profDoc.RootElement.TryGetProperty("data", out var pd) ? pd.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
    int onlineCount = onlineDoc is not null && onlineDoc.RootElement.ValueKind == JsonValueKind.Array ? onlineDoc.RootElement.GetArrayLength() : 0;
    int totalChars = charactersEl.ValueKind == JsonValueKind.Array ? charactersEl.GetArrayLength() : 0;

    return Results.Json(new
    {
        ok = true,
        stats = new
        {
            todayRegistrations = db.CountTodayRegistrations(),
            onlineAccounts = onlineCount,
            totalAccounts = accounts.Count,
            totalCharacters = totalChars
        },
        accounts,
        characters = charactersEl,
        professions = professionsEl
    });
});

app.MapPost("/api/admin/mail/batch", async (HttpContext ctx, AdminBatchMailReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var items = req.Items ?? [];
    if (items.Length > 20) return Results.Json(new { ok = false, error = "单次最多 20 件附件" }, statusCode: 400);
    if (req.Gold == 0 && items.Length == 0) return Results.Json(new { ok = false, error = "请至少填写金币或添加 1 件附件" }, statusCode: 400);

    var targets = req.Targets ?? [];
    if (!req.OnlineOnly && targets.Length == 0)
        return Results.Json(new { ok = false, error = "请至少选择 1 个目标角色或勾选发在线玩家" }, statusCode: 400);

    string itemsJson = JsonSerializer.Serialize(items, OpsControlOptions.Json);
    string title = string.IsNullOrWhiteSpace(req.Title) ? "管理员礼物" : req.Title.Trim();
    string body = string.IsNullOrWhiteSpace(req.Body) ? "你好勇士，这是为你准备的礼物，祝你游戏愉快！" : req.Body.Trim();

    if (req.OnlineOnly)
    {
        var (ok, detail) = await proxy.PostJsonAsync("/api/mail/batch", new { onlineOnly = true, title, body, gold = req.Gold, items, confirm = true }, ct);
        db.RecordMailHistory(admin, "全部在线角色", title, body, req.Gold, itemsJson, ok ? "OK" : detail);
        db.AppendAudit(admin, "mail-batch-online", "online/*", $"gold={req.Gold}, items={items.Length}, {detail}", ok);
        return Results.Json(new { ok, message = ok ? "已向全部在线玩家发送邮件！" : detail, detail });
    }

    int okCount = 0;
    var errs = new List<string>();
    foreach (var t in targets)
    {
        var (ok, detail) = await proxy.PostJsonAsync("/api/mail/batch", new
        {
            account = t.Account,
            name = t.Name,
            onlineOnly = false,
            title,
            body,
            gold = req.Gold,
            items,
            confirm = true
        }, ct);
        if (ok) okCount++;
        else errs.Add($"{t.Account}/{t.Name}: {detail}");
    }
    string targetSummary = targets.Length == 1 ? $"{targets[0].Account}/{targets[0].Name}" : $"{targets.Length} 个选中角色";
    bool allOk = errs.Count == 0;
    db.RecordMailHistory(admin, targetSummary, title, body, req.Gold, itemsJson, allOk ? $"OK ({okCount}/{targets.Length})" : string.Join("; ", errs));
    db.AppendAudit(admin, "mail-batch", targetSummary, $"ok={okCount}/{targets.Length}, gold={req.Gold}, items={items.Length}", allOk);
    return Results.Json(new { ok = okCount > 0, sent = okCount, total = targets.Length, errors = errs, message = allOk ? $"成功向 {okCount} 个角色发送邮件！" : $"成功 {okCount}/{targets.Length}，失败: {string.Join("; ", errs)}" });
});

app.MapGet("/api/admin/mail-templates", () => Results.Json(new { ok = true, templates = db.ListMailTemplates() }));
app.MapPost("/api/admin/mail-templates", (HttpContext ctx, SaveMailTemplateReq req) =>
{
    string itemsJson = JsonSerializer.Serialize(req.Items ?? [], OpsControlOptions.Json);
    long id = db.SaveMailTemplate(req.Name ?? "未命名模板", req.Title ?? "管理员礼物", req.Body ?? "", req.Gold, itemsJson);
    db.AppendAudit((string)ctx.Items["admin"]!, "save-mail-template", id.ToString(), req.Name ?? "", true);
    return Results.Json(new { ok = true, id });
});
app.MapDelete("/api/admin/mail-templates/{id:long}", (HttpContext ctx, long id) =>
{
    db.DeleteMailTemplate(id);
    db.AppendAudit((string)ctx.Items["admin"]!, "delete-mail-template", id.ToString(), "deleted", true);
    return Results.Json(new { ok = true });
});
app.MapGet("/api/admin/mail-history", (int? limit) => Results.Json(new { ok = true, rows = db.ListMailHistory(limit ?? 150) }));

app.MapGet("/api/admin/activities", () => Results.Json(new { ok = true, schedules = db.ListActivitySchedules(), runs = db.ListActivityRuns(100) }));
app.MapPost("/api/admin/activities", (HttpContext ctx, UpsertActivityReq req) =>
{
    string weekdaysJson = JsonSerializer.Serialize(req.Weekdays ?? [0, 1, 2, 3, 4, 5, 6]);
    string itemsJson = JsonSerializer.Serialize(req.Items ?? [], OpsControlOptions.Json);
    string paramsJson = req.Params is { } p ? p.GetRawText() : "{}";
    long id = db.UpsertActivitySchedule(req.Id, req.Name ?? "定时活动", req.ActivityType ?? "daily_online_mail",
        req.Mode ?? "range", req.StartAt, req.EndAt, weekdaysJson, req.DailyTime ?? "20:00",
        req.Eligibility ?? "per_char_daily_online", req.MailTitle ?? "每日在线奖励", req.MailBody ?? "感谢您的支持，祝您游戏愉快！",
        req.Gold, itemsJson, paramsJson, req.Enabled);
    db.AppendAudit((string)ctx.Items["admin"]!, "save-activity", id.ToString(), $"{req.Name} ({req.ActivityType})", true);
    return Results.Json(new { ok = true, id });
});
app.MapPost("/api/admin/activities/{id:long}/toggle", (HttpContext ctx, long id, ToggleReq req) =>
{
    db.ToggleActivitySchedule(id, !req.Disabled);
    db.AppendAudit((string)ctx.Items["admin"]!, "toggle-activity", id.ToString(), $"enabled={!req.Disabled}", true);
    return Results.Json(new { ok = true });
});
app.MapDelete("/api/admin/activities/{id:long}", (HttpContext ctx, long id) =>
{
    db.DeleteActivitySchedule(id);
    db.AppendAudit((string)ctx.Items["admin"]!, "delete-activity", id.ToString(), "deleted", true);
    return Results.Json(new { ok = true });
});
app.MapGet("/api/admin/activity-runs", (int? limit) => Results.Json(new { ok = true, rows = db.ListActivityRuns(limit ?? 150) }));

app.MapGet("/api/admin/fast-clear-audit", (ServerProcessManager pm, int? limit) =>
    Results.Json(new { ok = true, minClearMs = options.MinClearMs, fastClearAction = options.FastClearAction, lines = pm.ReadFastClearAnomalies(Math.Clamp(limit ?? 200, 10, 500)) }));
app.MapPost("/api/admin/fast-clear-settings", (HttpContext ctx, FastClearSettingsReq req) =>
{
    options.MinClearMs = Math.Clamp(req.MinClearMs, 0, 600000);
    options.FastClearAction = req.FastClearAction is "Reject" ? "Reject" : "Audit";
    options.Save(configPath);
    db.AppendAudit((string)ctx.Items["admin"]!, "fast-clear-settings", "-", $"minClearMs={options.MinClearMs}, action={options.FastClearAction}", true);
    return Results.Json(new { ok = true, minClearMs = options.MinClearMs, fastClearAction = options.FastClearAction, message = "副本核查参数已保存（重启 DfoServer 生效）" });
});

app.MapGet("/api/admin/display-mode", (ServerProcessManager pm) =>
    Results.Json(new { ok = true, mode = pm.GetCurrentDisplayMode() }));
app.MapPost("/api/admin/display-mode", (HttpContext ctx, DisplayModeReq req, ServerProcessManager pm) =>
{
    var (ok, msg) = pm.SwitchDisplayMode(req.Mode ?? "wide");
    db.AppendAudit((string)ctx.Items["admin"]!, "switch-display-mode", req.Mode ?? "", msg, ok);
    return Results.Json(new { ok, message = msg, mode = pm.GetCurrentDisplayMode() });
});

app.MapPost("/api/admin/wipe-server", async (HttpContext ctx, WipeServerReq req, ServerProcessManager pm, SqliteBackupService bk) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!string.Equals(req.ConfirmPhrase?.Trim(), "确认删档", StringComparison.Ordinal))
        return Results.Json(new { ok = false, error = "请输入精确确认口令：确认删档" }, statusCode: 400);
    var (bkOk, bkMsg, bkFile) = bk.RunHotBackupNow("pre_wipe");
    if (!bkOk) return Results.Json(new { ok = false, error = "删档前自动备份失败，已中止删档: " + bkMsg }, statusCode: 500);

    if (pm.IsManagedRunning) await pm.StopGracefulAsync();
    string gameDb = Path.Combine(Path.GetFullPath(options.GameDataDir), "game.db");
    if (File.Exists(gameDb))
    {
        string stamp = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd_HHmmss");
        File.Move(gameDb, Path.Combine(Path.GetFullPath(options.GameDataDir), $"game.wiped_{stamp}.db"));
        foreach (string ext in new[] { "-wal", "-shm" })
            if (File.Exists(gameDb + ext)) File.Delete(gameDb + ext);
    }
    var (startOk, startMsg) = pm.Start();
    db.AppendAudit(admin, "wipe-server", "game.db", $"backup={bkFile}, restart={startOk}", startOk);
    return Results.Json(new { ok = startOk, backupFile = bkFile, message = $"已完成删档前热备（{bkFile}）并重建全新存档！{startMsg}" });
});

app.MapGet("/api/admin/updates", (UpdateManifestService upd) => Results.Json(new { ok = true, manifest = upd.Current }));
app.MapPost("/api/admin/updates/refresh", (HttpContext ctx, UpdateManifestService upd) =>
{
    var m = upd.Refresh();
    db.AppendAudit((string)ctx.Items["admin"]!, "refresh-update-manifest", m.Version, $"files={m.Files.Length}", true);
    return Results.Json(new { ok = true, manifest = m });
});

app.MapGet("/api/admin/audit", (int? limit) => Results.Json(new { ok = true, rows = db.ListAudit(limit ?? 200) }));

// =========================================================================
// 4C. GM v51 全功能对齐接口（踢全服 / 批量解锁 / 全服邮箱管理 / 16 域配置 / 副本逐局核查 / 分类操作记录）
// =========================================================================
app.MapPost("/api/admin/gm-kick-all", async (HttpContext ctx, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    using var onlineDoc = await proxy.GetJsonAsync("/api/online", ct);
    if (onlineDoc is null || onlineDoc.RootElement.ValueKind != JsonValueKind.Array)
        return Results.Json(new { ok = false, error = "服务端未运行或无法读取在线列表" }, statusCode: 503);

    var accounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var row in onlineDoc.RootElement.EnumerateArray())
        if (row.TryGetProperty("account", out var ap) && ap.GetString() is { Length: > 0 } a) accounts.Add(a);

    int kicked = 0;
    foreach (string acct in accounts)
    {
        var (ok, _) = await proxy.PostJsonAsync("/api/disconnect", new { account = acct, confirm = true }, ct);
        if (ok) kicked++;
    }
    db.AppendAudit(admin, "kick-all", "online/*", $"kicked={kicked}/{accounts.Count}", true);
    return Results.Json(new { ok = true, kicked, total = accounts.Count, message = $"已断开 {kicked}/{accounts.Count} 个在线账号连接" });
});

app.MapPost("/api/admin/gm-unlock-batch", async (HttpContext ctx, BatchUnlockReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var targets = req.Targets ?? [];
    if (targets.Length == 0 || targets.Length > 200)
        return Results.Json(new { ok = false, error = "请选择 1–200 个目标角色" }, statusCode: 400);

    int flags = req.Flags is > 0 and <= 255 && (req.Flags & ~19) == 0 ? req.Flags : 19;
    var results = new List<object>(targets.Length);
    int succeeded = 0;
    foreach (var t in targets)
    {
        var (ok, detail) = await proxy.PostJsonAsync("/api/equip-slots", new
        {
            account = t.Account,
            name = t.Name,
            flags,
            returnFirst = req.ReturnFirst,
            confirm = true
        }, ct);
        if (ok) succeeded++;
        results.Add(new { account = t.Account, name = t.Name, ok, detail });
    }
    db.AppendAudit(admin, "batch-unlock-equip-slots", $"{targets.Length} chars", $"flags={flags}, ok={succeeded}/{targets.Length}", succeeded > 0);
    return Results.Json(new { ok = true, succeeded, total = targets.Length, results });
});

app.MapGet("/api/admin/gm-mailbox/query", async (
    GmWorkbenchService gmSvc, string? account, string? character, string? q, uint? mailId, int? itemId, string? claimed, int? days, int? limit, CancellationToken ct) =>
{
    var res = await gmSvc.QueryServerMailboxesAsync(account, character, q, mailId, itemId, claimed ?? "all", days ?? 7, limit ?? 200, ct);
    return Results.Json(res, OpsControlOptions.Json);
});

app.MapPost("/api/admin/gm-mailbox/delete", async (HttpContext ctx, MailboxDeleteReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var entries = req.Entries ?? [];
    if (entries.Length == 0) return Results.Json(new { ok = false, error = "请选择至少 1 封邮件" }, statusCode: 400);

    int deleted = 0;
    var errs = new List<string>();
    foreach (var grp in entries.GroupBy(e => (e.Account, e.CharacterName)))
    {
        uint[] ids = grp.Select(x => x.MailId).Distinct().ToArray();
        for (int i = 0; i < ids.Length; i += 20)
        {
            uint[] batch = ids.Skip(i).Take(20).ToArray();
            var (ok, detail) = await proxy.PostJsonAsync("/api/mails/delete", new
            {
                account = grp.Key.Account,
                name = grp.Key.CharacterName,
                ids = batch,
                all = false,
                returnFirst = true,
                force = true,
                confirm = true
            }, ct);
            if (ok) deleted += batch.Length;
            else errs.Add($"{grp.Key.CharacterName}: {detail}");
        }
    }
    db.AppendAudit(admin, "mailbox-delete", $"{entries.Length} mails", $"deleted={deleted}, errs={errs.Count}", errs.Count == 0);
    return Results.Json(new { ok = deleted > 0 || errs.Count == 0, deleted, errors = errs, message = errs.Count == 0 ? $"已删除 {deleted} 封邮件" : $"已删除 {deleted} 封，失败: {string.Join("; ", errs)}" });
});

app.MapPost("/api/admin/gm-mailbox/claim", async (HttpContext ctx, MailboxClaimReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, detail) = await proxy.PostJsonAsync("/api/mails/claim", new
    {
        account = req.Account,
        name = req.CharacterName,
        characterId = req.CharacterId,
        ids = req.All ? null : req.MailIds,
        all = req.All,
        returnFirst = true,
        confirm = true
    }, ct);
    db.AppendAudit(admin, "mailbox-claim", $"{req.Account}/{req.CharacterName}", ok ? "OK" : detail, ok);
    return Results.Json(new { ok, message = ok ? "已代为领取邮件附件" : detail });
});

app.MapPost("/api/admin/gm-mailbox/clear-unclaimed", async (HttpContext ctx, WipeServerReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!string.Equals(req.ConfirmPhrase?.Trim(), "清空未领邮件", StringComparison.Ordinal))
        return Results.Json(new { ok = false, error = "请输入精确确认口令：清空未领邮件" }, statusCode: 400);

    using var charsDoc = await proxy.GetJsonAsync("/api/characters-all", ct);
    if (charsDoc is null || charsDoc.RootElement.ValueKind != JsonValueKind.Array)
        return Results.Json(new { ok = false, error = "服务端未运行" }, statusCode: 503);

    int clearedChars = 0;
    foreach (var el in charsDoc.RootElement.EnumerateArray())
    {
        string acct = el.TryGetProperty("account", out var ap) ? ap.GetString() ?? "" : "";
        string name = el.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(acct) || string.IsNullOrWhiteSpace(name)) continue;
        var (ok, _) = await proxy.PostJsonAsync("/api/mails/delete", new
        {
            account = acct,
            name,
            all = true,
            returnFirst = true,
            force = true,
            confirm = true
        }, ct);
        if (ok) clearedChars++;
    }
    db.AppendAudit(admin, "mailbox-clear-all-unclaimed", "all/*", $"chars={clearedChars}", true);
    return Results.Json(new { ok = true, clearedChars, message = $"已对 {clearedChars} 个角色执行未领取邮件清理" });
});

app.MapGet("/api/admin/gm-ext/domains/{domain}", (string domain, GmWorkbenchService gmSvc) =>
{
    var env = gmSvc.GetDomain(domain);
    return Results.Json(new { ok = true, domain, revision = env.Revision, updatedBy = env.UpdatedBy, updatedAt = env.UpdatedAt, content = env.Content }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/gm-ext/domains/{domain}", (HttpContext ctx, string domain, SaveDomainReq req, GmWorkbenchService gmSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, err, saved) = gmSvc.SaveDomain(domain, req.ExpectedRevision, req.Content, admin);
    if (!ok || saved is null) return Results.Json(new { ok = false, error = err, current = saved }, statusCode: 409);
    db.AppendAudit(admin, "save-domain:" + domain, domain, $"rev={saved.Revision}", true);
    return Results.Json(new { ok = true, domain, revision = saved.Revision, updatedBy = saved.UpdatedBy, updatedAt = saved.UpdatedAt, content = saved.Content }, OpsControlOptions.Json);
});

app.MapGet("/api/admin/gm-ext/dlls/defaults", () =>
    Results.Json(new { ok = true, items = GmWorkbenchService.GetDefaultDllEntries() }, OpsControlOptions.Json));

app.MapPost("/api/admin/gm-ext/server-name", (HttpContext ctx, ServerNameReq req) =>
{
    string admin = (string)ctx.Items["admin"]!;
    string name = string.IsNullOrWhiteSpace(req.ServerName) ? "轮回 95融合服" : req.ServerName.Trim();
    if (name.Length > 32) return Results.Json(new { ok = false, error = "服务器名称最多 32 个字符" }, statusCode: 400);
    options.ServerName = name;
    options.Save(configPath);
    db.AppendAudit(admin, "save-server-name", "serverName", name, true);
    return Results.Json(new { ok = true, serverName = options.ServerName, message = "服务器名称已更新并立即同步" });
});

app.MapGet("/api/admin/dungeon-runs", (ServerProcessManager pm, GmWorkbenchService gmSvc, string? character, string? q, string? reviewStatus, int? limit) =>
{
    string[] rawLines = pm.ReadFastClearAnomalies(Math.Clamp(limit ?? 200, 10, 500));
    var reviews = db.GetAllDungeonReviews();
    var rulesEnv = gmSvc.GetDomain("dungeon-review-rules");
    int freqWindow = rulesEnv.Content.TryGetProperty("freqWindowMinutes", out var fw) && fw.TryGetInt32(out int fwi) ? fwi : 10;
    int freqMax = rulesEnv.Content.TryGetProperty("freqMaxRuns", out var fm) && fm.TryGetInt32(out int fmi) ? fmi : 25;

    var rows = new List<object>();
    for (int i = 0; i < rawLines.Length; i++)
    {
        string line = rawLines[i];
        string runKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(line)))[..16].ToLowerInvariant();
        reviews.TryGetValue(runKey, out var rev);
        string st = rev?.Status ?? "pending";
        if (!string.IsNullOrWhiteSpace(character) && !line.Contains(character.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
        if (!string.IsNullOrWhiteSpace(q) && !line.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
        if (!string.IsNullOrWhiteSpace(reviewStatus) && reviewStatus != "all" && st != reviewStatus) continue;

        string parsedTime = "", parsedChar = "-", parsedDungeon = "-", parsedElapsed = "-", parsedAction = "Audit";
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("ts", out var ts)) parsedTime = ts.ToString();
            else if (root.TryGetProperty("time", out var tm)) parsedTime = tm.ToString();
            if (root.TryGetProperty("character", out var ch)) parsedChar = ch.ToString();
            else if (root.TryGetProperty("name", out var nm)) parsedChar = nm.ToString();
            if (root.TryGetProperty("dungeonId", out var dg)) parsedDungeon = "#" + dg.ToString();
            else if (root.TryGetProperty("dungeon", out var dgn)) parsedDungeon = dgn.ToString();
            if (root.TryGetProperty("elapsedMs", out var em)) parsedElapsed = em.ToString() + " ms";
            if (root.TryGetProperty("action", out var ac)) parsedAction = ac.ToString();
        }
        catch { }

        rows.Add(new
        {
            id = runKey,
            index = i + 1,
            time = parsedTime,
            character = parsedChar,
            dungeon = parsedDungeon,
            elapsed = parsedElapsed,
            action = parsedAction,
            raw = line,
            reviewStatus = st,
            note = rev?.Note ?? "",
            reviewer = rev?.Reviewer ?? "",
            revision = rev?.Revision ?? 0,
            updatedAt = rev?.UpdatedAt ?? 0
        });
    }

    return Results.Json(new
    {
        ok = true,
        rules = new { minClearMs = options.MinClearMs, fastClearAction = options.FastClearAction, freqWindowMinutes = freqWindow, freqMaxRuns = freqMax },
        items = rows,
        total = rows.Count
    }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/dungeon-runs/review", (HttpContext ctx, DungeonReviewReq req) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (string.IsNullOrWhiteSpace(req.RunKey)) return Results.Json(new { ok = false, error = "缺少记录标识" }, statusCode: 400);
    string status = req.Status is "normal" or "watch" or "confirmed" or "pending" ? req.Status : "normal";
    var saved = db.UpsertDungeonReview(req.RunKey.Trim(), status, req.Note ?? "", admin);
    db.AppendAudit(admin, "dungeon-run-review", req.RunKey, $"status={status}, note={req.Note}", true);
    return Results.Json(new { ok = true, review = saved }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/dungeon-runs/rules", (HttpContext ctx, DungeonRulesReq req, GmWorkbenchService gmSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    options.MinClearMs = Math.Clamp(req.MinClearMs, 0, 600000);
    options.FastClearAction = req.FastClearAction is "Reject" ? "Reject" : "Audit";
    options.Save(configPath);
    var freqPayload = JsonSerializer.SerializeToElement(new
    {
        freqWindowMinutes = Math.Clamp(req.FreqWindowMinutes, 0, 1440),
        freqMaxRuns = Math.Clamp(req.FreqMaxRuns, 0, 10000)
    }, OpsControlOptions.Json);
    gmSvc.SaveDomain("dungeon-review-rules", null, freqPayload, admin);
    db.AppendAudit(admin, "dungeon-review-rules", "-", $"minClearMs={options.MinClearMs}, action={options.FastClearAction}, freq={req.FreqMaxRuns}/{req.FreqWindowMinutes}m", true);
    return Results.Json(new { ok = true, message = "副本异常检测规则已保存" });
});

app.MapGet("/api/admin/gm-operation-records", (string? category, string? account, string? q, long? since, long? until, string? ok, int? page, int? pageSize) =>
{
    bool? okFilter = ok is "1" or "true" ? true : ok is "0" or "false" ? false : null;
    var (rows, total) = db.QueryAuditRecords(category, account, q, since, until, okFilter, page ?? 1, pageSize ?? 50);
    return Results.Json(new { ok = true, rows, total, page = Math.Max(1, page ?? 1), pageSize = Math.Clamp(pageSize ?? 50, 10, 200) }, OpsControlOptions.Json);
});

// =========================================================================
// 5. Public Player & Windows Launcher Gateway (/api/public/*)
// =========================================================================
app.MapGet("/api/public/server-info", async (DfoGmProxy proxy, UpdateManifestService upd, GmWorkbenchService gmSvc, FruitMachineService fruitSvc, CancellationToken ct) =>
{
    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    probeCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
    var (reachable, _, statusJson) = await proxy.GetRawAsync("/api/status", probeCts.Token);
    int online = 0;
    if (reachable)
    {
        try
        {
            using var doc = JsonDocument.Parse(statusJson);
            if (doc.RootElement.TryGetProperty("online", out var on)) online = on.GetInt32();
        }
        catch { }
    }
    bool dragonRobeEnabled = true;
    if (reachable)
    {
        using var rulesDoc = await proxy.GetJsonAsync("/api/configurations/ops-rules", ct);
        if (rulesDoc is not null && rulesDoc.RootElement.TryGetProperty("data", out var rd) &&
            rd.TryGetProperty("configuration", out var rc) &&
            rc.TryGetProperty("serverSettings", out var ss) &&
            ss.TryGetProperty("dragonRobeEffectsEnabled", out var dre))
        {
            dragonRobeEnabled = dre.GetBoolean();
        }
    }
    var policy = db.GetRegisterPolicy();
    return Results.Json(new
    {
        ok = true,
        serverName = options.ServerName,
        online = reachable,
        onlinePlayers = online,
        gameIp = options.PublicGameIp,
        channelPort = options.ChannelPort,
        dragonRobeEffectsEnabled = dragonRobeEnabled,
        fruitMachineEnabled = fruitSvc.IsEnabled(),
        serverTime = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm"),
        registrationMode = policy.Mode,
        registerBonus = new { enabled = policy.BonusEnabled, points = policy.BonusPoints, currency = policy.BonusCurrency },
        clientVersion = options.ClientVersion,
        updateFileCount = upd.Current.Files.Length,
        launcherLinks = gmSvc.GetLauncherLinks(),
        notices = db.ListNotices().Take(12)
    });
});

app.MapPost("/api/public/register", async (HttpContext ctx, PublicRegisterReq req, DfoGmProxy proxy, PublicRateLimiter rateLimiter, CancellationToken ct) =>
{
    string ip = ClientIp(ctx);
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string pwd = req.Password ?? "";
    if (!accountRegex.IsMatch(acct)) return Results.Json(new { ok = false, error = "账号须为 3–30 位字母/数字/下划线" }, statusCode: 400);
    if (pwd.Length is < 6 or > 64) return Results.Json(new { ok = false, error = "密码长度须为 6–64 位" }, statusCode: 400);

    if (db.FindActiveBanReason("ip", ip) is { } ipBan)
        return Results.Json(new { ok = false, error = "当前 IP 已被限制注册: " + ipBan }, statusCode: 403);
    if (!rateLimiter.TryConsume("reg-ip:" + ip, 10, TimeSpan.FromMinutes(10)))
        return Results.Json(new { ok = false, error = "注册请求过于频繁，请稍后再试" }, statusCode: 429);

    var policy = db.GetRegisterPolicy();
    if (policy.Mode == "closed") return Results.Json(new { ok = false, error = "当前已关闭新账号注册" }, statusCode: 403);
    if (policy.MaxPerIp > 0 && db.CountRegistrationsByIp(ip) >= policy.MaxPerIp)
        return Results.Json(new { ok = false, error = $"同一 IP 最多允许注册 {policy.MaxPerIp} 个账号" }, statusCode: 403);

    InviteCodeRow? usedInvite = null;
    if (policy.Mode == "invite" || !string.IsNullOrWhiteSpace(req.InviteCode))
    {
        if (string.IsNullOrWhiteSpace(req.InviteCode))
            return Results.Json(new { ok = false, error = "当前服务器需要填写邀请码方可注册" }, statusCode: 400);
        if (!db.TryValidateAndConsumeInvite(req.InviteCode, acct, ip, out usedInvite, out string invErr))
            return Results.Json(new { ok = false, error = invErr }, statusCode: 400);
    }

    var (regOk, regDetail) = await proxy.RegisterAccountAsync(acct, pwd, ct);
    if (!regOk)
    {
        if (usedInvite is not null) db.ReleaseConsumedInvite(usedInvite.Code);
        return Results.Json(new { ok = false, error = "注册失败: " + regDetail }, statusCode: 400);
    }

    db.RecordRegistration(acct, ip, usedInvite?.Code, policy);
    db.AppendAudit("public", "player-register", acct, $"ip={ip}, invite={usedInvite?.Code ?? "-"}", true);
    return Results.Json(new
    {
        ok = true,
        account = acct,
        credential = Md5HexLower(pwd),
        registerBonusPending = policy.BonusEnabled && policy.BonusPoints > 0,
        bonusPoints = policy.BonusPoints,
        message = policy.BonusEnabled ? $"注册成功！创建角色后可在登录器一键领取 {policy.BonusPoints} 点券新手礼。" : "注册成功！"
    });
});

app.MapPost("/api/public/login", async (HttpContext ctx, PublicLoginReq req, DfoGmProxy proxy, PublicRateLimiter rateLimiter, CancellationToken ct) =>
{
    string ip = ClientIp(ctx);
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string pwd = req.Password ?? "";
    if (!accountRegex.IsMatch(acct) || string.IsNullOrEmpty(pwd))
        return Results.Json(new { ok = false, error = "请输入有效账号和密码" }, statusCode: 400);

    if (db.FindActiveBanReason("ip", ip) is { } ipBan)
        return Results.Json(new { ok = false, error = "当前 IP 已被封禁: " + ipBan }, statusCode: 403);
    if (db.FindActiveBanReason("account", acct) is { } acctBan)
        return Results.Json(new { ok = false, error = "该账号已被封禁: " + acctBan }, statusCode: 403);

    var loginWindow = TimeSpan.FromMinutes(5);
    if (rateLimiter.IsRateLimited("login-ip:" + ip, 12, loginWindow) ||
        rateLimiter.IsRateLimited("login-acct:" + acct, 12, loginWindow))
        return Results.Json(new { ok = false, error = "登录尝试过于频繁，请 5 分钟后再试" }, statusCode: 429);

    // 通过 DfoServer 原生 PBKDF2-SHA256 严格验证账号与密码
    var (verifyOk, verifyDetail) = await proxy.VerifyAccountAsync(acct, pwd, ct);
    if (!verifyOk)
    {
        bool unavailable = verifyDetail.Contains("未运行");
        if (!unavailable)
        {
            rateLimiter.RecordHit("login-ip:" + ip, loginWindow);
            rateLimiter.RecordHit("login-acct:" + acct, loginWindow);
        }
        int code = unavailable ? 503 : 401;
        return Results.Json(new { ok = false, error = verifyDetail }, statusCode: code);
    }
    rateLimiter.Clear("login-acct:" + acct);

    db.RecordAccountLogin(acct, ip);

    // 获取该账号角色列表供登录器福利/CDK/特权领取使用
    var chars = new List<string>();
    using var charDoc = await proxy.GetJsonAsync($"/api/accounts/{Uri.EscapeDataString(acct)}/characters", ct);
    if (charDoc is not null && charDoc.RootElement.ValueKind == JsonValueKind.Array)
    {
        foreach (var ch in charDoc.RootElement.EnumerateArray())
            if (ch.TryGetProperty("name", out var n) && n.GetString() is { } cn) chars.Add(cn);
    }

    var bonus = db.GetRegisterBonus(acct);
    string playerToken = IssuePlayerToken(acct);
    return Results.Json(new
    {
        ok = true,
        account = acct,
        credential = Md5HexLower(pwd),
        playerToken,
        gameIp = options.PublicGameIp,
        channelPort = options.ChannelPort,
        characters = chars,
        hasPrivilegeCard = db.HasActivePrivilegeCard(acct),
        privilegeClaimedToday = db.HasClaimedPrivilegeToday(acct),
        registerBonus = bonus is { } b ? new { status = b.Status, points = b.Points, currency = b.Currency } : null
    });
});

async Task<(bool Ok, string Message)> ExecuteRedeemCdkCoreAsync(
    string acct, string chName, string code, DfoGmProxy proxy, ActivitySchedulerService sched, CancellationToken ct)
{
    if (!db.TryReserveRedemption(code, acct, chName, out var campaign, out long redemptionId, out string err) || campaign is null)
        return (false, err);

    var errors = new List<string>();
    var summary = new List<string>();
    if (campaign.PrivilegeDays > 0)
    {
        db.GrantPrivilegeCard(acct, campaign.PrivilegeDays, $"CDK兑换[{campaign.Name}]", additive: true);
        await sched.SyncPrivilegeAccountsNowAsync(ct);
        summary.Add($"特权卡 +{campaign.PrivilegeDays} 天");
    }
    if (campaign.Gold > 0)
    {
        var (ok, d) = await proxy.MailGoldAsync(acct, chName, campaign.Gold, $"CDK兑换[{campaign.Name}]", ct);
        if (!ok) errors.Add("金币:" + d); else summary.Add($"金币 {campaign.Gold:N0}");
    }
    if (campaign.Cera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(acct, chName, "cera", campaign.Cera, ct);
        if (!ok) errors.Add("点券:" + d); else summary.Add($"点券 {campaign.Cera:N0}");
    }
    if (campaign.TokenCera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(acct, chName, "token-cera", campaign.TokenCera, ct);
        if (!ok) errors.Add("代币券:" + d); else summary.Add($"代币券 {campaign.TokenCera:N0}");
    }
    try
    {
        var items = JsonSerializer.Deserialize<CdkItemSpec[]>(campaign.ItemsJson, OpsControlOptions.Json) ?? [];
        int itemOk = 0;
        foreach (var item in items)
        {
            if (item.ItemId <= 0 || item.Count <= 0) continue;
            var (ok, d) = await proxy.MailItemAsync(acct, chName, item.ItemId, item.Count, item.Upgrade, item.Refine, ct);
            if (!ok) errors.Add($"道具{item.ItemId}:" + d); else itemOk++;
        }
        if (itemOk > 0) summary.Add($"道具 {itemOk} 项");
    }
    catch (Exception ex) { errors.Add("道具解析:" + ex.Message); }

    bool allOk = errors.Count == 0;
    db.UpdateRedemptionStatus(redemptionId, allOk ? "delivered" : "partial_failed", allOk ? "OK" : string.Join("; ", errors));
    if (allOk)
    {
        var gmSvc = app.Services.GetRequiredService<GmWorkbenchService>();
        if (gmSvc.IsCdkAnnouncementEnabled())
        {
            var env = gmSvc.GetDomain("cdk-announcement");
            string tpl = env.Content.TryGetProperty("template", out var tp) && tp.GetString() is { Length: > 0 } s
                ? s : "【福利播报】恭喜勇士 {character} 成功兑换【{campaign}】礼包！";
            string msg = tpl.Replace("{character}", chName).Replace("{campaign}", campaign.Name).Replace("{account}", acct);
            _ = proxy.BroadcastAsync("all", msg, ct);
        }
    }
    return allOk
        ? (true, $"兑换成功！已发往【{chName}】：{(summary.Count > 0 ? string.Join(" + ", summary) : "活动奖励")}")
        : (false, "部分发放异常: " + string.Join("; ", errors));
}

async Task<(bool Ok, string Message)> ExecuteClaimRegisterBonusCoreAsync(string acct, string chName, DfoGmProxy proxy, CancellationToken ct)
{
    if (!db.TryReserveRegisterBonusClaim(acct, chName, out int pts, out string rawCur))
        return (false, "无待领取的新手注册礼或正在领取中");

    string curKey = rawCur is "token_cera" or "token-cera" ? "token-cera" : "cera";
    var (ok, detail) = await proxy.AddCurrencyAsync(acct, chName, curKey, pts, ct);
    if (!ok)
    {
        db.ReleaseRegisterBonusClaim(acct);
        return (false, "发放失败（请先确保该角色已创建）: " + detail);
    }

    db.CompleteRegisterBonusClaim(acct, chName);
    return (true, $"成功领取 {pts} {(curKey == "cera" ? "点券" : "代币券")} 注册新手礼！");
}

async Task<(bool Ok, string Message)> ExecuteClaimPrivilegeCoreAsync(string acct, string chName, DfoGmProxy proxy, CancellationToken ct)
{
    if (!db.HasActivePrivilegeCard(acct))
        return (false, "当前账号未开通特权卡（可通过 GM 后台或特权 CDK 开通）");
    if (db.HasClaimedPrivilegeToday(acct))
        return (false, "本账号今日（06:00 刷新）已领取过特权每日福利");

    bool enabled = true;
    uint dailyGold = 5_000_000;
    int dailyCera = 5000;
    int dailyTokens = 0;
    var dailyItems = new List<(int ItemId, int Qty)> { (2683400, 5), (2682582, 30), (3326, 100), (15, 5), (1, 10) };
    using (var cfg = await proxy.GetJsonAsync("/api/configurations/ops-rules", ct))
    {
        if (cfg is not null && cfg.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("configuration", out var conf) &&
            conf.TryGetProperty("privilegeCard", out var pc))
        {
            if (pc.TryGetProperty("enabled", out var en)) enabled = en.GetBoolean();
            if (pc.TryGetProperty("dailyGold", out var g)) dailyGold = g.GetUInt32();
            if (pc.TryGetProperty("dailyCera", out var c)) dailyCera = c.GetInt32();
            if (pc.TryGetProperty("dailyTokens", out var tk)) dailyTokens = tk.GetInt32();
            if (pc.TryGetProperty("dailyRewards", out var rw) && rw.ValueKind == JsonValueKind.Array && rw.GetArrayLength() > 0)
            {
                dailyItems.Clear();
                foreach (var el in rw.EnumerateArray())
                    dailyItems.Add((el.GetProperty("itemId").GetInt32(), el.GetProperty("quantity").GetInt32()));
            }
        }
    }
    if (!enabled)
        return (false, "特权卡领取功能当前已暂停（有效期仍正常计时）");

    string itemsJson = JsonSerializer.Serialize(dailyItems.Select(x => new { itemId = x.ItemId, quantity = x.Qty }));
    if (!db.TryReservePrivilegeDailyClaim(acct, chName, dailyGold, dailyCera, itemsJson))
        return (false, "今日特权福利已领取，不可重复领取");

    if (dailyGold > 0) await proxy.MailGoldAsync(acct, chName, dailyGold, "账号特权每日金币福利", ct);
    if (dailyCera > 0) await proxy.AddCurrencyAsync(acct, chName, "cera", dailyCera, ct);
    if (dailyTokens > 0) await proxy.AddCurrencyAsync(acct, chName, "token-cera", dailyTokens, ct);
    foreach (var (itemId, qty) in dailyItems)
        await proxy.MailItemAsync(acct, chName, itemId, qty, 0, 0, ct);

    return (true, $"特权每日福利已发往【{chName}】：金币 {dailyGold:N0} + 点券 {dailyCera:N0}{(dailyTokens > 0 ? $" + 代币券 {dailyTokens:N0}" : "")} + {dailyItems.Count} 项道具！");
}

app.MapPost("/api/public/characters", async (HttpContext ctx, PublicAccountReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    if (!accountRegex.IsMatch(acct))
        return Results.Json(new { ok = false, error = "账号格式无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "登录态已过期，请先重新登录账号" }, statusCode: 401);

    var chars = new List<string>();
    using var charDoc = await proxy.GetJsonAsync($"/api/accounts/{Uri.EscapeDataString(acct)}/characters", ct);
    if (charDoc is not null && charDoc.RootElement.ValueKind == JsonValueKind.Array)
    {
        foreach (var ch in charDoc.RootElement.EnumerateArray())
            if (ch.TryGetProperty("name", out var n) && n.GetString() is { } cn) chars.Add(cn);
    }
    var bonus = db.GetRegisterBonus(acct);
    return Results.Json(new
    {
        ok = true,
        account = acct,
        characters = chars,
        hasPrivilegeCard = db.HasActivePrivilegeCard(acct),
        privilegeClaimedToday = db.HasClaimedPrivilegeToday(acct),
        registerBonus = bonus is { } b ? new { status = b.Status, points = b.Points, currency = b.Currency } : null
    });
});

app.MapPost("/api/public/redeem", async (HttpContext ctx, PublicRedeemReq req, DfoGmProxy proxy, ActivitySchedulerService sched, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    string code = (req.Code ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName) || string.IsNullOrWhiteSpace(code))
        return Results.Json(new { ok = false, error = "请填写账号、角色名和兑换码" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);

    var (ok, msg) = await ExecuteRedeemCdkCoreAsync(acct, chName, code, proxy, sched, ct);
    return Results.Json(ok ? new { ok = true, message = msg } : new { ok = false, error = msg }, statusCode: ok ? 200 : 400);
});

app.MapPost("/api/public/redeem-batch", async (HttpContext ctx, PublicBatchRedeemReq req, DfoGmProxy proxy, ActivitySchedulerService sched, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName))
        return Results.Json(new { ok = false, error = "请先登录账号并选择投放角色" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);

    static string NormalizeFullWidth(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] == '\u3000') chars[i] = ' ';
            else if (chars[i] is >= '\uFF01' and <= '\uFF5E') chars[i] = (char)(chars[i] - 0xFEE0);
        }
        return new string(chars).Trim();
    }

    var rawLines = (req.CodesText ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var uniqueCodes = new List<string>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (string raw in rawLines)
    {
        string line = NormalizeFullWidth(raw);
        if (string.IsNullOrWhiteSpace(line)) continue;
        // 支持 "名称: CODE" / "CDK：CODE" / "[标签] CODE" 格式提取末段有效码；纯口令码整行保留
        int colonIdx = line.LastIndexOf(':');
        if (colonIdx > 0 && colonIdx < line.Length - 1)
        {
            string after = line[(colonIdx + 1)..].Trim();
            if (after.Length >= 2) line = after;
        }
        if (seen.Add(line))
        {
            uniqueCodes.Add(line);
            if (uniqueCodes.Count >= 500) break;
        }
    }
    if (uniqueCodes.Count == 0)
        return Results.Json(new { ok = false, error = "请输入至少一条有效 CDK 或口令码" }, statusCode: 400);

    var results = new List<object>(uniqueCodes.Count);
    int succeeded = 0, failed = 0;
    foreach (string code in uniqueCodes)
    {
        var (ok, msg) = await ExecuteRedeemCdkCoreAsync(acct, chName, code, proxy, sched, ct);
        if (ok) succeeded++; else failed++;
        results.Add(new { code, ok, message = msg });
    }
    return Results.Json(new { ok = succeeded > 0, total = uniqueCodes.Count, succeeded, failed, results });
});

app.MapPost("/api/public/register-bonus/claim", async (HttpContext ctx, PublicClaimReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName))
        return Results.Json(new { ok = false, error = "参数无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);

    var (ok, msg) = await ExecuteClaimRegisterBonusCoreAsync(acct, chName, proxy, ct);
    return Results.Json(ok ? new { ok = true, message = msg } : new { ok = false, error = msg }, statusCode: ok ? 200 : 400);
});

app.MapPost("/api/public/privilege/claim", async (HttpContext ctx, PublicClaimReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName))
        return Results.Json(new { ok = false, error = "参数无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);

    var (ok, msg) = await ExecuteClaimPrivilegeCoreAsync(acct, chName, proxy, ct);
    return Results.Json(ok ? new { ok = true, message = msg } : new { ok = false, error = msg }, statusCode: ok ? 200 : 400);
});

// 玩家龙袍状态查询通道（由原生版本内置城镇按钮每 2 秒轮询，仅传 account + X-Player-Token）
app.MapPost("/api/public/dragon-state", async (HttpContext ctx, PublicAccountReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    if (!accountRegex.IsMatch(acct))
        return Results.Json(new { ok = false, error = "账号格式无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "登录态已过期，请在登录器重新验证账号" }, statusCode: 401);

    using var doc = await proxy.GetJsonAsync($"/api/dragon/state?account={Uri.EscapeDataString(acct)}", ct);
    if (doc is null || !doc.RootElement.TryGetProperty("state", out var stateEl))
        return Results.Json(new { ok = false, error = "无法读取游戏服务端龙袍状态" }, statusCode: 503);

    return Results.Json(new { ok = true, state = stateEl.Clone() });
});

// 玩家登录器与游戏内城镇按钮龙袍操作通道（summon 召唤 / ride 骑乘或变身 / town_battle 战斗形态 / dungeon_battle 进图自动变身 / status）
app.MapPost("/api/public/dragon-action", async (HttpContext ctx, PublicDragonActionReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string action = (req.Action ?? "").Trim().ToLowerInvariant();
    if (!accountRegex.IsMatch(acct) || action is not ("summon" or "ride" or "town_battle" or "dungeon_battle" or "status"))
        return Results.Json(new { ok = false, error = "龙袍请求参数无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "登录态已过期，请在登录器重新验证账号" }, statusCode: 401);

    var (ok, detail) = await proxy.PostJsonAsync("/api/dragon/action", new { account = acct, action }, ct);
    string msg = detail;
    JsonElement? state = null;
    try
    {
        using var doc = JsonDocument.Parse(detail);
        if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } s) msg = s;
        else if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } es) msg = es;
        if (doc.RootElement.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object)
            state = st.Clone();
    }
    catch (JsonException) { }
    return Results.Json(new { ok, message = msg, state }, statusCode: ok ? 200 : 400);
});

// 仅允许本机回环调用（由 DfoServer 聊天指令 /cdk、/特权、/新手礼、/深渊榜、/战力榜 内部触发）
app.MapPost("/api/internal/player-command", async (HttpContext ctx, InternalPlayerCmdReq req, DfoGmProxy proxy, ActivitySchedulerService sched, CancellationToken ct) =>
{
    if (ctx.Connection.RemoteIpAddress is null || !IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress))
        return Results.StatusCode(403);
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    string cmd = (req.Command ?? "").Trim();
    if (string.IsNullOrWhiteSpace(acct) || string.IsNullOrWhiteSpace(chName) || string.IsNullOrWhiteSpace(cmd))
        return Results.Json(new { ok = false, reply = "指令参数无效" });

    if (cmd.StartsWith("/cdk", StringComparison.OrdinalIgnoreCase))
    {
        string code = cmd.Length > 4 ? cmd[4..].Trim() : "";
        if (string.IsNullOrWhiteSpace(code))
            return Results.Json(new { ok = true, reply = "用法：在普通聊天输入 /cdk 您的兑换码或口令码" });
        var (_, msg) = await ExecuteRedeemCdkCoreAsync(acct, chName, code, proxy, sched, ct);
        return Results.Json(new { ok = true, reply = msg });
    }
    if (cmd.Equals("/特权", StringComparison.Ordinal))
    {
        var (_, msg) = await ExecuteClaimPrivilegeCoreAsync(acct, chName, proxy, ct);
        return Results.Json(new { ok = true, reply = msg });
    }
    if (cmd.Equals("/新手礼", StringComparison.Ordinal))
    {
        var (_, msg) = await ExecuteClaimRegisterBonusCoreAsync(acct, chName, proxy, ct);
        return Results.Json(new { ok = true, reply = msg });
    }
    if (cmd.Equals("/深渊榜", StringComparison.Ordinal))
    {
        var rows = db.QueryAbyssRanking(null, 10);
        if (rows.Count == 0) return Results.Json(new { ok = true, reply = "本周暂无深渊史诗出货记录，快去冲击榜首吧！" });
        var lines = new List<string> { $"【本周深渊史诗榜 {OpsDatabase.CurrentIsoWeekUtc8()}】" };
        foreach (var r in rows) lines.Add($"#{r.Rank} {r.CharacterName} - {r.Epics}件（最新:{r.LastItemName}）");
        return Results.Json(new { ok = true, reply = string.Join("\n", lines) });
    }
    if (cmd.Equals("/战力榜", StringComparison.Ordinal))
    {
        using var doc = await proxy.GetJsonAsync("/api/rankings/power?limit=10", ct);
        var lines = new List<string> { "【全服实时战力排行榜 Top10】" };
        if (doc is not null && doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in arr.EnumerateArray())
                lines.Add($"#{r.GetProperty("rank").GetInt32()} {r.GetProperty("characterName").GetString()} ({r.GetProperty("profession").GetString()} Lv.{r.GetProperty("level").GetInt32()}) 战力:{r.GetProperty("power").GetInt32():N0}");
        }
        return Results.Json(new { ok = true, reply = lines.Count > 1 ? string.Join("\n", lines) : "暂无战力排行数据" });
    }
    return Results.Json(new { ok = false, reply = "未知指令，输入 /帮助 查看可用福利指令" });
});

app.MapGet("/api/public/abyss-ranking", (string? week) =>
{
    string wk = string.IsNullOrWhiteSpace(week) ? OpsDatabase.CurrentIsoWeekUtc8() : week.Trim();
    var rows = db.QueryAbyssRanking(wk, 100);
    var (periodStart, periodEnd) = OpsDatabase.GetWeekRangeUtc8(wk);

    static string MaskAccount(string acct)
    {
        if (string.IsNullOrEmpty(acct)) return "***";
        if (acct.Length <= 5) return acct[..Math.Min(2, acct.Length)] + "...";
        return acct[..5] + "...";
    }

    static object[] ToBoard(IEnumerable<AbyssRankingRow> seq) =>
        seq.Take(20).Select((r, idx) => (object)new
        {
            rank = idx + 1,
            characterName = r.CharacterName,
            accountMasked = MaskAccount(r.Account),
            runs = r.Runs,
            epics = r.Epics,
            averageDrop = r.AverageDrop,
            ceraRewarded = r.CeraRewarded,
            lastItemName = r.LastItemName
        }).ToArray();

    var grindBoard = ToBoard(rows.OrderByDescending(r => r.Runs).ThenByDescending(r => r.Epics).ThenBy(r => r.UpdatedAt));
    var luckyBoard = ToBoard(rows.OrderByDescending(r => r.AverageDrop).ThenByDescending(r => r.Epics).ThenBy(r => r.UpdatedAt));
    var unluckyBoard = ToBoard(rows.OrderBy(r => r.AverageDrop).ThenByDescending(r => r.Runs).ThenBy(r => r.UpdatedAt));

    return Results.Json(new
    {
        ok = true,
        weeks = db.ListAbyssWeeks(),
        week = wk,
        periodStart,
        periodEnd,
        syncHint = "统计中 · 实时增量同步",
        rows,
        grindBoard,
        luckyBoard,
        unluckyBoard,
        rewardsInfo = new
        {
            grind = "【肝帝榜每周奖励】按角色深渊次数从高到低排名，每周一 06:00 结算后由 GM 发放深渊通行证与点券大礼包。",
            lucky = "【欧皇榜每周奖励】按平均史诗掉落（史诗件数 ÷ 深渊次数）从高到低排名，每周结算发放欧皇专属奖励。",
            unlucky = "【大黑蛋子榜每周奖励】按平均史诗掉落从低到高排名，慰问非酋勇士发放保底福利与疲劳秘药。"
        }
    });
});

// =========================================================================
// Server Console (DNF95 管理中心) Full Ops APIs
// =========================================================================
app.MapGet("/console", (IWebHostEnvironment env) =>
{
    string path = Path.Combine(env.WebRootPath, "console.html");
    return File.Exists(path) ? Results.File(path, "text/html; charset=utf-8") : Results.NotFound();
});

app.MapGet("/api/admin/console/overview", async (
    DfoGmProxy proxy, ServerProcessManager procMgr, SystemTelemetryService tel, ServerConsoleService consoleSvc, CancellationToken ct) =>
{
    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    probeCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
    var (reachable, _, statusJson) = await proxy.GetRawAsync("/api/status", probeCts.Token);
    int online = 0;
    long? dfoMem = null;
    int? dfoPid = null;
    string? dfoStartedAt = null;
    if (reachable && statusJson is not null)
    {
        try
        {
            using var doc = JsonDocument.Parse(statusJson);
            var r = doc.RootElement;
            if (r.TryGetProperty("online", out var o)) online = o.GetInt32();
            if (r.TryGetProperty("memoryBytes", out var m) && m.ValueKind == JsonValueKind.Number) dfoMem = m.GetInt64();
            if (r.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number) dfoPid = p.GetInt32();
            if (r.TryGetProperty("startedAt", out var s)) dfoStartedAt = s.GetString();
        }
        catch { }
    }

    var chOpenTask = ServerConsoleService.IsLocalPortOpenAsync(options.ChannelPort);
    var gmOpenTask = ServerConsoleService.IsLocalPortOpenAsync(options.GmWebPort);
    var gameOpenTask = ServerConsoleService.IsLocalPortOpenAsync(options.GamePort);
    await Task.WhenAll(chOpenTask, gmOpenTask, gameOpenTask);

    bool gameDbOk = !string.IsNullOrWhiteSpace(options.GameDbPath) && File.Exists(options.GameDbPath);
    long gameDbBytes = gameDbOk ? new FileInfo(options.GameDbPath).Length : 0;
    long opsDbBytes = File.Exists(db.DbPath) ? new FileInfo(db.DbPath).Length : 0;
    var (failedMails, activeCdks, totalCdks) = db.GetAttentionStats();
    var (_, pairingEnabled) = db.GetPairingState();

    string serverState = reachable ? "ready" : (procMgr.IsManagedRunning ? "loading" : "stopped");
    string instanceDir = !string.IsNullOrWhiteSpace(options.DfoServerWorkDir)
        ? Path.GetFullPath(options.DfoServerWorkDir)
        : Path.GetFullPath(options.OpsDataDir);

    return Results.Json(new
    {
        ok = true,
        serverName = options.ServerName,
        instanceId = string.IsNullOrWhiteSpace(options.PublicGameIp) ? "local" : options.PublicGameIp,
        serverState,
        onlinePlayers = online,
        dfoPid,
        dfoMemoryBytes = dfoMem,
        dfoStartedAt,
        refreshedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm:ss"),
        database = new { ok = gameDbOk, engine = "SQLite WAL", gameDbBytes, opsDbBytes },
        license = new
        {
            edition = "永久开源融合版 · v50",
            licenseType = "AGPL-3.0 / 95JP 2.2.7 + 90 融合",
            verifiedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy/MM/dd HH:mm:ss")
        },
        telemetry = new { latest = tel.Latest, samples = tel.GetSamples() },
        health = new
        {
            channelPortOpen = chOpenTask.Result,
            gamePortOpen = gameOpenTask.Result,
            gmPortOpen = gmOpenTask.Result,
            channelPort = options.ChannelPort,
            gamePort = options.GamePort,
            gmWebPort = options.GmWebPort,
            opsListenUrl = options.ListenUrl,
            instanceDir,
            opsPid = Environment.ProcessId
        },
        attention = new { failedMails, activeCdks, totalCdks, pairingEnabled },
        recentUpdates = db.ListUpdateTasks(10),
        pvf = consoleSvc.GetMasterPvfStatus(),
        process = procMgr.GetProcessSummary()
    }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/emergency-stop", (HttpContext ctx, ServerProcessManager procMgr) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, killed) = procMgr.ForceKillAllGameProcesses();
    db.AppendAudit(admin, "emergency-stop", "DfoServer", $"killed={killed}", ok);
    return Results.Json(new { ok, message = msg, killed });
});

app.MapGet("/api/admin/console/pvf-status", (ServerConsoleService consoleSvc) =>
    Results.Json(new { ok = true, pvf = consoleSvc.GetMasterPvfStatus() }, OpsControlOptions.Json));

app.MapPost("/api/admin/console/pvf-replace", async (HttpContext ctx, ServerConsoleService consoleSvc, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!ctx.Request.HasFormContentType)
        return Results.Json(new { ok = false, error = "请使用 multipart/form-data 上传 Script.pvf" }, statusCode: 400);
    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null || file.Length == 0)
        return Results.Json(new { ok = false, error = "请选择有效的 Script.pvf 文件" }, statusCode: 400);
    await using var stream = file.OpenReadStream();
    var (ok, msg, status) = await consoleSvc.ReplaceMasterPvfAsync(stream, admin, ct);
    return Results.Json(new { ok, message = msg, pvf = status }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/update-tasks", (int? limit) =>
    Results.Json(new { ok = true, tasks = db.ListUpdateTasks(limit ?? 50), version = "v50", clientVersion = options.ClientVersion }, OpsControlOptions.Json));

app.MapPost("/api/admin/console/server-update/upload", async (HttpContext ctx, ServerConsoleService consoleSvc, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!ctx.Request.HasFormContentType)
        return Results.Json(new { ok = false, error = "请上传 .tar.gz 或 .zip 服务端更新包" }, statusCode: 400);
    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    string targetVer = form["targetVersion"].ToString();
    if (file is null || file.Length == 0)
        return Results.Json(new { ok = false, error = "请选择服务端更新压缩包" }, statusCode: 400);
    await using var stream = file.OpenReadStream();
    var (ok, msg) = await consoleSvc.ApplyServerBinaryUpdateAsync(stream, file.FileName, targetVer, admin, ct);
    return Results.Json(new { ok, message = msg }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/pvf-release", (ServerConsoleService consoleSvc) =>
{
    var (draft, active) = consoleSvc.GetPvfReleaseState();
    return Results.Json(new { ok = true, draft, active, hasGeneratedZip = consoleSvc.ResolveGeneratedPvfZip() is not null }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/pvf-release/pack", async (HttpContext ctx, PvfPackReq req, ServerConsoleService consoleSvc, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, draft) = await consoleSvc.BuildPvfPackageAsync(req.SourcePvfPath, req.OutputPvfPath, req.SecretKey, admin, ct);
    return Results.Json(new { ok, message = msg, draft }, statusCode: ok ? 200 : 400);
});

app.MapPost("/api/admin/console/pvf-release/draft", (PvfPublishReq req, ServerConsoleService consoleSvc) =>
{
    var draft = consoleSvc.SavePvfDraft(req.Version ?? "", req.UpdateDirectUrl ?? "", req.FullClientUrl ?? "", req.Enabled);
    return Results.Json(new { ok = true, message = "发布草稿已保存至本机", draft }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/pvf-release/publish", (HttpContext ctx, PvfPublishReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, active) = consoleSvc.PublishPvfRelease(req.Version ?? "", req.UpdateDirectUrl ?? "", req.FullClientUrl ?? "", req.Enabled, admin, configPath);
    return Results.Json(new { ok, message = msg, active }, OpsControlOptions.Json);
});

app.MapGet("/api/admin/console/pvf-release/download-zip", (ServerConsoleService consoleSvc) =>
{
    string? path = consoleSvc.ResolveGeneratedPvfZip();
    return path is null ? Results.NotFound() : Results.File(path, "application/zip", Path.GetFileName(path));
});

app.MapGet("/api/admin/console/launcher-release", (ServerConsoleService consoleSvc) =>
    Results.Json(new { ok = true, state = consoleSvc.GetLauncherReleaseState(), check = consoleSvc.GetLauncherCheckState() }, OpsControlOptions.Json));

app.MapPost("/api/admin/console/launcher-release/settings", (HttpContext ctx, LauncherSettingsReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var st = consoleSvc.SaveLauncherSettings(req.LauncherName ?? "", req.DirectZipUrl ?? "", admin);
    return Results.Json(new { ok = true, message = "登录器发布设置已保存", state = st }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/launcher-release/generate", (HttpContext ctx, LauncherSettingsReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, zipName, bytes) = consoleSvc.GenerateLauncherPackage(req.LauncherName ?? "", admin);
    return Results.Json(new { ok, message = msg, zipName, bytes, state = consoleSvc.GetLauncherReleaseState() }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/launcher-release/download/{fileName}", (string fileName, ServerConsoleService consoleSvc) =>
{
    string? path = consoleSvc.ResolveGeneratedLauncherZip(fileName);
    return path is null ? Results.NotFound() : Results.File(path, "application/zip", Path.GetFileName(path));
});

app.MapPost("/api/admin/console/launcher-release/verify", (HttpContext ctx, LauncherVerifyReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg) = consoleSvc.StartVerifyLauncherDirectUrl(req.DirectZipUrl ?? "", admin);
    return Results.Json(new { ok, message = msg, check = consoleSvc.GetLauncherCheckState() }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/backups", (ServerConsoleService consoleSvc) =>
    Results.Json(new { ok = true, data = consoleSvc.GetBackupPolicyState() }, OpsControlOptions.Json));

app.MapPost("/api/admin/console/backups/draft", (BackupPolicyReq req, ServerConsoleService consoleSvc) =>
{
    var draft = consoleSvc.SaveBackupPolicyDraft(req.Enabled, req.IntervalHours, req.KeepCount);
    return Results.Json(new { ok = true, draft }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/backups/draft/rebuild", (ServerConsoleService consoleSvc) =>
{
    var draft = consoleSvc.RebuildBackupDraftFromEffective();
    return Results.Json(new { ok = true, message = "已用当前生效策略重建草稿", draft }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/backups/policy/publish", (HttpContext ctx, BackupPolicyReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg, ver) = consoleSvc.PublishBackupPolicy(req.Enabled, req.IntervalHours, req.KeepCount, admin, configPath);
    return Results.Json(new { ok, message = msg, version = ver, data = consoleSvc.GetBackupPolicyState() }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/backups/policy/rollback", (HttpContext ctx, RollbackPolicyReq req, ServerConsoleService consoleSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg) = consoleSvc.RollbackBackupPolicy(req.Version, admin, configPath);
    return Results.Json(new { ok, message = msg, data = consoleSvc.GetBackupPolicyState() }, statusCode: ok ? 200 : 400);
});

app.MapPost("/api/admin/console/backups/import", async (HttpContext ctx, SqliteBackupService bakSvc, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    if (!ctx.Request.HasFormContentType)
        return Results.Json(new { ok = false, error = "请选择数据库备份 ZIP 压缩包" }, statusCode: 400);
    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null || file.Length == 0)
        return Results.Json(new { ok = false, error = "请选择有效的备份压缩包" }, statusCode: 400);
    await using var stream = file.OpenReadStream();
    var (ok, msg, fileName) = await bakSvc.ImportBackupZipAsync(stream, file.FileName, admin, ct);
    return Results.Json(new { ok, message = msg, fileName }, statusCode: ok ? 200 : 400);
});

app.MapPost("/api/admin/console/backups/restore", (HttpContext ctx, RestoreBackupReq req, SqliteBackupService bakSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var (ok, msg) = bakSvc.StartOverwriteRestore(req.FileName ?? "", admin);
    return Results.Json(new { ok, message = msg, restoreState = bakSvc.CurrentRestoreState }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/backups/download/{fileName}", (string fileName, SqliteBackupService bakSvc) =>
{
    string? full = bakSvc.ResolveSafeBackupFile(fileName);
    return full is null ? Results.NotFound() : Results.File(full, "application/octet-stream", Path.GetFileName(full));
});

app.MapGet("/api/admin/console/diagnostics", (ServerConsoleService consoleSvc) =>
    Results.Json(new { ok = true, data = consoleSvc.ListLogShardsAndDiagnostics() }, OpsControlOptions.Json));

app.MapPost("/api/admin/console/diagnostics/pack", async (HttpContext ctx, PackLogsReq req, ServerConsoleService consoleSvc, CancellationToken ct) =>
{
    string admin = (string)ctx.Items["admin"]!;
    DateTimeOffset? start = null;
    if (!string.IsNullOrWhiteSpace(req.StartTime) && DateTimeOffset.TryParse(req.StartTime, out var parsed))
        start = parsed;
    var (ok, msg, zipName, bytes) = await consoleSvc.PackLogsAsync(req.Mode ?? "recent", req.Minutes <= 0 ? 30 : req.Minutes, start, admin, ct);
    return Results.Json(new { ok, message = msg, zipName, bytes }, statusCode: ok ? 200 : 400);
});

app.MapGet("/api/admin/console/diagnostics/download/{fileName}", (string fileName, ServerConsoleService consoleSvc) =>
{
    string? full = consoleSvc.ResolveDiagnosticZip(fileName);
    return full is null ? Results.NotFound() : Results.File(full, "application/zip", Path.GetFileName(full));
});

app.MapGet("/api/admin/console/logs/shard/{shardId}", (string shardId, int? lines, ServerConsoleService consoleSvc) =>
{
    var (ok, name, content, totalBytes) = consoleSvc.ReadLogShardTail(shardId, Math.Clamp(lines ?? 400, 50, 2000));
    return Results.Json(new { ok, name, content, totalBytes }, statusCode: ok ? 200 : 404);
});

app.MapGet("/api/admin/console/logs/shard/{shardId}/download", (string shardId, ServerConsoleService consoleSvc) =>
{
    string? full = consoleSvc.ResolveLogShardPath(shardId);
    return full is null ? Results.NotFound() : Results.File(full, "application/octet-stream", Path.GetFileName(full));
});

app.MapGet("/api/admin/console/security", (HttpContext ctx) =>
{
    string? tok = ctx.Request.Cookies["ops_session"];
    if (string.IsNullOrWhiteSpace(tok))
    {
        string? auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            tok = auth["Bearer ".Length..].Trim();
    }
    var (user, expiresAt) = db.GetAdminSessionInfo(tok);
    var (pairCode, pairEnabled) = db.GetPairingState();
    return Results.Json(new
    {
        ok = true,
        serverUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}",
        instanceId = string.IsNullOrWhiteSpace(options.PublicGameIp) ? "local" : options.PublicGameIp,
        username = user ?? (ctx.Items["admin"] as string) ?? "admin",
        role = "owner",
        roleDisplay = "服主管理员",
        sessionExpiresAt = expiresAt,
        permissions = new { opsWrite = true, dailyAdminWrite = true, configPublish = true, configDbConfigured = File.Exists(db.DbPath) },
        release = new { serverVersion = "v50", gmVersion = "v50", clientVersion = options.ClientVersion, engine = "ServerS5A9 95JP 2.2.7 融合端" },
        pairing = new { code = pairCode, enabled = pairEnabled, gmPort = 28080 }
    }, OpsControlOptions.Json);
});

app.MapPost("/api/admin/console/security/rotate-pairing", (HttpContext ctx) =>
{
    string admin = (string)ctx.Items["admin"]!;
    string code = db.RotatePairingCode();
    db.AppendAudit(admin, "pairing-rotate", "gm_pairing_code", "rotated", true);
    return Results.Json(new { ok = true, code, message = "已重置服务端配对码，旧配对码立即失效" });
});

app.MapPost("/api/admin/console/security/toggle-pairing", (HttpContext ctx, PairingToggleReq req) =>
{
    string admin = (string)ctx.Items["admin"]!;
    db.SetPairingEnabled(req.Enabled);
    db.AppendAudit(admin, "pairing-toggle", "gm_pairing_enabled", req.Enabled ? "enabled" : "disabled", true);
    return Results.Json(new { ok = true, enabled = req.Enabled, message = req.Enabled ? "配对入口已开启" : "配对入口已关闭" });
});

app.MapGet("/api/public/launcher/latest", (ServerConsoleService consoleSvc) =>
{
    var st = consoleSvc.GetLauncherReleaseState();
    return Results.Json(new
    {
        ok = true,
        launcherName = st.LauncherName,
        verifiedUrl = st.ActiveVerifiedUrl,
        sha256 = st.ActiveSha256,
        bytes = st.ActiveBytes,
        publishedAt = st.ActivePublishedAt
    }, OpsControlOptions.Json);
});

app.MapGet("/api/public/update/manifest", (UpdateManifestService upd, ServerConsoleService consoleSvc) =>
{
    var cur = upd.Current;
    var (_, activePvf) = consoleSvc.GetPvfReleaseState();
    return Results.Json(new
    {
        version = cur.Version,
        generatedUtc = cur.GeneratedUtc,
        files = cur.Files,
        pvfRelease = activePvf is { Enabled: true }
            ? new { activePvf.Version, activePvf.PvfSha256, activePvf.UpdateDirectUrl, activePvf.FullClientUrl }
            : null
    }, OpsControlOptions.Json);
});

app.MapMethods("/api/public/update/files/{*relPath}", ["GET", "HEAD"], (string relPath, UpdateManifestService upd) =>
{
    string? full = upd.ResolveSafeFile(relPath);
    if (full is null) return Results.NotFound();
    var info = new FileInfo(full);
    var etag = new EntityTagHeaderValue($"\"{info.Length:X}-{info.LastWriteTimeUtc.Ticks:X}\"");
    return Results.File(full, "application/octet-stream", Path.GetFileName(full),
        lastModified: info.LastWriteTimeUtc, entityTag: etag, enableRangeProcessing: true);
});

// =========================================================================
// 7. Lucky Fruit Machine (游戏内幸运水果机：玩家接口 + GM 配置接口)
// =========================================================================
app.MapPost("/api/public/fruit/state", async (HttpContext ctx, PublicFruitStateReq req, FruitMachineService fruitSvc, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    if (!accountRegex.IsMatch(acct))
        return Results.Json(new { ok = false, error = "账号格式无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "登录态已过期，请先重新登录账号" }, statusCode: 401);

    var env = fruitSvc.GetConfigEnvelope();
    var cfg = env.Config;
    var (walletOk, cera, activeChar, chars, walletErr) = await fruitSvc.QueryAccountCeraAsync(acct, req.CharacterName, ct);
    int todayUsed = db.CountFruitSpinsToday(acct);
    Dictionary<string, int>? lastBets = null;
    string? lastJson = db.GetLastFruitBetsJson(acct);
    if (!string.IsNullOrWhiteSpace(lastJson))
    {
        try { lastBets = JsonSerializer.Deserialize<Dictionary<string, int>>(lastJson, OpsControlOptions.Json); }
        catch { }
    }

    return Results.Json(new
    {
        ok = true,
        walletOk,
        walletError = walletErr,
        account = acct,
        characterName = activeChar ?? "",
        characters = chars,
        ceraBalance = cera,
        pointsBalance = cera / cfg.CeraPerPoint,
        todayUsed,
        dailyLimit = cfg.DailyLimit,
        config = new
        {
            enabled = cfg.Enabled,
            ceraPerPoint = cfg.CeraPerPoint,
            dailyLimit = cfg.DailyLimit,
            maxBetPerSymbol = cfg.MaxBetPerSymbol,
            maxTotalBet = cfg.MaxTotalBet,
            betSteps = cfg.BetSteps
        },
        board = FruitMachineService.Board,
        symbols = FruitMachineService.Symbols,
        lastBets = lastBets ?? new Dictionary<string, int>(),
        jackpots = db.QueryFruitJackpots(15)
    });
});

app.MapPost("/api/public/fruit/spin", async (HttpContext ctx, PublicFruitSpinReq req, FruitMachineService fruitSvc, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    if (!accountRegex.IsMatch(acct))
        return Results.Json(new { ok = false, error = "账号格式无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "登录态已过期，请先重新登录账号" }, statusCode: 401);

    var result = await fruitSvc.SpinAsync(acct, req.CharacterName, req.Bets ?? new Dictionary<string, int>(), ct);
    return Results.Json(result, statusCode: result.Ok ? 200 : 400);
});

app.MapGet("/api/public/fruit/leaderboard", (string? period, string? mode, int? limit) =>
{
    string p = period?.Trim().ToLowerInvariant() switch { "today" => "today", "week" => "week", _ => "all" };
    string m = mode?.Trim().ToLowerInvariant() == "loss" ? "loss" : "win";
    return Results.Json(new
    {
        ok = true,
        period = p,
        mode = m,
        rows = db.QueryFruitLeaderboard(p, m, limit ?? 20)
    });
});

app.MapGet("/api/public/fruit/jackpots", (int? limit) =>
    Results.Json(new { ok = true, items = db.QueryFruitJackpots(limit ?? 15) }));

app.MapGet("/api/admin/fruit/overview", (FruitMachineService fruitSvc, string? account, int? limit) =>
{
    var env = fruitSvc.GetConfigEnvelope();
    return Results.Json(new
    {
        ok = true,
        revision = env.Revision,
        updatedBy = env.UpdatedBy,
        updatedAt = env.UpdatedAt,
        config = env.Config,
        theoreticalRtp = FruitMachineService.CalculateTheoreticalRtp(env.Config),
        board = FruitMachineService.Board,
        stats = db.GetFruitStatsSummary(),
        recentSpins = db.QueryFruitHistory(account, limit ?? 50),
        jackpots = db.QueryFruitJackpots(20)
    });
});

app.MapPost("/api/admin/fruit/config", (HttpContext ctx, SaveFruitConfigReq req, FruitMachineService fruitSvc) =>
{
    string admin = (string)ctx.Items["admin"]!;
    var cfg = req.Config ?? new FruitMachineConfig();
    if (!string.IsNullOrWhiteSpace(req.ApplyPreset))
    {
        cfg.Preset = req.ApplyPreset.Trim().ToLowerInvariant();
        cfg.TileWeights = FruitMachineService.PresetWeights(cfg.Preset);
    }
    var (ok, err, saved) = fruitSvc.SaveConfig(req.ExpectedRevision, cfg, admin);
    if (!ok)
        return Results.Json(new { ok = false, error = err, current = saved }, statusCode: 409);

    double rtp = FruitMachineService.CalculateTheoreticalRtp(saved!.Config);
    db.AppendAudit(admin, "save-fruit-config", "fruit-machine",
        $"rev={saved.Revision}, enabled={saved.Config.Enabled}, ceraPerPoint={saved.Config.CeraPerPoint}, dailyLimit={saved.Config.DailyLimit}, preset={saved.Config.Preset}, rtp={rtp}%", true);
    return Results.Json(new
    {
        ok = true,
        revision = saved.Revision,
        updatedBy = saved.UpdatedBy,
        updatedAt = saved.UpdatedAt,
        config = saved.Config,
        theoreticalRtp = rtp
    });
});

app.MapPost("/api/admin/fruit/reset-board", (HttpContext ctx, ResetFruitBoardReq req) =>
{
    string admin = (string)ctx.Items["admin"]!;
    string scope = req.Scope?.Trim().ToLowerInvariant() switch { "today" => "today", "week" => "week", _ => "all" };
    int deleted = db.ResetFruitHistory(scope);
    db.AppendAudit(admin, "reset-fruit-board", scope, $"deleted={deleted}", true);
    return Results.Json(new { ok = true, scope, deleted });
});

app.Run();

// Request DTOs
public sealed record LoginReq(string? Username, string? Password);
public sealed record AdminPwdReq(string? OldPassword, string? NewPassword);
public sealed record NoticeReq(string? Title, string? Content, string? Category, bool Pinned);
public sealed record CreateInviteReq(int Count, int MaxUses, int RewardCera, int RewardItemId, int RewardItemQty, string? Note, string? CustomCode);
public sealed record ToggleReq(bool Disabled);
public sealed record CdkItemSpec(int ItemId, int Count, int Upgrade = 0, int Refine = 0, string? Amp = null, int? Quality = null, bool? Unseal = null, bool? ClearPeriod = null, string? Name = null);
public sealed record CreateCdkReq(string? Name, string? Mode, string? WordCode, int GenerateCount, int MaxPerAccount, int MaxTotal, long? ExpiresAt, uint Gold, int Cera, int TokenCera, CdkItemSpec[]? Items, int PrivilegeDays = 0);
public sealed record CreateBanReq(string? TargetType, string? TargetValue, string? Reason, int? DurationHours);
public sealed record GrantPrivilegeReq(string? Account, int? Days, string? Note);
public sealed record RevokePrivilegeReq(string? Account);
public sealed record PublicRegisterReq(string? Account, string? Password, string? InviteCode);
public sealed record PublicLoginReq(string? Account, string? Password);
public sealed record PublicAccountReq(string? Account);
public sealed record PublicRedeemReq(string? Account, string? CharacterName, string? Code);
public sealed record PublicBatchRedeemReq(string? Account, string? CharacterName, string? CodesText);
public sealed record PublicClaimReq(string? Account, string? CharacterName);
public sealed record PublicDragonActionReq(string? Account, string? Action);
public sealed record InternalPlayerCmdReq(string? Account, string? CharacterName, string? Command);
public sealed record MailTargetSpec(string Account, string Name);
public sealed record AdminBatchMailReq(MailTargetSpec[]? Targets, bool OnlineOnly, string? Title, string? Body, uint Gold, CdkItemSpec[]? Items);
public sealed record SaveMailTemplateReq(string? Name, string? Title, string? Body, uint Gold, CdkItemSpec[]? Items);
public sealed record UpsertActivityReq(long? Id, string? Name, string? ActivityType, string? Mode, long StartAt, long EndAt, int[]? Weekdays, string? DailyTime, string? Eligibility, string? MailTitle, string? MailBody, uint Gold, CdkItemSpec[]? Items, JsonElement? Params, bool Enabled);
public sealed record FastClearSettingsReq(int MinClearMs, string? FastClearAction);
public sealed record DisplayModeReq(string? Mode);
public sealed record WipeServerReq(string? ConfirmPhrase);
public sealed record PairLoginReq(string? PairingCode);
public sealed record PvfPackReq(string? SourcePvfPath, string? OutputPvfPath, string? SecretKey);
public sealed record PvfPublishReq(string? Version, string? UpdateDirectUrl, string? FullClientUrl, bool Enabled);
public sealed record LauncherSettingsReq(string? LauncherName, string? DirectZipUrl);
public sealed record LauncherVerifyReq(string? DirectZipUrl);
public sealed record BackupPolicyReq(bool Enabled, int IntervalHours, int KeepCount);
public sealed record RollbackPolicyReq(int Version);
public sealed record RestoreBackupReq(string? FileName);
public sealed record PackLogsReq(string? Mode, int Minutes, string? StartTime);
public sealed record PairingToggleReq(bool Enabled);
public sealed record UpdateCdkReq(string? Name, int MaxPerAccount, int MaxTotal, long? ExpiresAt, uint Gold, int Cera, int TokenCera, CdkItemSpec[]? Items, int PrivilegeDays = 0);
public sealed record BatchUnlockReq(MailTargetSpec[]? Targets, int Flags = 19, bool ReturnFirst = true);
public sealed record MailboxEntryRef(string Account, string CharacterName, uint MailId);
public sealed record MailboxDeleteReq(MailboxEntryRef[]? Entries);
public sealed record MailboxClaimReq(string Account, string CharacterName, int CharacterId, uint[]? MailIds, bool All);
public sealed record SaveDomainReq(long? ExpectedRevision, JsonElement Content);
public sealed record ServerNameReq(string? ServerName);
public sealed record DungeonReviewReq(string? RunKey, string? Status, string? Note);
public sealed record DungeonRulesReq(int MinClearMs, string? FastClearAction, int FreqWindowMinutes, int FreqMaxRuns);
public sealed record PublicFruitStateReq(string? Account, string? CharacterName);
public sealed record PublicFruitSpinReq(string? Account, string? CharacterName, Dictionary<string, int>? Bets);
public sealed record SaveFruitConfigReq(long? ExpectedRevision, FruitMachineConfig? Config, string? ApplyPreset = null);
public sealed record ResetFruitBoardReq(string? Scope);
