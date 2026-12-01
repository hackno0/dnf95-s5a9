using System.Collections.Concurrent;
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
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(sp => new OpsDatabase(options.OpsDataDir));
builder.Services.AddSingleton<DfoGmProxy>();
builder.Services.AddSingleton<ServerProcessManager>();
builder.Services.AddSingleton<CatalogIconService>();
builder.Services.AddSingleton<UpdateManifestService>();
builder.Services.AddSingleton<SqliteBackupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SqliteBackupService>());
builder.Services.AddHostedService<AbyssSyncService>();

var app = builder.Build();
var db = app.Services.GetRequiredService<OpsDatabase>();
var (createdAdmin, initPwd) = db.EnsureDefaultAdmin();
if (createdAdmin)
{
    Console.WriteLine($"[OpsControlCenter] 首次初始化管理员账号: admin / {initPwd} （请登录后立即修改密码）");
}
Console.WriteLine($"[OpsControlCenter] 监听地址: {options.ListenUrl} | 代理目标: {options.GmWebBaseUrl} | 控制库: {db.DbPath}");

app.UseDefaultFiles();
app.UseStaticFiles();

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
    string? fwd = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault();
    if (!string.IsNullOrWhiteSpace(fwd)) return fwd.Split(',')[0].Trim();
    return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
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
        !path.Equals("/api/admin/login", StringComparison.OrdinalIgnoreCase))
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

app.MapGet("/api/admin/backups", (SqliteBackupService bk) => Results.Json(new { ok = true, backups = bk.ListBackups() }));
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

app.MapGet("/api/admin/cdks", () => Results.Json(new { ok = true, campaigns = db.ListCampaigns(), redemptions = db.ListRedemptions(150) }));
app.MapPost("/api/admin/cdks", (HttpContext ctx, CreateCdkReq req) =>
{
    string itemsJson = JsonSerializer.Serialize(req.Items ?? [], OpsControlOptions.Json);
    var (campId, codes) = db.CreateCampaign(req.Name ?? "福利活动", req.Mode ?? "word_code", req.WordCode,
        req.GenerateCount <= 0 ? 10 : req.GenerateCount, req.MaxPerAccount <= 0 ? 1 : req.MaxPerAccount,
        req.MaxTotal, req.ExpiresAt, req.Gold, req.Cera, req.TokenCera, itemsJson);
    db.AppendAudit((string)ctx.Items["admin"]!, "create-cdk", campId.ToString(), $"{req.Name} ({req.Mode}, codes={codes.Count})", true);
    return Results.Json(new { ok = true, campaignId = campId, codes });
});
app.MapGet("/api/admin/cdks/{id:long}/codes", (long id) => Results.Json(new { ok = true, codes = db.ListCampaignCodes(id) }));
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
app.MapPost("/api/admin/privilege/grant", (HttpContext ctx, GrantPrivilegeReq req) =>
{
    db.GrantPrivilegeCard(req.Account ?? "", req.Days, req.Note ?? "");
    db.AppendAudit((string)ctx.Items["admin"]!, "grant-privilege", req.Account ?? "", $"days={req.Days?.ToString() ?? "perm"}", true);
    return Results.Json(new { ok = true });
});
app.MapPost("/api/admin/privilege/revoke", (HttpContext ctx, RevokePrivilegeReq req) =>
{
    db.RevokePrivilegeCard(req.Account ?? "");
    db.AppendAudit((string)ctx.Items["admin"]!, "revoke-privilege", req.Account ?? "", "revoked", true);
    return Results.Json(new { ok = true });
});

app.MapGet("/api/admin/abyss-ranking", (string? week) =>
    Results.Json(new { ok = true, weeks = db.ListAbyssWeeks(), currentWeek = week ?? OpsDatabase.CurrentIsoWeekUtc8(), rows = db.QueryAbyssRanking(week, 100) }));

app.MapGet("/api/admin/updates", (UpdateManifestService upd) => Results.Json(new { ok = true, manifest = upd.Current }));
app.MapPost("/api/admin/updates/refresh", (HttpContext ctx, UpdateManifestService upd) =>
{
    var m = upd.Refresh();
    db.AppendAudit((string)ctx.Items["admin"]!, "refresh-update-manifest", m.Version, $"files={m.Files.Length}", true);
    return Results.Json(new { ok = true, manifest = m });
});

app.MapGet("/api/admin/audit", (int? limit) => Results.Json(new { ok = true, rows = db.ListAudit(limit ?? 200) }));

// =========================================================================
// 5. Public Player & Windows Launcher Gateway (/api/public/*)
// =========================================================================
app.MapGet("/api/public/server-info", async (DfoGmProxy proxy, UpdateManifestService upd, CancellationToken ct) =>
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
    var policy = db.GetRegisterPolicy();
    return Results.Json(new
    {
        ok = true,
        serverName = options.ServerName,
        online = reachable,
        onlinePlayers = online,
        gameIp = options.PublicGameIp,
        channelPort = options.ChannelPort,
        registrationMode = policy.Mode,
        registerBonus = new { enabled = policy.BonusEnabled, points = policy.BonusPoints, currency = policy.BonusCurrency },
        clientVersion = options.ClientVersion,
        updateFileCount = upd.Current.Files.Length,
        notices = db.ListNotices().Take(10)
    });
});

app.MapPost("/api/public/register", async (HttpContext ctx, PublicRegisterReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string ip = ClientIp(ctx);
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string pwd = req.Password ?? "";
    if (!accountRegex.IsMatch(acct)) return Results.Json(new { ok = false, error = "账号须为 3–30 位字母/数字/下划线" }, statusCode: 400);
    if (pwd.Length is < 6 or > 64) return Results.Json(new { ok = false, error = "密码长度须为 6–64 位" }, statusCode: 400);

    if (db.FindActiveBanReason("ip", ip) is { } ipBan)
        return Results.Json(new { ok = false, error = "当前 IP 已被限制注册: " + ipBan }, statusCode: 403);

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
    if (!regOk) return Results.Json(new { ok = false, error = "注册失败: " + regDetail }, statusCode: 400);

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

app.MapPost("/api/public/login", async (HttpContext ctx, PublicLoginReq req, DfoGmProxy proxy, CancellationToken ct) =>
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

    // 通过 DfoServer 原生 PBKDF2-SHA256 严格验证账号与密码
    var (verifyOk, verifyDetail) = await proxy.VerifyAccountAsync(acct, pwd, ct);
    if (!verifyOk)
    {
        int code = verifyDetail.Contains("未运行") ? 503 : 401;
        return Results.Json(new { ok = false, error = verifyDetail }, statusCode: code);
    }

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

app.MapPost("/api/public/redeem", async (HttpContext ctx, PublicRedeemReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    string code = (req.Code ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName) || string.IsNullOrWhiteSpace(code))
        return Results.Json(new { ok = false, error = "请填写账号、角色名和兑换码" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);

    if (!db.TryReserveRedemption(code, acct, chName, out var campaign, out long redemptionId, out string err) || campaign is null)
        return Results.Json(new { ok = false, error = err }, statusCode: 400);

    var errors = new List<string>();
    if (campaign.Gold > 0)
    {
        var (ok, d) = await proxy.MailGoldAsync(acct, chName, campaign.Gold, $"CDK兑换[{campaign.Name}]", ct);
        if (!ok) errors.Add("金币:" + d);
    }
    if (campaign.Cera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(acct, chName, "cera", campaign.Cera, ct);
        if (!ok) errors.Add("点券:" + d);
    }
    if (campaign.TokenCera > 0)
    {
        var (ok, d) = await proxy.AddCurrencyAsync(acct, chName, "token-cera", campaign.TokenCera, ct);
        if (!ok) errors.Add("代币券:" + d);
    }
    try
    {
        var items = JsonSerializer.Deserialize<CdkItemSpec[]>(campaign.ItemsJson, OpsControlOptions.Json) ?? [];
        foreach (var item in items)
        {
            if (item.ItemId <= 0 || item.Count <= 0) continue;
            var (ok, d) = await proxy.MailItemAsync(acct, chName, item.ItemId, item.Count, item.Upgrade, item.Refine, ct);
            if (!ok) errors.Add($"道具{item.ItemId}:" + d);
        }
    }
    catch (Exception ex) { errors.Add("道具解析:" + ex.Message); }

    bool allOk = errors.Count == 0;
    db.UpdateRedemptionStatus(redemptionId, allOk ? "delivered" : "partial_failed", allOk ? "OK" : string.Join("; ", errors));
    return Results.Json(new { ok = allOk, message = allOk ? $"兑换成功！奖励已发往角色【{chName}】邮箱/钱包。" : "部分发放异常: " + string.Join("; ", errors) });
});

app.MapPost("/api/public/register-bonus/claim", async (HttpContext ctx, PublicClaimReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName))
        return Results.Json(new { ok = false, error = "参数无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);
    var bonus = db.GetRegisterBonus(acct);
    if (bonus is null || bonus.Value.Status != "pending")
        return Results.Json(new { ok = false, error = "无待领取的新手注册礼或已领取" }, statusCode: 400);

    string curKey = bonus.Value.Currency is "token_cera" or "token-cera" ? "token-cera" : "cera";
    var (ok, detail) = await proxy.AddCurrencyAsync(acct, chName, curKey, bonus.Value.Points, ct);
    if (!ok) return Results.Json(new { ok = false, error = "发放失败（请先确保该角色已创建）: " + detail }, statusCode: 400);

    db.TryMarkRegisterBonusGranted(acct, chName);
    return Results.Json(new { ok = true, message = $"成功领取 {bonus.Value.Points} {(curKey == "cera" ? "点券" : "代币券")} 注册新手礼！" });
});

app.MapPost("/api/public/privilege/claim", async (HttpContext ctx, PublicClaimReq req, DfoGmProxy proxy, CancellationToken ct) =>
{
    string acct = (req.Account ?? "").Trim().ToLowerInvariant();
    string chName = (req.CharacterName ?? "").Trim();
    if (!accountRegex.IsMatch(acct) || string.IsNullOrWhiteSpace(chName))
        return Results.Json(new { ok = false, error = "参数无效" }, statusCode: 400);
    if (!ValidatePlayerToken(ctx, acct))
        return Results.Json(new { ok = false, error = "请先重新登录验证账号身份" }, statusCode: 401);
    if (!db.HasActivePrivilegeCard(acct))
        return Results.Json(new { ok = false, error = "当前账号未开通账号共享特权卡" }, statusCode: 403);
    if (db.HasClaimedPrivilegeToday(acct))
        return Results.Json(new { ok = false, error = "本账号今日（06:00刷新）已领取过特权每日福利" }, statusCode: 400);

    // 从 DfoServer 实时读取当前生效的特权卡奖励配置
    uint dailyGold = 5_000_000;
    int dailyCera = 5000;
    var dailyItems = new List<(int ItemId, int Qty)> { (2683400, 5), (2682582, 30), (3326, 100), (15, 5), (1, 10) };
    using (var cfg = await proxy.GetJsonAsync("/api/configurations/ops-rules", ct))
    {
        if (cfg is not null && cfg.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("configuration", out var conf) &&
            conf.TryGetProperty("privilegeCard", out var pc))
        {
            if (pc.TryGetProperty("dailyGold", out var g)) dailyGold = g.GetUInt32();
            if (pc.TryGetProperty("dailyCera", out var c)) dailyCera = c.GetInt32();
            if (pc.TryGetProperty("dailyRewards", out var rw) && rw.ValueKind == JsonValueKind.Array && rw.GetArrayLength() > 0)
            {
                dailyItems.Clear();
                foreach (var el in rw.EnumerateArray())
                    dailyItems.Add((el.GetProperty("itemId").GetInt32(), el.GetProperty("quantity").GetInt32()));
            }
        }
    }

    string itemsJson = JsonSerializer.Serialize(dailyItems.Select(x => new { itemId = x.ItemId, quantity = x.Qty }));
    if (!db.TryReservePrivilegeDailyClaim(acct, chName, dailyGold, dailyCera, itemsJson))
        return Results.Json(new { ok = false, error = "今日特权福利已领取，不可重复领取" }, statusCode: 400);

    if (dailyGold > 0) await proxy.MailGoldAsync(acct, chName, dailyGold, "账号特权每日金币福利", ct);
    if (dailyCera > 0) await proxy.AddCurrencyAsync(acct, chName, "cera", dailyCera, ct);
    foreach (var (itemId, qty) in dailyItems)
        await proxy.MailItemAsync(acct, chName, itemId, qty, 0, 0, ct);

    return Results.Json(new { ok = true, message = $"特权每日福利已发往【{chName}】：{dailyGold:N0} 金币 + {dailyCera:N0} 点券 + {dailyItems.Count} 项道具！" });
});

app.MapGet("/api/public/abyss-ranking", (string? week) =>
    Results.Json(new { ok = true, weeks = db.ListAbyssWeeks(), week = week ?? OpsDatabase.CurrentIsoWeekUtc8(), rows = db.QueryAbyssRanking(week, 50) }));

app.MapGet("/api/public/update/manifest", (UpdateManifestService upd) => Results.Json(upd.Current, OpsControlOptions.Json));

app.MapMethods("/api/public/update/files/{*relPath}", ["GET", "HEAD"], (string relPath, UpdateManifestService upd) =>
{
    string? full = upd.ResolveSafeFile(relPath);
    if (full is null) return Results.NotFound();
    var info = new FileInfo(full);
    var etag = new EntityTagHeaderValue($"\"{info.Length:X}-{info.LastWriteTimeUtc.Ticks:X}\"");
    return Results.File(full, "application/octet-stream", Path.GetFileName(full),
        lastModified: info.LastWriteTimeUtc, entityTag: etag, enableRangeProcessing: true);
});

app.Run();

// Request DTOs
public sealed record LoginReq(string? Username, string? Password);
public sealed record AdminPwdReq(string? OldPassword, string? NewPassword);
public sealed record NoticeReq(string? Title, string? Content, string? Category, bool Pinned);
public sealed record CreateInviteReq(int Count, int MaxUses, int RewardCera, int RewardItemId, int RewardItemQty, string? Note, string? CustomCode);
public sealed record ToggleReq(bool Disabled);
public sealed record CdkItemSpec(int ItemId, int Count, int Upgrade = 0, int Refine = 0);
public sealed record CreateCdkReq(string? Name, string? Mode, string? WordCode, int GenerateCount, int MaxPerAccount, int MaxTotal, long? ExpiresAt, uint Gold, int Cera, int TokenCera, CdkItemSpec[]? Items);
public sealed record CreateBanReq(string? TargetType, string? TargetValue, string? Reason, int? DurationHours);
public sealed record GrantPrivilegeReq(string? Account, int? Days, string? Note);
public sealed record RevokePrivilegeReq(string? Account);
public sealed record PublicRegisterReq(string? Account, string? Password, string? InviteCode);
public sealed record PublicLoginReq(string? Account, string? Password);
public sealed record PublicRedeemReq(string? Account, string? CharacterName, string? Code);
public sealed record PublicClaimReq(string? Account, string? CharacterName);
