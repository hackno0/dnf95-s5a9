using System.Text.Json;

namespace OpsControlCenter.Services;

// GM v50 后台活动排期调度与特权账号实时同步服务（统一使用北京时间 UTC+8）
public sealed class ActivitySchedulerService : BackgroundService
{
    private readonly OpsDatabase db;
    private readonly DfoGmProxy proxy;
    private readonly GmWorkbenchService gmService;
    private readonly ILogger<ActivitySchedulerService> logger;
    private readonly HashSet<string> dailyMailFiredKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> onlinePointsDailyTotals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> scheduledAnnounceLastSent = new(StringComparer.Ordinal);
    private string onlinePointsDayKey = "";
    private int? savedBaseHellPercent;
    private long? activeHellScheduleId;
    private int? savedBasePartyExpPercent;
    private long? activePartyExpScheduleId;

    public ActivitySchedulerService(OpsDatabase db, DfoGmProxy proxy, GmWorkbenchService gmService, ILogger<ActivitySchedulerService> logger)
    {
        this.db = db;
        this.proxy = proxy;
        this.gmService = gmService;
        this.logger = logger;
    }

    public async Task SyncPrivilegeAccountsNowAsync(CancellationToken ct = default)
    {
        try
        {
            string[] active = db.GetActivePrivilegeAccountList();
            await proxy.PostJsonAsync("/api/configurations/privilege-accounts", new { accounts = active, confirm = true }, ct);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Privilege sync skipped: {Msg}", ex.Message);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SyncPrivilegeAccountsNowAsync(stoppingToken);
                await TickSchedulesAsync(stoppingToken);
                await TickScheduledAnnouncementsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("ActivityScheduler tick error: {Msg}", ex.Message); }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task TickSchedulesAsync(CancellationToken ct)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var nowBj = nowUtc.ToOffset(TimeSpan.FromHours(8));
        long nowSec = nowUtc.ToUnixTimeSeconds();
        int bjWeekday = (int)nowBj.DayOfWeek; // 0=Sun..6=Sat
        string bjDayKey = nowBj.ToString("yyyyMMdd");

        var schedules = db.ListActivitySchedules();
        ActivityScheduleRow? desiredHellSchedule = null;
        ActivityScheduleRow? desiredPartyExpSchedule = null;

        if (onlinePointsDayKey != bjDayKey)
        {
            onlinePointsDayKey = bjDayKey;
            onlinePointsDailyTotals.Clear();
        }

        foreach (var sch in schedules)
        {
            if (!sch.Enabled)
            {
                if (sch.State != "disabled") db.MarkActivityState(sch.Id, "disabled", sch.LastRunAt);
                continue;
            }

            bool inDateRange = sch.Mode == "permanent" ||
                ((sch.StartAt <= 0 || nowSec >= sch.StartAt) && (sch.EndAt <= 0 || nowSec <= sch.EndAt));
            bool expired = sch.Mode != "permanent" && sch.EndAt > 0 && nowSec > sch.EndAt;

            if (expired)
            {
                if (sch.State != "expired") db.MarkActivityState(sch.Id, "expired", sch.LastRunAt);
                continue;
            }
            if (!inDateRange)
            {
                if (sch.State != "pending") db.MarkActivityState(sch.Id, "pending", sch.LastRunAt);
                continue;
            }

            int[] weekdays = ParseWeekdays(sch.WeekdaysJson);
            bool weekdayMatch = weekdays.Length == 0 || weekdays.Contains(bjWeekday);

            if (sch.ActivityType == "daily_online_mail")
            {
                db.MarkActivityState(sch.Id, "active", sch.LastRunAt);
                if (!weekdayMatch) continue;
                if (TimeSpan.TryParse(sch.DailyTime, out var targetTod))
                {
                    var diff = nowBj.TimeOfDay - targetTod;
                    string fireKey = $"{sch.Id}:{bjDayKey}";
                    // 仅在时刻后的 5 分钟窗口内建立批次，停机错过不补发（对齐 GM v50 说明）
                    if (diff >= TimeSpan.Zero && diff <= TimeSpan.FromMinutes(5) && dailyMailFiredKeys.Add(fireKey))
                    {
                        await ExecuteOnlineMailScheduleAsync(sch, nowSec, ct);
                    }
                }
            }
            else if (sch.ActivityType == "hell_rate_weekly")
            {
                bool activeNow = weekdayMatch;
                db.MarkActivityState(sch.Id, activeNow ? "active" : "pending", sch.LastRunAt);
                if (activeNow && desiredHellSchedule is null)
                    desiredHellSchedule = sch;
            }
            else if (sch.ActivityType == "party_exp_rate")
            {
                bool activeNow = weekdayMatch;
                db.MarkActivityState(sch.Id, activeNow ? "active" : "pending", sch.LastRunAt);
                if (activeNow && desiredPartyExpSchedule is null)
                    desiredPartyExpSchedule = sch;
            }
            else if (sch.ActivityType == "online_points")
            {
                db.MarkActivityState(sch.Id, "active", sch.LastRunAt);
                if (!weekdayMatch) continue;
                int intervalMin = ReadIntParam(sch.ParamsJson, "intervalMinutes", 15);
                if (intervalMin < 1) intervalMin = 1;
                if (sch.LastRunAt is null || nowSec - sch.LastRunAt.Value >= intervalMin * 60)
                {
                    await ExecuteOnlinePointsScheduleAsync(sch, nowSec, ct);
                }
            }
            else
            {
                db.MarkActivityState(sch.Id, "active", sch.LastRunAt);
            }
        }

        // 处理「深渊装备数量倍率」与「组队经验倍率」生效与到期自动恢复原值
        await ReconcileHellRateScheduleAsync(desiredHellSchedule, nowSec, ct);
        await ReconcilePartyExpScheduleAsync(desiredPartyExpSchedule, nowSec, ct);
    }

    private async Task ExecuteOnlineMailScheduleAsync(ActivityScheduleRow sch, long nowSec, CancellationToken ct)
    {
        var items = ParseMailItems(sch.ItemsJson);
        var (ok, detail) = await proxy.PostJsonAsync("/api/mail/batch", new
        {
            onlineOnly = true,
            title = sch.MailTitle,
            body = sch.MailBody,
            gold = sch.Gold,
            items,
            confirm = true
        }, ct);
        db.MarkActivityState(sch.Id, "active", nowSec);
        db.RecordActivityRun(sch.Id, sch.Name, sch.ActivityType,
            ok ? $"已发放在线邮件（金币 {sch.Gold}，附件 {items.Length} 项）: {detail}" : $"发放失败: {detail}", ok);
    }

    private async Task ExecuteOnlinePointsScheduleAsync(ActivityScheduleRow sch, long nowSec, CancellationToken ct)
    {
        int cera = ReadIntParam(sch.ParamsJson, "cera", 0);
        int tokenCera = ReadIntParam(sch.ParamsJson, "tokenCera", 0);
        int dailyLimit = ReadIntParam(sch.ParamsJson, "dailyLimit", 0);
        if (cera <= 0 && tokenCera <= 0 && sch.Gold == 0)
        {
            db.MarkActivityState(sch.Id, "active", nowSec);
            return;
        }
        using var onlineDoc = await proxy.GetJsonAsync("/api/online", ct);
        int sent = 0;
        if (onlineDoc is not null && onlineDoc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in onlineDoc.RootElement.EnumerateArray())
            {
                string? acct = row.TryGetProperty("account", out var a) ? a.GetString() : null;
                string? name = row.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(acct) || string.IsNullOrWhiteSpace(name)) continue;
                string limKey = $"{sch.Id}:{acct.ToLowerInvariant()}";
                int stepTotal = cera + tokenCera;
                if (dailyLimit > 0 && stepTotal > 0)
                {
                    int used = onlinePointsDailyTotals.GetValueOrDefault(limKey);
                    if (used + stepTotal > dailyLimit) continue;
                    onlinePointsDailyTotals[limKey] = used + stepTotal;
                }
                if (cera > 0) await proxy.AddCurrencyAsync(acct, name, "cera", cera, ct);
                if (tokenCera > 0) await proxy.AddCurrencyAsync(acct, name, "token-cera", tokenCera, ct);
                if (sch.Gold > 0) await proxy.MailGoldAsync(acct, name, sch.Gold, sch.MailTitle, ct);
                sent++;
            }
        }
        db.MarkActivityState(sch.Id, "active", nowSec);
        if (sent > 0)
            db.RecordActivityRun(sch.Id, sch.Name, sch.ActivityType, $"在线泡点已发放 {sent} 名在线角色（点券+{cera} 代币券+{tokenCera} 金币+{sch.Gold}）", true);
    }

    private async Task ReconcileHellRateScheduleAsync(ActivityScheduleRow? desired, long nowSec, CancellationToken ct)
    {
        if (desired is not null && activeHellScheduleId != desired.Id)
        {
            int targetPct = ReadIntParam(desired.ParamsJson, "hellEquipmentCountPercent", 200);
            if (targetPct is >= 10 and <= 1000)
            {
                var (ok, prevPct, err) = await UpdateHellPercentAsync(targetPct, ct);
                if (ok)
                {
                    savedBaseHellPercent ??= prevPct;
                    activeHellScheduleId = desired.Id;
                    db.MarkActivityState(desired.Id, "active", nowSec);
                    db.RecordActivityRun(desired.Id, desired.Name, desired.ActivityType,
                        $"已自动切换深渊装备数量倍率: {prevPct}% -> {targetPct}%", true);
                }
                else
                {
                    db.RecordActivityRun(desired.Id, desired.Name, desired.ActivityType, $"切换深渊倍率失败: {err}", false);
                }
            }
        }
        else if (desired is null && activeHellScheduleId is not null && savedBaseHellPercent is { } restorePct)
        {
            long prevId = activeHellScheduleId.Value;
            var (ok, curPct, err) = await UpdateHellPercentAsync(restorePct, ct);
            if (ok)
            {
                activeHellScheduleId = null;
                savedBaseHellPercent = null;
                db.RecordActivityRun(prevId, "深渊装备数量倍率恢复", "hell_rate_weekly",
                    $"排期结束，已自动恢复原深渊倍率: {curPct}% -> {restorePct}%", true);
            }
            else
            {
                db.RecordActivityRun(prevId, "深渊装备数量倍率恢复", "hell_rate_weekly", $"恢复原倍率失败: {err}", false);
            }
        }
    }

    private async Task ReconcilePartyExpScheduleAsync(ActivityScheduleRow? desired, long nowSec, CancellationToken ct)
    {
        if (desired is not null && activePartyExpScheduleId != desired.Id)
        {
            int targetPct = ReadIntParam(desired.ParamsJson, "partyMonsterExpPercent", 200);
            if (targetPct is >= 10 and <= 1000)
            {
                var (ok, prevPct, err) = await UpdateServerSettingIntAsync("partyMonsterExpPercent", targetPct, 100, ct);
                if (ok)
                {
                    savedBasePartyExpPercent ??= prevPct;
                    activePartyExpScheduleId = desired.Id;
                    db.MarkActivityState(desired.Id, "active", nowSec);
                    db.RecordActivityRun(desired.Id, desired.Name, desired.ActivityType,
                        $"已自动切换组队经验倍率: {prevPct}% -> {targetPct}%", true);
                }
                else
                {
                    db.RecordActivityRun(desired.Id, desired.Name, desired.ActivityType, $"切换组队经验倍率失败: {err}", false);
                }
            }
        }
        else if (desired is null && activePartyExpScheduleId is not null && savedBasePartyExpPercent is { } restorePct)
        {
            long prevId = activePartyExpScheduleId.Value;
            var (ok, curPct, err) = await UpdateServerSettingIntAsync("partyMonsterExpPercent", restorePct, 100, ct);
            if (ok)
            {
                activePartyExpScheduleId = null;
                savedBasePartyExpPercent = null;
                db.RecordActivityRun(prevId, "组队经验倍率恢复", "party_exp_rate",
                    $"排期结束，已自动恢复原组队经验倍率: {curPct}% -> {restorePct}%", true);
            }
            else
            {
                db.RecordActivityRun(prevId, "组队经验倍率恢复", "party_exp_rate", $"恢复原组队倍率失败: {err}", false);
            }
        }
    }

    private async Task TickScheduledAnnouncementsAsync(CancellationToken ct)
    {
        var env = gmService.GetDomain("announce-schedule");
        if (env.Content.ValueKind != JsonValueKind.Object ||
            !env.Content.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return;

        var nowUtc = DateTimeOffset.UtcNow;
        var nowBj = nowUtc.ToOffset(TimeSpan.FromHours(8));
        long nowSec = nowUtc.ToUnixTimeSeconds();
        int idx = 0;
        foreach (var el in items.EnumerateArray())
        {
            idx++;
            if (el.ValueKind != JsonValueKind.Object) continue;
            bool enabled = !el.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
            if (!enabled) continue;
            string msg = el.TryGetProperty("content", out var cp) ? (cp.GetString() ?? "").Trim() : "";
            if (string.IsNullOrWhiteSpace(msg)) continue;
            int intervalMin = el.TryGetProperty("intervalMinutes", out var ip) && ip.TryGetInt32(out int im) ? Math.Clamp(im, 1, 1440) : 30;
            string fromStr = el.TryGetProperty("from", out var fp) ? (fp.GetString() ?? "00:00") : "00:00";
            string untilStr = el.TryGetProperty("until", out var up) ? (up.GetString() ?? "23:59") : "23:59";
            if (TimeSpan.TryParse(fromStr, out var fromTs) && TimeSpan.TryParse(untilStr, out var untilTs))
            {
                if (nowBj.TimeOfDay < fromTs || nowBj.TimeOfDay > untilTs) continue;
            }
            string key = (el.TryGetProperty("id", out var idp) ? idp.ToString() : idx.ToString()) + ":" + msg;
            if (scheduledAnnounceLastSent.TryGetValue(key, out long last) && nowSec - last < intervalMin * 60)
                continue;

            var (ok, _) = await proxy.BroadcastAsync("all", msg, ct);
            if (ok) scheduledAnnounceLastSent[key] = nowSec;
        }
    }

    private Task<(bool Ok, int PreviousPercent, string Error)> UpdateHellPercentAsync(int newPercent, CancellationToken ct)
        => UpdateServerSettingIntAsync("hellEquipmentCountPercent", newPercent, 150, ct);

    private async Task<(bool Ok, int PreviousPercent, string Error)> UpdateServerSettingIntAsync(string fieldName, int newValue, int fallback, CancellationToken ct)
    {
        using var doc = await proxy.GetJsonAsync("/api/configurations/ops-rules", ct);
        if (doc is null || !doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("revision", out var revEl) || !data.TryGetProperty("configuration", out var cfgEl))
            return (false, fallback, "服务端未运行或无法读取 ops-rules");

        long rev = revEl.GetInt64();
        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(cfgEl.GetRawText()) ?? [];
        if (!dict.TryGetValue("serverSettings", out var srvEl))
            return (false, fallback, "ops-rules 缺少 serverSettings");

        var srvDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(srvEl.GetRawText()) ?? [];
        int prev = srvDict.TryGetValue(fieldName, out var hp) ? hp.GetInt32() : fallback;
        if (prev == newValue) return (true, prev, "");
        srvDict[fieldName] = JsonSerializer.SerializeToElement(newValue);
        dict["serverSettings"] = JsonSerializer.SerializeToElement(srvDict);

        var (ok, detail) = await proxy.PostJsonAsync("/api/configurations/ops-rules", new
        {
            expectedRevision = rev,
            configuration = dict,
            confirm = true
        }, ct);
        return (ok, prev, detail);
    }

    private static int[] ParseWeekdays(string json)
    {
        try { return JsonSerializer.Deserialize<int[]>(json) ?? []; }
        catch { return []; }
    }

    private static int ReadIntParam(string json, string key, int fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return doc.RootElement.TryGetProperty(key, out var v) && v.TryGetInt32(out int num) ? num : fallback;
        }
        catch { return fallback; }
    }

    private static object[] ParseMailItems(string json)
    {
        try { return JsonSerializer.Deserialize<object[]>(string.IsNullOrWhiteSpace(json) ? "[]" : json) ?? []; }
        catch { return []; }
    }
}
