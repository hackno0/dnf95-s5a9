using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpsControlCenter.Services;

public sealed record FruitTileDef(
    int Index, int Row, int Col, string Symbol, string Name, int Multiplier, bool IsSmall, bool IsLuck, string Tone);

public sealed record FruitSymbolDef(string Key, string Name, int BigMult, int SmallMult);

public sealed class FruitMachineConfig
{
    public bool Enabled { get; set; } = true;
    public int CeraPerPoint { get; set; } = 100; // 1 积分 = 100 点券（GM 可热改 1~100000）
    public int DailyLimit { get; set; } = 0; // 0 = 不限次数
    public int MaxBetPerSymbol { get; set; } = 99;
    public int MaxTotalBet { get; set; } = 500;
    public int[] BetSteps { get; set; } = [1, 5, 10, 50];
    public int JackpotMinMultiplier { get; set; } = 30;
    public int JackpotMinPoints { get; set; } = 300;
    public bool BroadcastToGame { get; set; } = true;
    public string Preset { get; set; } = "standard"; // conservative | standard | generous | welfare | custom
    public int[] TileWeights { get; set; } = [.. FruitMachineService.StandardTileWeights];
    public FruitLuckWeights LuckWeights { get; set; } = new();
}

public sealed class FruitLuckWeights
{
    public int TripleRandom { get; set; } = 42;
    public int SmallThree { get; set; } = 22;
    public int BigThree { get; set; } = 8;
    public int BigFour { get; set; } = 12;
    public int Train { get; set; } = 8;
    public int Empty { get; set; } = 8;
}

public sealed record FruitConfigEnvelope(long Revision, string UpdatedBy, long UpdatedAt, FruitMachineConfig Config);

public sealed record FruitHitDetail(int TileIndex, string Symbol, string TileName, int Multiplier, int Bet, int WinPoints);

public sealed record FruitSpinResult(
    bool Ok,
    string? Error,
    long SpinId,
    int LandingIndex,
    string LandingSymbol,
    string LandingName,
    string BonusType,
    string BonusLabel,
    int[] ChaseWheelIndices,
    FruitHitDetail[] Hits,
    int TotalBet,
    int TotalWin,
    int NetWin,
    int CeraPerPoint,
    int CostCera,
    int PayoutCera,
    long NewCeraBalance,
    long NewPointsBalance,
    int TodayUsed,
    int DailyLimit,
    bool IsJackpot,
    string JackpotText);

public sealed class FruitMachineService(OpsDatabase db, DfoGmProxy proxy)
{
    private const string ConfigKey = "fruit_machine:config";
    private readonly ConcurrentDictionary<string, SemaphoreSlim> accountLocks = new(StringComparer.OrdinalIgnoreCase);

    // 8 个标准押注图标（顺序 100% 对齐经典水果机底栏：BAR / 77 / 双星 / 西瓜 / 铃铛 / 柠檬 / 橙子 / 苹果）
    public static readonly FruitSymbolDef[] Symbols =
    [
        new("bar", "BAR", 120, 50),
        new("seven", "77", 40, 3),
        new("star", "双星", 30, 3),
        new("watermelon", "西瓜", 20, 3),
        new("bell", "铃铛", 15, 3),
        new("lemon", "柠檬", 10, 3),
        new("orange", "橙子", 10, 3),
        new("apple", "苹果", 5, 3)
    ];

    // 24 格经典环形盘面（7×7 外圈顺时针 0..23，100% 复刻截图布局与倍率）
    public static readonly FruitTileDef[] Board =
    [
        // Top row (0..6): 左 -> 右
        new(0, 0, 0, "orange", "大橙子", 10, false, false, "teal"),
        new(1, 0, 1, "bell", "大铃铛", 15, false, false, "green"),
        new(2, 0, 2, "bar", "小BAR", 50, true, false, "dark"),
        new(3, 0, 3, "bar", "大BAR", 120, false, false, "gold"),
        new(4, 0, 4, "apple", "大苹果", 5, false, false, "crimson"),
        new(5, 0, 5, "apple", "小苹果", 3, true, false, "rose"),
        new(6, 0, 6, "lemon", "大柠檬", 10, false, false, "cyan"),
        // Right col (7..11): 上 -> 下
        new(7, 1, 6, "watermelon", "大西瓜", 20, false, false, "emerald"),
        new(8, 2, 6, "watermelon", "小西瓜", 3, true, false, "mint"),
        new(9, 3, 6, "luck_green", "GOOD LUCK!", 0, false, true, "luck_green"),
        new(10, 4, 6, "apple", "大苹果", 5, false, false, "crimson"),
        new(11, 5, 6, "orange", "小橙子", 3, true, false, "amber"),
        // Bottom row (12..18): 右 -> 左
        new(12, 6, 6, "orange", "大橙子", 10, false, false, "teal"),
        new(13, 6, 5, "bell", "大铃铛", 15, false, false, "blue"),
        new(14, 6, 4, "seven", "小77", 3, true, false, "scarlet"),
        new(15, 6, 3, "seven", "大77", 40, false, false, "ruby"),
        new(16, 6, 2, "apple", "大苹果", 5, false, false, "crimson"),
        new(17, 6, 1, "lemon", "小柠檬", 3, true, false, "lime"),
        new(18, 6, 0, "lemon", "大柠檬", 10, false, false, "teal"),
        // Left col (19..23): 下 -> 上
        new(19, 5, 0, "star", "大双星", 30, false, false, "sky"),
        new(20, 4, 0, "star", "小双星", 3, true, false, "rose"),
        new(21, 3, 0, "luck_red", "GOOD LUCK!", 0, false, true, "luck_red"),
        new(22, 2, 0, "apple", "大苹果", 5, false, false, "crimson"),
        new(23, 1, 0, "bell", "小铃铛", 3, true, false, "amber")
    ];

    // 默认标准权重（总和 1000，均匀押注理论 RTP ≈ 93.4%）
    public static readonly int[] StandardTileWeights =
    [
        30, 20, 6, 3, 50, 85, 30,
        28, 75, 21, 50, 85,
        30, 20, 55, 13, 50, 85, 30,
        18, 65, 21, 50, 80
    ];

    public static int[] PresetWeights(string preset) => preset.Trim().ToLowerInvariant() switch
    {
        // 保守 ~85% RTP（偏小奖，更稳健抽水）
        "conservative" =>
        [
            26, 17, 4, 2, 46, 98, 26,
            23, 86, 16, 46, 98,
            26, 17, 66, 10, 46, 98, 26,
            15, 76, 16, 46, 90
        ],
        // 爽玩 ~100% RTP（公平零抽水娱乐局）
        "generous" =>
        [
            34, 23, 7, 4, 52, 74, 34,
            31, 66, 25, 52, 74,
            34, 23, 46, 15, 52, 74, 34,
            20, 58, 25, 52, 71
        ],
        // 福利 ~110% RTP（活动狂欢放水）
        "welfare" =>
        [
            38, 26, 9, 5, 54, 62, 38,
            35, 56, 30, 54, 62,
            38, 26, 38, 18, 54, 62, 38,
            23, 48, 30, 54, 62
        ],
        _ => [.. StandardTileWeights]
    };

    public FruitConfigEnvelope GetConfigEnvelope()
    {
        string? raw = db.GetKv(ConfigKey);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var env = JsonSerializer.Deserialize<FruitConfigEnvelope>(raw, OpsControlOptions.Json);
                if (env?.Config is not null)
                {
                    NormalizeConfig(env.Config);
                    return env;
                }
            }
            catch { }
        }
        var def = new FruitMachineConfig();
        NormalizeConfig(def);
        return new FruitConfigEnvelope(1, "system", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), def);
    }

    public bool IsEnabled() => GetConfigEnvelope().Config.Enabled;

    public (bool Ok, string? Error, FruitConfigEnvelope? Saved) SaveConfig(long? expectedRevision, FruitMachineConfig incoming, string updatedBy)
    {
        var cur = GetConfigEnvelope();
        if (expectedRevision is > 0 && expectedRevision.Value != cur.Revision)
            return (false, $"配置版本冲突（当前 rev={cur.Revision}，提交 rev={expectedRevision.Value}），请刷新后重试", cur);

        NormalizeConfig(incoming);
        var next = new FruitConfigEnvelope(cur.Revision + 1, updatedBy, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), incoming);
        db.SetKv(ConfigKey, JsonSerializer.Serialize(next, OpsControlOptions.Json));
        return (true, null, next);
    }

    private static void NormalizeConfig(FruitMachineConfig cfg)
    {
        cfg.CeraPerPoint = Math.Clamp(cfg.CeraPerPoint, 1, 1_000_000);
        cfg.DailyLimit = Math.Clamp(cfg.DailyLimit, 0, 100_000);
        cfg.MaxBetPerSymbol = Math.Clamp(cfg.MaxBetPerSymbol, 1, 9999);
        cfg.MaxTotalBet = Math.Clamp(cfg.MaxTotalBet, 1, 50_000);
        cfg.JackpotMinMultiplier = Math.Clamp(cfg.JackpotMinMultiplier, 5, 500);
        cfg.JackpotMinPoints = Math.Clamp(cfg.JackpotMinPoints, 10, 1_000_000);
        if (cfg.BetSteps is null || cfg.BetSteps.Length == 0)
            cfg.BetSteps = [1, 5, 10, 50];
        if (cfg.TileWeights is null || cfg.TileWeights.Length != 24)
            cfg.TileWeights = PresetWeights(cfg.Preset);
        for (int i = 0; i < 24; i++)
            cfg.TileWeights[i] = Math.Clamp(cfg.TileWeights[i], 0, 10_000);
        if (cfg.TileWeights.Sum() <= 0)
            cfg.TileWeights = [.. StandardTileWeights];
        cfg.LuckWeights ??= new FruitLuckWeights();
    }

    // 实时数学理论 RTP（按 8 图标均押 1 分时的期望返奖率百分比）
    public static double CalculateTheoreticalRtp(FruitMachineConfig cfg)
    {
        int totalWeight = cfg.TileWeights.Sum();
        if (totalWeight <= 0) return 0;

        // 估算单次 GOOD LUCK! 追奖的期望倍率之和
        var lw = cfg.LuckWeights;
        int lwSum = Math.Max(1, lw.TripleRandom + lw.SmallThree + lw.BigThree + lw.BigFour + lw.Train + lw.Empty);
        double expectedLuckMultSum =
            (lw.TripleRandom * 18.0 + // 随机 3 盏非 BAR 常规灯平均和约 18x
             lw.SmallThree * 35.0 +   // 橙子10 + 柠檬10 + 铃铛15 = 35x
             lw.BigThree * 90.0 +     // 西瓜20 + 双星30 + 77(40) = 90x
             lw.BigFour * 20.0 +      // 4 苹果 ×5 = 20x
             lw.Train * 28.0 +        // 连续 3~4 盏灯平均约 28x
             lw.Empty * 0.0) / lwSum;

        double expectedReturnForUniform8 = 0;
        for (int i = 0; i < 24; i++)
        {
            double p = (double)cfg.TileWeights[i] / totalWeight;
            expectedReturnForUniform8 += p * (Board[i].IsLuck ? expectedLuckMultSum : Board[i].Multiplier);
        }
        return Math.Round((expectedReturnForUniform8 / 8.0) * 100.0, 2);
    }

    public async Task<(bool Ok, long Cera, string? ActiveChar, List<string> Characters, string? Error)> QueryAccountCeraAsync(
        string account, string? preferredChar, CancellationToken ct)
    {
        var chars = new List<string>();
        using var charDoc = await proxy.GetJsonAsync($"/api/accounts/{Uri.EscapeDataString(account)}/characters", ct);
        if (charDoc is null)
            return (false, 0, null, chars, "游戏服务端暂不可用");

        if (charDoc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var ch in charDoc.RootElement.EnumerateArray())
            {
                if (ch.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } cn)
                    chars.Add(cn);
            }
        }
        if (chars.Count == 0)
            return (false, 0, null, chars, "当前账号尚未创建角色，请先进入游戏创建角色后再游玩水果机");

        string targetChar = !string.IsNullOrWhiteSpace(preferredChar) && chars.Contains(preferredChar, StringComparer.Ordinal)
            ? preferredChar
            : chars[0];

        using var walletDoc = await proxy.GetJsonAsync(
            $"/api/characters/{Uri.EscapeDataString(account)}/{Uri.EscapeDataString(targetChar)}/wallet", ct);
        if (walletDoc is null)
            return (false, 0, targetChar, chars, "读取角色钱包失败，请稍后重试");

        long cera = ExtractCeraFromWallet(walletDoc.RootElement);
        return (true, cera, targetChar, chars, null);
    }

    private static long ExtractCeraFromWallet(JsonElement root)
    {
        JsonElement target = root;
        if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
            target = dataEl;
        if (target.TryGetProperty("currencies", out var curArr) && curArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in curArr.EnumerateArray())
            {
                if (row.TryGetProperty("key", out var k) && k.GetString() == "cera" &&
                    row.TryGetProperty("amount", out var amt))
                {
                    return amt.GetInt64();
                }
            }
        }
        return 0;
    }

    public async Task<FruitSpinResult> SpinAsync(
        string account, string? characterName, Dictionary<string, int> rawBets, CancellationToken ct)
    {
        string acct = account.Trim().ToLowerInvariant();
        var sem = accountLocks.GetOrAdd(acct, _ => new SemaphoreSlim(1, 1));
        if (!await sem.WaitAsync(TimeSpan.FromSeconds(5), ct))
            return Fail("上一局仍在结算中，请稍候再点");

        try
        {
            var cfg = GetConfigEnvelope().Config;
            if (!cfg.Enabled)
                return Fail("幸运水果机当前已由管理员暂停开放");

            int todayUsed = db.CountFruitSpinsToday(acct);
            if (cfg.DailyLimit > 0 && todayUsed >= cfg.DailyLimit)
                return Fail($"今日游玩次数已达上限（{todayUsed}/{cfg.DailyLimit} 次）");

            // 严格规范化 8 图标押注
            var bets = new Dictionary<string, int>(StringComparer.Ordinal);
            int totalBet = 0;
            foreach (var sym in Symbols)
            {
                int v = rawBets.TryGetValue(sym.Key, out int rawVal) ? rawVal : 0;
                if (v < 0 || v > cfg.MaxBetPerSymbol)
                    return Fail($"单图标【{sym.Name}】押注须在 0~{cfg.MaxBetPerSymbol} 之间");
                bets[sym.Key] = v;
                totalBet += v;
            }
            if (totalBet <= 0)
                return Fail("请先点击下方水果图标押注后再开始");
            if (totalBet > cfg.MaxTotalBet)
                return Fail($"单局总押注不能超过 {cfg.MaxTotalBet} 分（当前已押 {totalBet} 分）");

            long costCeraLong = (long)totalBet * cfg.CeraPerPoint;
            if (costCeraLong <= 0 || costCeraLong > int.MaxValue)
                return Fail("押注金额溢出");
            int costCera = (int)costCeraLong;

            // 确定有效角色名
            var (walletOk, curCera, activeChar, _, walletErr) = await QueryAccountCeraAsync(acct, characterName, ct);
            if (!walletOk || string.IsNullOrEmpty(activeChar))
                return Fail(walletErr ?? "读取角色信息失败");

            if (curCera < costCera)
                return Fail($"点券余额不足（需要 {costCera:N0} 点券 = {totalBet} 分，当前仅有 {curCera:N0} 点券 = {curCera / cfg.CeraPerPoint} 分）");

            // 1. 原子扣除押注点券（经 DfoServer 在线 GameSession / Repository 原子提交，余额不足会直接拒绝）
            var (subOk, subDetail) = await proxy.PostJsonAsync("/api/account-currency", new
            {
                account = acct,
                key = "cera",
                op = "sub",
                amount = costCera,
                confirm = true
            }, ct);
            if (!subOk)
                return Fail("扣除点券失败：" + subDetail);

            long balanceAfterSub = ParseCeraFromPostDetail(subDetail, Math.Max(0, curCera - costCera));

            // 2. 密码学安全随机摇奖 + GOOD LUCK 幸运追奖计算
            int landingIdx = RollWeightedIndex(cfg.TileWeights);
            var landingTile = Board[landingIdx];

            string bonusType = "";
            string bonusLabel = "";
            int[] chaseWheel = [];
            var hitTiles = new List<FruitTileDef>();

            if (!landingTile.IsLuck)
            {
                hitTiles.Add(landingTile);
            }
            else
            {
                (bonusType, bonusLabel, chaseWheel, var bonusTiles) = RollGoodLuckBonus(cfg.LuckWeights);
                hitTiles.AddRange(bonusTiles);
            }

            // 计算命中详情与总返分（全程使用 long 防极端倍投乘法溢出）
            var hits = new List<FruitHitDetail>();
            long totalWinLong = 0;
            int maxMult = 0;
            foreach (var t in hitTiles)
            {
                int betOnSym = bets.TryGetValue(t.Symbol, out int b) ? b : 0;
                long winPtsLong = (long)betOnSym * t.Multiplier;
                int winPts = (int)Math.Min(int.MaxValue, winPtsLong);
                totalWinLong += winPtsLong;
                if (winPtsLong > 0 && t.Multiplier > maxMult) maxMult = t.Multiplier;
                hits.Add(new FruitHitDetail(t.Index, t.Symbol, t.Name, t.Multiplier, betOnSym, winPts));
            }
            int totalWin = (int)Math.Min(int.MaxValue, totalWinLong);
            if (maxMult == 0 && hitTiles.Count > 0)
                maxMult = hitTiles.Max(h => h.Multiplier);

            int payoutCera = 0;
            long finalCera = balanceAfterSub;
            bool payoutDeferred = false;
            if (totalWinLong > 0)
            {
                long payoutLong = totalWinLong * cfg.CeraPerPoint;
                payoutCera = (int)Math.Min(int.MaxValue, payoutLong);
                bool addOk = false;
                string addDetail = "";
                int[] retryDelaysMs = [150, 400];
                for (int attempt = 0; attempt <= retryDelaysMs.Length; attempt++)
                {
                    // 已扣款且结果已产生，发放点券独立于 HTTP 请求取消令牌，避免前端断连导致漏发奖金。
                    (addOk, addDetail) = await proxy.PostJsonAsync("/api/account-currency", new
                    {
                        account = acct,
                        key = "cera",
                        op = "add",
                        amount = payoutCera,
                        confirm = true
                    }, CancellationToken.None);
                    if (addOk) break;
                    if (attempt < retryDelaysMs.Length)
                        await Task.Delay(retryDelaysMs[attempt], CancellationToken.None);
                }
                if (addOk)
                {
                    finalCera = ParseCeraFromPostDetail(addDetail, balanceAfterSub + payoutCera);
                }
                else
                {
                    payoutDeferred = true;
                    // 极少数异常时记录审计，确保不丢失中奖线索
                    db.AppendAudit("fruit-machine", "payout-failed", $"{acct}/{activeChar}", $"winPts={totalWin}, payoutCera={payoutCera}, err={addDetail}", false);
                }
            }

            bool hasHitWin = totalWin > 0;
            bool isJackpot = hasHitWin && (
                maxMult >= cfg.JackpotMinMultiplier ||
                totalWin >= cfg.JackpotMinPoints ||
                bonusType is "big_three" or "big_four" or "train");

            string jackpotText = "";
            if (isJackpot)
            {
                string hitDesc = !string.IsNullOrEmpty(bonusLabel)
                    ? $"【幸运追奖·{bonusLabel}】"
                    : $"【{landingTile.Name} ×{landingTile.Multiplier}】";
                jackpotText = $"恭喜勇士「{activeChar}」在幸运水果机命中 {hitDesc}，赢得 {totalWin:N0} 积分（{payoutCera:N0} 点券）！";
            }
            if (payoutDeferred)
            {
                jackpotText = string.IsNullOrEmpty(jackpotText)
                    ? "（奖金入账暂延迟，系统已记录流水，请联系管理员补发）"
                    : jackpotText + "（奖金入账暂延迟，系统已记录流水，请联系管理员补发）";
            }

            string betsJson = JsonSerializer.Serialize(bets, OpsControlOptions.Json);
            string hitsJson = JsonSerializer.Serialize(hits, OpsControlOptions.Json);
            long spinId = db.RecordFruitSpin(
                acct, activeChar, betsJson, totalBet, totalWin, cfg.CeraPerPoint,
                landingIdx, bonusType, bonusLabel, hitsJson, maxMult, isJackpot, jackpotText);

            if (isJackpot && cfg.BroadcastToGame && !string.IsNullOrEmpty(jackpotText))
            {
                _ = proxy.BroadcastAsync("all", "【幸运水果机】" + jackpotText, CancellationToken.None);
            }

            return new FruitSpinResult(
                Ok: true,
                Error: null,
                SpinId: spinId,
                LandingIndex: landingIdx,
                LandingSymbol: landingTile.Symbol,
                LandingName: landingTile.Name,
                BonusType: bonusType,
                BonusLabel: bonusLabel,
                ChaseWheelIndices: chaseWheel,
                Hits: [.. hits],
                TotalBet: totalBet,
                TotalWin: totalWin,
                NetWin: totalWin - totalBet,
                CeraPerPoint: cfg.CeraPerPoint,
                CostCera: costCera,
                PayoutCera: payoutCera,
                NewCeraBalance: finalCera,
                NewPointsBalance: finalCera / cfg.CeraPerPoint,
                TodayUsed: todayUsed + 1,
                DailyLimit: cfg.DailyLimit,
                IsJackpot: isJackpot,
                JackpotText: jackpotText);
        }
        finally
        {
            sem.Release();
        }
    }

    private static FruitSpinResult Fail(string error) =>
        new(false, error, 0, 0, "", "", "", "", [], [], 0, 0, 0, 100, 0, 0, 0, 0, 0, 0, false, "");

    private static long ParseCeraFromPostDetail(string detail, long fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(detail);
            long val = ExtractCeraFromWallet(doc.RootElement);
            return val > 0 || detail.Contains("\"amount\":0", StringComparison.Ordinal) ? val : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static int RollWeightedIndex(int[] weights)
    {
        int sum = 0;
        for (int i = 0; i < weights.Length; i++) sum += Math.Max(0, weights[i]);
        if (sum <= 0) return 0;
        int roll = RandomNumberGenerator.GetInt32(sum);
        int acc = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            acc += Math.Max(0, weights[i]);
            if (roll < acc) return i;
        }
        return weights.Length - 1;
    }

    private static (string BonusType, string BonusLabel, int[] ChaseWheel, List<FruitTileDef> Tiles) RollGoodLuckBonus(FruitLuckWeights lw)
    {
        int[] w =
        [
            Math.Max(0, lw.TripleRandom),
            Math.Max(0, lw.SmallThree),
            Math.Max(0, lw.BigThree),
            Math.Max(0, lw.BigFour),
            Math.Max(0, lw.Train),
            Math.Max(0, lw.Empty)
        ];
        int choice = RollWeightedIndex(w);

        switch (choice)
        {
            case 0: // 幸运三连灯：随机抽 3 盏不重复的常规灯（不含大BAR，小中大水果混搭）
            {
                int[] pool = [0, 1, 4, 5, 6, 7, 8, 10, 11, 12, 13, 14, 16, 17, 18, 20, 22, 23];
                var picked = PickDistinct(pool, 3);
                return ("triple_random", "幸运三连灯", picked, picked.Select(i => Board[i]).ToList());
            }
            case 1: // 小三元：橙子×10 + 柠檬×10 + 铃铛×15
            {
                int[] idx = [0, 6, 1];
                return ("small_three", "小三元", idx, idx.Select(i => Board[i]).ToList());
            }
            case 2: // 大三元：西瓜×20 + 双星×30 + 大77×40
            {
                int[] idx = [7, 19, 15];
                return ("big_three", "大三元", idx, idx.Select(i => Board[i]).ToList());
            }
            case 3: // 大四喜：4 颗大苹果 ×5
            {
                int[] idx = [4, 10, 16, 22];
                return ("big_four", "大四喜", [4, 10, 16], idx.Select(i => Board[i]).ToList());
            }
            case 4: // 幸运开火车：连续 3~4 盏非幸运格灯
            {
                int len = RandomNumberGenerator.GetInt32(3, 5); // 3 or 4
                int start = RandomNumberGenerator.GetInt32(24);
                var list = new List<int>();
                for (int step = 0; step < 24 && list.Count < len; step++)
                {
                    int idx = (start + step) % 24;
                    if (!Board[idx].IsLuck && idx != 3) // 火车不含 ×120 大BAR 防爆盘
                        list.Add(idx);
                }
                return ("train", $"幸运开火车({list.Count}连灯)", list.Take(3).ToArray(), list.Select(i => Board[i]).ToList());
            }
            default: // 幸运落空
                return ("empty", "差一点就中啦", [], []);
        }
    }

    private static int[] PickDistinct(int[] pool, int count)
    {
        var copy = (int[])pool.Clone();
        for (int i = copy.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }
        return copy[..Math.Min(count, copy.Length)];
    }
}
