using System.Text.Json;

namespace OpsControlCenter.Services;

// GM v50 后台活动排期调度与特权账号实时同步服务（统一使用北京时间 UTC+8）
public sealed class ActivitySchedulerService : BackgroundService
{
    private readonly OpsDatabase db;
    private readonly DfoGmProxy proxy;
    private readonly ILogger<ActivitySchedulerService> logger;
    private readonly HashSet<string> dailyMailFiredKeys = new(StringComparer.Ordinal);
    private int? savedBaseHellPercent;
    private long? activeHellScheduleId;

    public ActivitySchedulerService(OpsDatabase db, DfoGmProxy proxy, ILogger<ActivitySchedulerService> logger)
    {
        this.db = db;
        this.proxy = proxy;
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
            else if (sch.ActivityType == "online_points")
            {
                db.MarkActivityState(sch.Id, "active", sch.LastRunAt);
                if (!weekdayMatch) continue;
                int intervalMin = ReadIntParam(sch.ParamsJson, "intervalMinutes", 15);
                if (intervalMin < 5) intervalMin = 5;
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

        // 处理「深渊装备数量倍率·每周」生效与到期自动恢复原值
        await ReconcileHellRateScheduleAsync(desiredHellSchedule, nowSec, ct);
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

    private async Task<(bool Ok, int PreviousPercent, string Error)> UpdateHellPercentAsync(int newPercent, CancellationToken ct)
    {
        using var doc = await proxy.GetJsonAsync("/api/configurations/ops-rules", ct);
        if (doc is null || !doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("revision", out var revEl) || !data.TryGetProperty("configuration", out var cfgEl))
            return (false, 150, "服务端未运行或无法读取 ops-rules");

        long rev = revEl.GetInt64();
        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(cfgEl.GetRawText()) ?? [];
        if (!dict.TryGetValue("serverSettings", out var srvEl))
            return (false, 150, "ops-rules 缺少 serverSettings");

        var srvDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(srvEl.GetRawText()) ?? [];
        int prev = srvDict.TryGetValue("hellEquipmentCountPercent", out var hp) ? hp.GetInt32() : 150;
        if (prev == newPercent) return (true, prev, "");
        srvDict["hellEquipmentCountPercent"] = JsonSerializer.SerializeToElement(newPercent);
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
