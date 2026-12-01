using System.Collections.Immutable;

namespace DfoServer.Game.Settings;

// 90 端运营规则热更新配置快照（纯 Game 层，零外部/持久化依赖，满足 S5A9001 架构约束）。
// 未提供 Data/ops-rules.json 时默认全部保持上游原始行为，确保全部既有自测零回归。
internal sealed record OpsWeightedOption(int Value, int Weight);

internal sealed record OpsRewardItem(int ItemId, int Quantity);

internal sealed record OpsDungeonSchedule(string Mode, int[] Weekdays, string From, string Until);

internal sealed record OpsRaidAdmissionRule(
    string Id,
    int[] OpenDays,
    int ResetWeekday,
    string ResetTime,
    int TimeLimitMinutes,
    int CharacterWeeklyLimit,
    int AccountWeeklyLimit,
    int AccountDailyLimit);

internal sealed record OpsServerSettings(
    string ServerName = "轮回",
    int NormalFatigueLimit = 156,
    int BlackDiamondFatigueLimit = 188,
    int MonsterDamagePercent = 100,
    int HellEquipmentCountPercent = 100,
    bool EpicCeraRewardEnabled = false,
    string EpicRewardCurrency = "cera",
    int[]? EpicCeraRewards = null,
    bool EpicAnnouncement = true,
    bool ClearAnnouncement = true,
    bool InfiniteAbyssAnnouncement = true,
    bool IncompleteAnnouncement = true,
    bool AutoGuildEnabled = false,
    uint AutoGuildId = 1,
    bool GuildLeaveDisabled = false,
    bool NpcAvatarSell = false,
    bool NpcPetSell = true,
    bool AllowMailDiscard = true,
    int DailyCharacterLimit = -1,
    int PartyMonsterExpPercent = 100,
    bool DragonRobeEffectsEnabled = false)
{
    public int[] EffectiveEpicCeraRewards => EpicCeraRewards is { Length: > 0 } arr ? arr : [50, 55, 60, 65, 70, 75, 80];

    public void Validate()
    {
        if (NormalFatigueLimit is < 1 or > 999)
            throw new InvalidDataException("普通疲劳上限须在 1–999 之间");
        if (BlackDiamondFatigueLimit is < 1 or > 999 || BlackDiamondFatigueLimit < NormalFatigueLimit)
            throw new InvalidDataException("黑钻疲劳上限须在 1–999 之间且不低于普通疲劳上限");
        if (MonsterDamagePercent is < 1 or > 500)
            throw new InvalidDataException("怪物伤害倍率须在 1–500% 之间");
        if (HellEquipmentCountPercent is < 0 or > 1000)
            throw new InvalidDataException("深渊装备数量倍率须在 0–1000% 之间");
        if (EpicRewardCurrency is not ("cera" or "token_cera" or "token-cera" or "happy_token_cera"))
            throw new InvalidDataException("史诗奖励货币类型无效");
        if (EffectiveEpicCeraRewards.Any(v => v is < 0 or > 100000))
            throw new InvalidDataException("史诗点券奖励档位须在 0–100000 之间");
        if (PartyMonsterExpPercent is < 1 or > 1000)
            throw new InvalidDataException("组队经验倍率须在 1–1000% 之间");
    }
}

internal sealed record OpsPrivilegeCardSettings(
    bool Enabled = false,
    bool AccountShared = true,
    int GoldDropPercent = 150,
    int HellEpicPercent = 100,
    int IndependentDropPercent = 50,
    uint DailyGold = 5_000_000,
    int DailyCera = 5000,
    int DailyTokens = 0,
    OpsRewardItem[]? DailyRewards = null)
{
    public OpsRewardItem[] EffectiveRewards => DailyRewards ?? [
        new(2683400, 5), new(2682582, 30), new(3326, 100), new(15, 5), new(1, 10)
    ];

    public void Validate()
    {
        if (GoldDropPercent is < 0 or > 1000 || HellEpicPercent is < 0 or > 1000 || IndependentDropPercent is < 0 or > 1000)
            throw new InvalidDataException("特权卡掉落加成须在 0–1000% 之间");
        if (DailyCera is < 0 or > 1_000_000 || DailyTokens is < 0 or > 1_000_000)
            throw new InvalidDataException("特权卡每日货币奖励超出范围");
        if (EffectiveRewards.Any(r => r.ItemId <= 0 || r.Quantity is < 1 or > 99999))
            throw new InvalidDataException("特权卡每日道具列表无效");
    }
}

internal sealed record OpsRaidRulesSettings(
    string CountMode = "entry",
    bool Phase2BonusEnabled = false,
    int Phase2BonusItemId = 840266003,
    OpsWeightedOption[]? AntonPhase2Weights = null,
    OpsWeightedOption[]? LukePhase2Weights = null,
    OpsWeightedOption[]? FiendwarPhase2Weights = null,
    OpsWeightedOption[]? PreyPhase2Weights = null,
    OpsRaidAdmissionRule[]? Rules = null)
{
    public OpsWeightedOption[] EffectiveAntonWeights => AntonPhase2Weights is { Length: > 0 } w ? w : [new(3, 85), new(4, 10), new(5, 5)];
    public OpsWeightedOption[] EffectiveLukeWeights => LukePhase2Weights is { Length: > 0 } w ? w : [new(8, 90), new(9, 7), new(10, 3)];
    public OpsWeightedOption[] EffectiveFiendwarWeights => FiendwarPhase2Weights is { Length: > 0 } w ? w : [new(8, 90), new(9, 7), new(10, 3)];
    public OpsWeightedOption[] EffectivePreyWeights => PreyPhase2Weights is { Length: > 0 } w ? w : [new(10, 90), new(12, 7), new(15, 3)];

    public void Validate()
    {
        if (CountMode is not ("entry" or "clear"))
            throw new InvalidDataException("团本次数计数模式须为 entry 或 clear");
        if (Phase2BonusItemId <= 0)
            throw new InvalidDataException("二阶段额外奖励道具 ID 无效");
        foreach (var group in new[] { EffectiveAntonWeights, EffectiveLukeWeights, EffectiveFiendwarWeights, EffectivePreyWeights })
        {
            if (group.Length == 0 || group.Any(x => x.Value < 0 || x.Weight < 0) || group.Sum(x => (long)x.Weight) <= 0)
                throw new InvalidDataException("团本二阶段权重表无效");
        }
    }
}

internal sealed record OpsEnchanterFeeSettings(
    bool Enabled = false,
    int GoldPerExp = 28117,
    int MaxExp = 1195)
{
    public void Validate()
    {
        if (GoldPerExp is < 0 or > 10_000_000)
            throw new InvalidDataException("附魔师每点经验金币消耗超出范围");
        if (MaxExp is < 1 or > 100_000)
            throw new InvalidDataException("附魔师收费经验上限超出范围");
    }

    public uint ComputeFeeGold(int beforeExp, int afterExp)
    {
        if (!Enabled || GoldPerExp <= 0) return 0;
        int clampedBefore = Math.Clamp(beforeExp, 0, MaxExp);
        int clampedAfter = Math.Clamp(afterExp, 0, MaxExp);
        int delta = Math.Max(0, clampedAfter - clampedBefore);
        if (delta == 0) return 0;
        long total = (long)delta * GoldPerExp;
        return total > uint.MaxValue ? uint.MaxValue : (uint)total;
    }
}

internal sealed record OpsEmblemExtractorSettings(
    bool Enabled = false,
    int ExtractorItemId = 10009990)
{
    public void Validate()
    {
        if (ExtractorItemId <= 0)
            throw new InvalidDataException("装扮徽章提取器道具 ID 无效");
    }
}

internal sealed record OpsEquipmentInheritanceSettings(
    bool Enabled = false,
    int MaterialId = 2675334,
    int MaterialCount = 1)
{
    public void Validate()
    {
        if (MaterialId <= 0 || MaterialCount is < 1 or > 999)
            throw new InvalidDataException("装备继承材料参数无效");
    }
}

internal sealed record OpsActivityControlSettings(
    string[]? DisabledIds = null,
    Dictionary<string, OpsDungeonSchedule>? DungeonSchedules = null);

internal sealed record OpsHelperSettings(
    bool AutoFire = true,
    bool AbyssLoop = true,
    bool QuickWarp = true,
    bool AutoPickup = true);

internal sealed record OpsRechargeSettings(
    bool Enabled = false,
    string Url = "");

internal sealed record OpsDungeonRule(
    int DungeonId,
    string Name,
    int CharDailyLimit = 0,
    int CharWeeklyLimit = 0,
    int AccountDailyLimit = 0,
    int AccountWeeklyLimit = 0,
    uint EntryGold = 0,
    int TicketItemId = 0,
    int TicketCount = 0,
    int KeepMaterialId = 0,
    int MonsterDamagePercent = 100);

internal sealed record OpsJobDamageRule(
    int Job,
    int GrowType,
    string Name,
    int DamagePercent = 100);

internal sealed record OpsEpicTitleBonus(
    int ItemId,
    string Name,
    int BonusCera = 0);

internal sealed record OpsRulesDocument(
    OpsServerSettings ServerSettings,
    OpsPrivilegeCardSettings PrivilegeCard,
    OpsRaidRulesSettings RaidRules,
    OpsEnchanterFeeSettings EnchanterFee,
    OpsEmblemExtractorSettings EmblemExtractor,
    OpsEquipmentInheritanceSettings EquipmentInheritance,
    OpsActivityControlSettings ActivityControl,
    OpsHelperSettings? HelperSettings = null,
    OpsRechargeSettings? RechargeSettings = null,
    OpsDungeonRule[]? DungeonRules = null,
    OpsJobDamageRule[]? JobDamageRules = null,
    OpsEpicTitleBonus[]? EpicTitleBonuses = null)
{
    public OpsHelperSettings EffectiveHelperSettings => HelperSettings ?? new OpsHelperSettings();
    public OpsRechargeSettings EffectiveRechargeSettings => RechargeSettings ?? new OpsRechargeSettings();
    public OpsDungeonRule[] EffectiveDungeonRules => DungeonRules ?? [];
    public OpsJobDamageRule[] EffectiveJobDamageRules => JobDamageRules ?? [];
    public OpsEpicTitleBonus[] EffectiveEpicTitleBonuses => EpicTitleBonuses ?? [];

    // 上游兼容默认（零侵入）
    public static OpsRulesDocument UpstreamDefault { get; } = new(
        new OpsServerSettings(),
        new OpsPrivilegeCardSettings(),
        new OpsRaidRulesSettings(),
        new OpsEnchanterFeeSettings(),
        new OpsEmblemExtractorSettings(),
        new OpsEquipmentInheritanceSettings(),
        new OpsActivityControlSettings([], []),
        new OpsHelperSettings(),
        new OpsRechargeSettings(),
        [], [], []);

    // 90 端「轮回」开服实配一键模板（严格对齐 live_global_config_20261201.json）
    public static OpsRulesDocument Preset90Samsara { get; } = new(
        new OpsServerSettings(
            ServerName: "轮回",
            NormalFatigueLimit: 188,
            BlackDiamondFatigueLimit: 328,
            MonsterDamagePercent: 70,
            HellEquipmentCountPercent: 150,
            EpicCeraRewardEnabled: true,
            EpicRewardCurrency: "cera",
            EpicCeraRewards: [50, 55, 60, 65, 70, 75, 80],
            EpicAnnouncement: true,
            ClearAnnouncement: true,
            InfiniteAbyssAnnouncement: true,
            IncompleteAnnouncement: true,
            AutoGuildEnabled: true,
            AutoGuildId: 1,
            GuildLeaveDisabled: true,
            NpcAvatarSell: true,
            NpcPetSell: true,
            AllowMailDiscard: true,
            DailyCharacterLimit: -1,
            PartyMonsterExpPercent: 100,
            DragonRobeEffectsEnabled: true),
        new OpsPrivilegeCardSettings(
            Enabled: true,
            AccountShared: true,
            GoldDropPercent: 150,
            HellEpicPercent: 100,
            IndependentDropPercent: 50,
            DailyGold: 5_000_000,
            DailyCera: 5000,
            DailyTokens: 0,
            DailyRewards: [new(2683400, 5), new(2682582, 30), new(3326, 100), new(15, 5), new(1, 10)]),
        new OpsRaidRulesSettings(
            CountMode: "entry",
            Phase2BonusEnabled: true,
            Phase2BonusItemId: 840266003,
            AntonPhase2Weights: [new(3, 85), new(4, 10), new(5, 5)],
            LukePhase2Weights: [new(8, 90), new(9, 7), new(10, 3)],
            FiendwarPhase2Weights: [new(8, 90), new(9, 7), new(10, 3)],
            PreyPhase2Weights: [new(10, 90), new(12, 7), new(15, 3)],
            Rules: [
                new("anton", [1, 2, 3, 4, 5, 6, 0], 4, "06:00", 60, 10, 30, 10),
                new("luke", [1, 2, 3, 4, 5, 6, 0], 4, "06:00", 60, 10, 20, 10),
                new("fiendwar", [1, 2, 3, 4, 5, 6, 0], 4, "06:00", 60, 10, 20, 10),
                new("prey", [1, 2, 3, 4, 5, 6, 0], 4, "06:00", 60, 10, 20, 10)
            ]),
        new OpsEnchanterFeeSettings(Enabled: true, GoldPerExp: 28117, MaxExp: 1195),
        new OpsEmblemExtractorSettings(Enabled: true, ExtractorItemId: 10009990),
        new OpsEquipmentInheritanceSettings(Enabled: true, MaterialId: 2675334, MaterialCount: 1),
        new OpsActivityControlSettings(
            DisabledIds: ["bull_legion", "buycount_national", "buycount_special", "buycount_spring", "calendar:10047", "dark_elf_trial", "heras_assault", "insect_habitat", "level_reservation", "weekly_attendance"],
            DungeonSchedules: new()
            {
                ["bull_legion"] = new("always", [], "00:00", "24:00"),
                ["dark_elf_trial"] = new("always", [], "00:00", "24:00"),
                ["heras_assault"] = new("always", [], "00:00", "24:00"),
                ["insect_habitat"] = new("always", [], "00:00", "24:00"),
                ["southern_altar"] = new("always", [], "00:00", "24:00")
            }),
        new OpsHelperSettings(AutoFire: true, AbyssLoop: true, QuickWarp: true, AutoPickup: true),
        new OpsRechargeSettings(Enabled: false, Url: ""),
        [], [], []);

    public void Validate()
    {
        (ServerSettings ?? throw new InvalidDataException("缺少 serverSettings")).Validate();
        (PrivilegeCard ?? throw new InvalidDataException("缺少 privilegeCard")).Validate();
        (RaidRules ?? throw new InvalidDataException("缺少 raidRules")).Validate();
        (EnchanterFee ?? throw new InvalidDataException("缺少 enchanterFee")).Validate();
        (EmblemExtractor ?? throw new InvalidDataException("缺少 emblemExtractor")).Validate();
        (EquipmentInheritance ?? throw new InvalidDataException("缺少 equipmentInheritance")).Validate();
        if (ActivityControl is null) throw new InvalidDataException("缺少 activityControl");
        if (EffectiveDungeonRules.Any(r => r.DungeonId <= 0 || r.MonsterDamagePercent is < 0 or > 10000))
            throw new InvalidDataException("指定副本规则参数无效");
        if (EffectiveJobDamageRules.Any(r => r.DamagePercent is < 0 or > 10000))
            throw new InvalidDataException("职业伤害倍率须在 0–10000% 之间");
    }

    public static int RollWeighted(OpsWeightedOption[] options, Func<int, int> next)
    {
        int totalWeight = 0;
        foreach (var opt in options) totalWeight = checked(totalWeight + opt.Weight);
        if (totalWeight <= 0) return 0;
        int roll = next(totalWeight);
        foreach (var opt in options)
        {
            if (roll < opt.Weight) return opt.Value;
            roll -= opt.Weight;
        }
        return options[^1].Value;
    }
}

internal sealed class OpsRulesSettings
{
    volatile OpsRulesDocument current = OpsRulesDocument.UpstreamDefault;
    volatile ImmutableHashSet<string> activePrivilegeAccounts = ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase);

    public OpsRulesDocument Current => current;

    public void Replace(OpsRulesDocument document)
    {
        document.Validate();
        current = document;
    }

    public void ReplacePrivilegeAccounts(IEnumerable<string> accounts)
    {
        var set = accounts.Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        activePrivilegeAccounts = set;
    }

    public bool HasActivePrivilege(string? account)
        => !string.IsNullOrWhiteSpace(account) && activePrivilegeAccounts.Contains(account.Trim());

    public string[] GetPrivilegeAccounts() => activePrivilegeAccounts.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

    public (ushort OrdinaryMax, ushort BlackDiamondMax) FatigueLimits()
    {
        var s = current.ServerSettings;
        return ((ushort)Math.Clamp(s.NormalFatigueLimit, 1, 999),
            (ushort)Math.Clamp(s.BlackDiamondFatigueLimit, s.NormalFatigueLimit, 999));
    }
}
