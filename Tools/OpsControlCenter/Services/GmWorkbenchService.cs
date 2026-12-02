using System.Text.Json;

namespace OpsControlCenter.Services;

public sealed record GmDomainEnvelope(long Revision, string UpdatedBy, long UpdatedAt, JsonElement Content);

public sealed record MailboxEntryDto(
    string Account,
    string CharacterName,
    int CharacterId,
    uint MailId,
    string Title,
    string Sender,
    long Gold,
    int ItemId,
    string ItemName,
    int ItemCount,
    int Upgrade,
    int Refine,
    bool IsRead,
    bool IsClaimed,
    long SendTime,
    long ExpireTime);

// 统一管理 DNF95 GM 工作台的 7 大模块扩展状态、16 项全服设置域持久化与全服实时邮箱聚合
public sealed class GmWorkbenchService
{
    private readonly OpsDatabase db;
    private readonly DfoGmProxy proxy;
    private readonly CatalogIconService catalog;

    public GmWorkbenchService(OpsDatabase db, DfoGmProxy proxy, CatalogIconService catalog)
    {
        this.db = db;
        this.proxy = proxy;
        this.catalog = catalog;
    }

    public GmDomainEnvelope GetDomain(string domain)
    {
        string key = "gm_domain:" + domain.Trim().ToLowerInvariant();
        string? raw = db.GetKv(key);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<GmDomainEnvelope>(raw, OpsControlOptions.Json);
                if (parsed is not null) return parsed;
            }
            catch { }
        }
        var def = BuildDefaultDomain(domain);
        return new GmDomainEnvelope(1, "system", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), def);
    }

    public (bool Ok, string? Error, GmDomainEnvelope? Saved) SaveDomain(string domain, long? expectedRevision, JsonElement content, string updatedBy)
    {
        if (content.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return (false, "配置内容不能为空（需要有效的 content 字段）", null);

        string norm = domain.Trim().ToLowerInvariant();
        var current = GetDomain(norm);
        if (expectedRevision is > 0 && expectedRevision.Value != current.Revision)
            return (false, $"配置版本冲突（当前 rev={current.Revision}，提交 rev={expectedRevision.Value}），请刷新后重试", current);

        long nextRev = current.Revision + 1;
        var next = new GmDomainEnvelope(nextRev, updatedBy, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), content.Clone());
        db.SetKv("gm_domain:" + norm, JsonSerializer.Serialize(next, OpsControlOptions.Json));
        return (true, null, next);
    }

    public bool IsCdkAnnouncementEnabled()
    {
        var env = GetDomain("cdk-announcement");
        return env.Content.ValueKind == JsonValueKind.Object &&
               env.Content.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
    }

    public JsonElement GetLauncherLinks() => GetDomain("launcher-links").Content;

    public (bool Enabled, HashSet<string> BannedCharacters) GetCombatRankingPolicy()
    {
        var env = GetDomain("combat-ranking-config");
        bool enabled = true;
        var banned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (env.Content.ValueKind == JsonValueKind.Object)
        {
            if (env.Content.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False)
                enabled = false;
            if (env.Content.TryGetProperty("bannedCharacters", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.GetString() is { Length: > 0 } s) banned.Add(s.Trim());
                }
            }
        }
        return (enabled, banned);
    }

    public static object[] GetDefaultDllEntries() =>
    [
        new { name = "DNF95Helper.dll", sha256 = "", enabled = true, required = true, note = "95JP 核心兼容模块（必需）" },
        new { name = "95CNLua.dll", sha256 = "", enabled = true, required = true, note = "客户端脚本扩展模块（必需）" },
        new { name = "DNFHelper.dll", sha256 = "", enabled = true, required = true, note = "连发/顺图基础助手模块（必需）" },
        new { name = "DpsOverlay.dll", sha256 = "", enabled = true, required = false, note = "DPS 实时伤害统计面板（可选）" }
    ];

    private static JsonElement BuildDefaultDomain(string domain)
    {
        object obj = domain.Trim().ToLowerInvariant() switch
        {
            "helper-loading" => new
            {
                enabled = true,
                note = "开启后由登录器同步至客户端配置；关闭时下次启动游戏不加载内辅模块。"
            },
            "dlls" => new
            {
                items = GetDefaultDllEntries()
            },
            "cdk-announcement" => new
            {
                enabled = true,
                template = "【福利播报】恭喜勇士 {character} 成功兑换【{campaign}】礼包！"
            },
            "launcher-links" => new
            {
                qqGroup = "",
                qqGroupUrl = "",
                supportUrl = "",
                websiteUrl = "",
                rechargeGuideUrl = ""
            },
            "announce-schedule" => new
            {
                items = Array.Empty<object>()
            },
            "channel-policy" => new
            {
                channels = new object[]
                {
                    new { id = 11, name = "格兰之森 / 赫顿玛尔（普通区域）", category = "普通区域", enabled = true },
                    new { id = 12, name = "魔界 / 哈林 / 泰波尔斯（95 主城）", category = "普通区域", enabled = true },
                    new { id = 21, name = "安徒恩 / 卢克团队频道", category = "团队频道", enabled = true },
                    new { id = 22, name = "超时空漩涡 / 普雷团本频道", category = "团队频道", enabled = true },
                    new { id = 31, name = "特殊区域（深渊 / 异界 / 远古）", category = "特殊区域", enabled = true },
                    new { id = 41, name = "综合决斗场（团队匹配）", category = "决斗场", enabled = true },
                    new { id = 42, name = "排位决斗场（1 对 1）", category = "决斗场", enabled = true }
                }
            },
            "combat-ranking-config" => new
            {
                enabled = true,
                refreshIntervalMinutes = 5,
                fullRefreshTime = "06:00",
                formula = new { reinforceWeight = 120, amplifyWeight = 180, refineWeight = 150, levelWeight = 20, epicBonus = 300 },
                bannedCharacters = Array.Empty<string>()
            },
            "abyss-ranking-config" => new
            {
                enabled = true,
                boardName = "深渊史诗榜",
                minRunsToQualify = 50,
                resetRule = "每周一 00:00（UTC+8）结算",
                autoMailRewards = false,
                rewardNote = "同账号下各角色独立统计；平均掉落按精确值排序。"
            },
            "hosting" => new
            {
                enabled = false,
                privateStoreEnabled = false,
                disjointStoreEnabled = false,
                maxPlayers = 100,
                maxMinutes = 480,
                allPublicAreas = true,
                allowedAreas = new object[]
                {
                    new { channelId = 11, channelName = "普通频道 11", townName = "赫顿玛尔", mapName = "公共广场" },
                    new { channelId = 12, channelName = "普通频道 12", townName = "黑市 / 哈林", mapName = "公共城镇" }
                },
                activeSessions = Array.Empty<object>()
            },
            "activity-control" => new
            {
                disabledIds = Array.Empty<string>(),
                buycountAccountShared = true,
                activities = new object[]
                {
                    new { id = "buycount_account_shared", name = "多买多送计数模式", kind = "switch", desc = "切换商城多买多送按「账号共享」或「角色独立」统计" },
                    new { id = "dragon_robe_festival", name = "神器龙袍 1~4 期特效活动", kind = "switch", desc = "联动服务端全职业 56 套龙袍骑乘与战斗形态" },
                    new { id = "weekend_abyss_party", name = "周末深渊派对狂欢", kind = "dungeon", desc = "深渊副本限时开放排期与掉落加成窗口" },
                    new { id = "joust_knight_race", name = "皇家骑士团赛马活动", kind = "joust", desc = "7 名固定骑士 + 1 名神秘骑士赔率与胜率配置" },
                    new { id = "guild_war_weekend", name = "公会战限时入口", kind = "dungeon", desc = "控制公会战每周开放星期与时段" },
                    new { id = "tower_despair_double", name = "绝望之塔 / 眩惑之塔福利", kind = "switch", desc = "塔类挑战活动开关" }
                },
                dungeonSchedules = new Dictionary<string, object>
                {
                    ["weekend_abyss_party"] = new { mode = "always", weekdays = new[] { 1, 2, 3, 4, 5, 6, 0 }, from = "00:00", until = "23:59" },
                    ["guild_war_weekend"] = new { mode = "weekly", weekdays = new[] { 6, 0 }, from = "19:00", until = "22:00" }
                },
                joustRules = new object[]
                {
                    new { id = 1, name = "红莲骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 2, name = "苍穹骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 3, name = "雷鸣骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 4, name = "疾风骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 5, name = "暗影骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 6, name = "圣光骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 7, name = "铁壁骑士", winRate = (double?)null, fixedOdds = (double?)null },
                    new { id = 8, name = "神秘骑士", winRate = (double?)null, fixedOdds = (double?)null }
                }
            },
            "dungeon-review-rules" => new
            {
                freqWindowMinutes = 10,
                freqMaxRuns = 25
            },
            _ => new { }
        };
        return JsonSerializer.SerializeToElement(obj, OpsControlOptions.Json);
    }

    public async Task<object> QueryServerMailboxesAsync(
        string? accountFilter,
        string? characterFilter,
        string? keyword,
        uint? mailIdFilter,
        int? itemIdFilter,
        string? claimedFilter, // all | unclaimed | claimed
        int days,
        int limit,
        CancellationToken ct)
    {
        using var charsDoc = await proxy.GetJsonAsync("/api/characters-all", ct);
        if (charsDoc is null || charsDoc.RootElement.ValueKind != JsonValueKind.Array)
            return new { ok = false, error = "游戏服务端未运行或无法读取角色名册", items = Array.Empty<MailboxEntryDto>(), stats = new { total = 0, unclaimed = 0, claimed = 0, scannedCharacters = 0 } };

        var targets = new List<(string Account, string Name, int Id)>();
        string af = (accountFilter ?? "").Trim();
        string cf = (characterFilter ?? "").Trim();

        foreach (var el in charsDoc.RootElement.EnumerateArray())
        {
            string acct = el.TryGetProperty("account", out var ap) ? ap.GetString() ?? "" : "";
            string name = el.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
            int cid = el.TryGetProperty("id", out var ip) && ip.TryGetInt32(out int idVal) ? idVal : 0;
            if (string.IsNullOrWhiteSpace(acct) || string.IsNullOrWhiteSpace(name)) continue;
            if (!string.IsNullOrEmpty(af) && !acct.Contains(af, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(cf) && !name.Contains(cf, StringComparison.OrdinalIgnoreCase) && cid.ToString() != cf) continue;
            targets.Add((acct, name, cid));
            if (targets.Count >= 120) break;
        }

        long cutoff = days > 0 ? DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds() : 0;
        string kw = (keyword ?? "").Trim();
        var allMails = new List<MailboxEntryDto>();

        foreach (var (acct, name, cid) in targets)
        {
            using var mailDoc = await proxy.GetJsonAsync($"/api/characters/{Uri.EscapeDataString(acct)}/{Uri.EscapeDataString(name)}/mails", ct);
            if (mailDoc is null) continue;

            JsonElement arr = default;
            if (mailDoc.RootElement.ValueKind == JsonValueKind.Array) arr = mailDoc.RootElement;
            else if (mailDoc.RootElement.TryGetProperty("data", out var d))
            {
                if (d.ValueKind == JsonValueKind.Array) arr = d;
                else if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("mails", out var m) && m.ValueKind == JsonValueKind.Array) arr = m;
                else if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Array) arr = it;
            }
            if (arr.ValueKind != JsonValueKind.Array) continue;

            foreach (var m in arr.EnumerateArray())
            {
                uint mid = ReadUInt(m, "id", "mailId", "postalId");
                string title = ReadStr(m, "title", "letter", "text", "message");
                string sender = ReadStr(m, "sender", "sendCharName");
                if (string.IsNullOrWhiteSpace(sender)) sender = "系统";
                long gold = ReadLong(m, "gold", "money");
                int itemId = (int)ReadLong(m, "itemId", "item_id", "item");
                int itemCount = (int)ReadLong(m, "count", "itemCount", "quantity");
                int upgrade = (int)ReadLong(m, "upgrade", "reinforce");
                int refine = (int)ReadLong(m, "refine", "forging");
                bool isRead = ReadBool(m, "read", "isRead", "opened");
                bool claimed = ReadBool(m, "claimed", "isClaimed", "received");
                if (!claimed && gold == 0 && itemId == 0) claimed = true;
                long sendTime = ReadLong(m, "sendTime", "sentAt", "createdAt", "utc");
                long expireTime = ReadLong(m, "expireTime", "expiresAt");

                string itemName = itemId > 0 ? ResolveItemName(itemId) : "";

                if (cutoff > 0 && sendTime > 0 && sendTime < cutoff) continue;
                if (mailIdFilter is > 0 && mid != mailIdFilter.Value) continue;
                if (itemIdFilter is > 0 && itemId != itemIdFilter.Value) continue;
                if (claimedFilter == "unclaimed" && claimed) continue;
                if (claimedFilter == "claimed" && !claimed) continue;
                if (!string.IsNullOrEmpty(kw))
                {
                    bool hit = title.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || sender.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || acct.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || itemName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || mid.ToString().Contains(kw, StringComparison.OrdinalIgnoreCase);
                    if (!hit) continue;
                }

                allMails.Add(new MailboxEntryDto(acct, name, cid, mid, string.IsNullOrWhiteSpace(title) ? "系统邮件" : title,
                    sender, gold, itemId, itemName, itemCount, upgrade, refine, isRead, claimed, sendTime, expireTime));
            }
        }

        int total = allMails.Count;
        int unclaimed = allMails.Count(x => !x.IsClaimed);
        int claimedCount = total - unclaimed;
        var sorted = allMails.OrderByDescending(x => x.SendTime).ThenByDescending(x => x.MailId)
            .Take(Math.Clamp(limit, 1, 500)).ToArray();

        return new
        {
            ok = true,
            items = sorted,
            stats = new { total, unclaimed, claimed = claimedCount, scannedCharacters = targets.Count }
        };
    }

    private string ResolveItemName(int itemId)
    {
        var hit = catalog.Search(itemId.ToString(), null, null, 1, 1);
        return hit.Length > 0 ? hit[0].Name : $"物品 #{itemId}";
    }

    private static uint ReadUInt(JsonElement el, params string[] keys)
    {
        foreach (string k in keys)
            if (el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint u)) return u;
        return 0;
    }

    private static long ReadLong(JsonElement el, params string[] keys)
    {
        foreach (string k in keys)
            if (el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l)) return l;
        return 0;
    }

    private static string ReadStr(JsonElement el, params string[] keys)
    {
        foreach (string k in keys)
            if (el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        return "";
    }

    private static bool ReadBool(JsonElement el, params string[] keys)
    {
        foreach (string k in keys)
            if (el.TryGetProperty(k, out var v))
            {
                if (v.ValueKind == JsonValueKind.True) return true;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n != 0) return true;
            }
        return false;
    }
}
