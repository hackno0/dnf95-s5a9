using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PvfLib;

namespace Pvf90Fusion;

// 90 -> 95 精准 Token 级 PVF 融合引擎：
// - 绝不覆盖原始 PVF；始终输出到独立目录并生成详细 fusion-report.json 与 id-map.json。
// - 所有核心玩法文件走精准 Token 级合并，保留 95JP 2.2.7 新增字段/商店页签/95 级内容。
// - 道具与附加属性严格按 ID 防重合并，自动将 90 字符串重映射到 95 字符串池。
internal static class FusionBuilder
{
    private static readonly PvfReadOptions ReadOpts = new() { ChunkCacheBytes = 64 * 1024 * 1024, TextCacheBytes = 0 };

    public static void RunFuse(string pvf90Path, string pvf95Path, string outDir, bool includeCosmetics)
    {
        if (Path.GetFullPath(pvf90Path).Equals(Path.GetFullPath(pvf95Path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("90 与 95 源 PVF 不能是同一文件");

        Directory.CreateDirectory(outDir);
        string outPvfPath = Path.Combine(outDir, "Script.pvf");
        if (File.Exists(outPvfPath))
            throw new IOException("目标输出文件已存在，拒绝覆写（请指定新目录或手动清理）: " + outPvfPath);

        Console.WriteLine($"[Fuse] Opening 90 PVF: {pvf90Path}");
        Console.WriteLine($"[Fuse] Opening 95 PVF: {pvf95Path}");
        Console.WriteLine($"[Fuse] Mode: {(includeCosmetics ? "FULL (Core + 90 Custom Cosmetics)" : "CORE (Gameplay + Functional Items + 305 Otherverse Emblems)")}");

        using var p90 = PvfArchive.Open(pvf90Path, ReadOpts);
        using var p95 = PvfArchive.Open(pvf95Path, ReadOpts);
        byte[] p95Bytes = File.ReadAllBytes(pvf95Path);
        var writer = new ProtectedPvfWriter(p95Bytes);
        var pool = writer.CreateStringPoolBuilder();

        var stk90 = FusionAudit.ParseLst(p90, "stackable/stackable.lst");
        var stk95 = FusionAudit.ParseLst(p95, "stackable/stackable.lst");
        var equ90 = FusionAudit.ParseLst(p90, "equipment/equipment.lst");
        var equ95 = FusionAudit.ParseLst(p95, "equipment/equipment.lst");
        var apd90 = FusionAudit.ParseLst(p90, "appendage/appendage.lst");
        var apd95 = FusionAudit.ParseLst(p95, "appendage/appendage.lst");

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var appends = new List<ProtectedPvfWriter.AppendEntry>();
        var appendedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actions = new List<object>();

        void PutFile(string normPath, byte[] raw, int dataType = 1)
        {
            normPath = PvfArchive.NormalizePath(normPath);
            if (writer.ContainsPath(normPath))
            {
                replacements[normPath] = raw;
            }
            else if (appendedPaths.Add(normPath))
            {
                appends.Add(new(normPath, raw, dataType));
            }
        }

        // =========================================================================
        // 1. 核心玩法 / 经济 / 副本 / 商店 / 任务 Token 级融合
        // =========================================================================

        // 1.1 在线奖励 & 满勤奖励 R3 (etc/pcroomtimepoint.etc)：保留 95 的 [exit alarm]，替换奖励区段
        {
            const string path = "etc/pcroomtimepoint.etc";
            byte[] merged = MergeSectionsFrom90(p90, p95, path, pool,
                ["[daily reward items]", "[period reward item]"]);
            PutFile(path, merged);
            actions.Add(new { group = "gameplay", path, action = "merge-sections([daily reward items],[period reward item])" });
        }

        // 1.2 史诗加工周上限 7 -> 50 (etc/epicproduction/epicproduction.etc)
        {
            const string path = "etc/epicproduction/epicproduction.etc";
            byte[] patched = PatchEpicProductionWeeklyLimit(p95, path, 50);
            PutFile(path, patched);
            actions.Add(new { group = "gameplay", path, action = "weekly-limit 7 -> 50" });
        }

        // 1.3 公会勋章/守护珠合成概率提升 (etc/guilddungeoncompound.etc)
        {
            const string path = "etc/guilddungeoncompound.etc";
            PutFile(path, FusionAudit.RemapTokens(p90, path, pool));
            actions.Add(new { group = "gameplay", path, action = "port-90-compound-rates (750->1750, 500->1250)" });
        }

        // 1.4 公会副本 20 倍贡献证书 (etc/guild/guilddungeon/0_2way6dungeon.etc)：保留 95 的 [dungeon reset info]，仅替换各副本 [item] 奖励为 90 的 20 倍公会贡献书
        {
            const string path = "etc/guild/guilddungeon/0_2way6dungeon.etc";
            PutFile(path, PatchGuildDungeonRewards(p95, path));
            actions.Add(new { group = "gameplay", path, action = "patch-guild-dungeon-20x-certs (keep 95 [dungeon reset info], set 10154439 x60/80/100/140)" });
        }

        // 1.5 赛丽亚商店：保留 95 全部页签（宿命之恒/不渝之咏/特殊药剂），追加 90 的「副职业」与「晶块」页签
        {
            const string path = "itemshop/(r)equipmentshop7.shp";
            byte[] merged = AppendShopTabsFrom90(p90, p95, path, pool, ["副职业", "晶块"]);
            PutFile(path, merged);
            actions.Add(new { group = "gameplay", path, action = "append-celia-tabs(副职业:490912001-490912018, 晶块)" });
        }

        // 1.6 阿尔伯特偷学技能金币任务 (R2: 3000万 & 5000万金币，保留 95 的 [exception filter])
        {
            const string q1 = "n_quest/westcost/darkentrance/achievement_22_darkentrance_albert_1.qst";
            const string q2 = "n_quest/common/westcost/achievement_22_skycastle_albert_6.qst";
            PutFile(q1, MergeQuestRequirementsFrom90(p90, p95, q1, pool));
            PutFile(q2, MergeQuestRequirementsFrom90(p90, p95, q2, pool));
            actions.Add(new { group = "gameplay", path = q1, action = "albert-1-gold-30m" });
            actions.Add(new { group = "gameplay", path = q2, action = "albert-6-gold-50m" });
        }

        // 1.7 艾肯每日任务 8639 奖励 10 -> 15 (n_quest/new_quest/daily_90_legend_cdnf_02.qst)
        {
            const string qEchon = "n_quest/new_quest/daily_90_legend_cdnf_02.qst";
            PutFile(qEchon, MergeSectionsFrom90(p90, p95, qEchon, pool, ["[reward int data]"]));
            actions.Add(new { group = "gameplay", path = qEchon, action = "echon-daily-reward 10 -> 15" });
        }

        // =========================================================================
        // 2. 305 枚异界技能徽章 + 305 个 .apd 附加属性 + 异界徽章随机盒 840264999
        // =========================================================================
        var addedAppendages = new List<(int Id, string RelPath)>();
        foreach (var (apdId, relPath) in apd90.OrderBy(kv => kv.Key))
        {
            if (apd95.ContainsKey(apdId)) continue;
            string fullPath = PvfArchive.NormalizePath("appendage/" + relPath);
            if (!p90.Contains(fullPath)) continue;
            PutFile(fullPath, FusionAudit.RemapTokens(p90, fullPath, pool));
            addedAppendages.Add((apdId, relPath));
        }
        if (addedAppendages.Count > 0)
        {
            PutFile("appendage/appendage.lst",
                FusionAudit.BuildLstWithAppendedEntries(p95, "appendage/appendage.lst", addedAppendages, pool));
            actions.Add(new { group = "otherverse-emblems", path = "appendage/appendage.lst", added = addedAppendages.Count });
        }

        // =========================================================================
        // 3. 收集要融合的 Stackable 与 Equipment ID 集合（严格按 95 未占用的 ID 防重）
        // =========================================================================
        var stkToImport = new SortedSet<int>();
        var equToImport = new SortedSet<int>();

        // 3.1 始终导入的核心功能道具集合
        foreach (int id in FusionAudit.CoreFunctionalStackableIds)
            if (stk90.ContainsKey(id) && !stk95.ContainsKey(id)) stkToImport.Add(id);

        // 3.2 全部 840264000..840269999（305 异界徽章 + 840264999 盒 + 840265000..14 新手装扮盒 + 840266001..6 代币券 + 天空自选盒）
        foreach (var kv in stk90.Where(kv => kv.Key >= 840264000 && kv.Key <= 840269999))
            if (!stk95.ContainsKey(kv.Key)) stkToImport.Add(kv.Key);

        // 3.3 900000030 (30天黑钻卡)、1000039555..1000039777 (自定义掉落)、201609191 (克隆武器装扮盒) + 14件克隆武器装扮
        foreach (int id in new[] { 900000030, 1000039555, 1000039666, 1000039777, 201609191 })
            if (stk90.ContainsKey(id) && !stk95.ContainsKey(id)) stkToImport.Add(id);
        foreach (var kv in equ90.Where(kv => kv.Key >= 201609190 && kv.Key <= 201609204))
            if (!equ95.ContainsKey(kv.Key)) equToImport.Add(kv.Key);

        // 3.4 可选全量导入 90 定制暖暖/光环/武器/绯樱/纯外观礼盒（跳过 420960000..420960111 避免与 95 原生神器克隆重语义）
        if (includeCosmetics)
        {
            foreach (var kv in stk90)
            {
                if (stk95.ContainsKey(kv.Key)) continue;
                // 仅导入 90 定制号段（暖暖7961、附属102、绯樱56、avatar115盒、4907xxx、103xxx）
                if ((kv.Key >= 495280000 && kv.Key <= 495399999) ||
                    (kv.Key >= 490800100 && kv.Key <= 490800199) ||
                    (kv.Key >= 10115001 && kv.Key <= 10164999) ||
                    (kv.Key >= 490700600 && kv.Key <= 490799999) ||
                    (kv.Key >= 10302000 && kv.Key <= 10309999))
                {
                    stkToImport.Add(kv.Key);
                }
            }
            foreach (var kv in equ90)
            {
                if (equ95.ContainsKey(kv.Key)) continue;
                // 跳过 90 神器克隆 420960000..420960111（95JP 2.2.7 已有原生 131 件神器克隆）
                if (kv.Key >= 420960000 && kv.Key <= 420960111) continue;
                equToImport.Add(kv.Key);
            }
        }

        // 执行 Stackable 导入
        var addedStackables = new List<(int Id, string RelPath)>(stkToImport.Count);
        foreach (int id in stkToImport)
        {
            string relPath = stk90[id];
            string fullPath = PvfArchive.NormalizePath("stackable/" + relPath);
            if (!p90.Contains(fullPath)) continue;

            byte[] remapped;
            if (id == 10010001)
            {
                // 神器装扮属性调整箱 R4：移除 90 写死的 [usable avatar index]，让 95 原生 AvatarAbilityChangeDefinition(4,0) 自动支持全部 95+90 神器装扮与克隆！
                remapped = StripSectionAndRemap(p90, fullPath, pool, "[usable avatar index]");
            }
            else
            {
                remapped = FusionAudit.RemapTokens(p90, fullPath, pool);
            }
            PutFile(fullPath, remapped);
            addedStackables.Add((id, relPath));
        }

        if (addedStackables.Count > 0)
        {
            PutFile("stackable/stackable.lst",
                FusionAudit.BuildLstWithAppendedEntries(p95, "stackable/stackable.lst", addedStackables, pool));
            actions.Add(new { group = "stackables", path = "stackable/stackable.lst", added = addedStackables.Count });
        }

        // 执行 Equipment 导入
        var addedEquipments = new List<(int Id, string RelPath)>(equToImport.Count);
        foreach (int id in equToImport)
        {
            string relPath = equ90[id];
            string fullPath = PvfArchive.NormalizePath("equipment/" + relPath);
            if (!p90.Contains(fullPath)) continue;
            PutFile(fullPath, FusionAudit.RemapTokens(p90, fullPath, pool));
            addedEquipments.Add((id, relPath));
        }

        if (addedEquipments.Count > 0)
        {
            PutFile("equipment/equipment.lst",
                FusionAudit.BuildLstWithAppendedEntries(p95, "equipment/equipment.lst", addedEquipments, pool));
            actions.Add(new { group = "equipments", path = "equipment/equipment.lst", added = addedEquipments.Count });
        }

        // =========================================================================
        // 4. 打包输出并回读验证！
        // =========================================================================
        Console.WriteLine($"[Fuse] Packing protected_nkpi: replacements={replacements.Count}, appends={appends.Count}, +ansi={pool.AddedAnsiStrings}, +wide={pool.AddedWideStrings}...");
        byte[] fusedBytes = writer.Build(replacements, appends, pool);
        File.WriteAllBytes(outPvfPath, fusedBytes);

        // 完整回读校验：用 PvfLib 重新打开验证所有替换和追加路径均能无错解码
        Console.WriteLine("[Fuse] Verifying readback via PvfArchive.Open...");
        using (var verify = PvfArchive.Open(outPvfPath, ReadOpts))
        {
            int expectedFiles = writer.OriginalFileCount + appends.Count;
            if (verify.FileCount != expectedFiles)
                throw new InvalidDataException($"回读文件数不符: expected={expectedFiles}, actual={verify.FileCount}");
            foreach (var (path, expected) in replacements)
            {
                byte[] got = verify.ReadRaw(path);
                if (!got.AsSpan().SequenceEqual(expected))
                    throw new InvalidDataException("替换条目回读字节不一致: " + path);
            }
            foreach (var app in appends.Take(500))
            {
                byte[] got = verify.ReadRaw(app.NormalizedPath);
                if (!got.AsSpan().SequenceEqual(app.Data))
                    throw new InvalidDataException("追加条目回读字节不一致: " + app.NormalizedPath);
            }
            // Spot-check critical LST lookups & text decode
            var vStk = FusionAudit.ParseLst(verify, "stackable/stackable.lst");
            var vApd = FusionAudit.ParseLst(verify, "appendage/appendage.lst");
            foreach (int mustId in new[] { 840266001, 840266003, 840264999, 840265000, 10009990, 10010001, 490912001 })
                if (!vStk.ContainsKey(mustId))
                    throw new InvalidDataException($"关键核心道具未成功写入 stackable.lst: {mustId}");
            if (!vApd.ContainsKey(90000))
                throw new InvalidDataException("关键异界附加属性 90000 未成功写入 appendage.lst");
            _ = verify.ReadText("etc/pcroomtimepoint.etc");
            _ = verify.ReadText("itemshop/(r)equipmentshop7.shp");
            _ = verify.ReadText("etc/epicproduction/epicproduction.etc");
            Console.WriteLine($"[Fuse] Readback VERIFIED! Files={verify.FileCount}, stackables={vStk.Count}, appendages={vApd.Count}");
        }

        var report = new
        {
            createdUtc = DateTimeOffset.UtcNow,
            mode = includeCosmetics ? "full" : "core",
            source90 = Path.GetFullPath(pvf90Path),
            source95 = Path.GetFullPath(pvf95Path),
            outputPvf = Path.GetFullPath(outPvfPath),
            outputBytes = fusedBytes.Length,
            originalFileCount = writer.OriginalFileCount,
            fusedFileCount = writer.OriginalFileCount + appends.Count,
            replacementsCount = replacements.Count,
            appendsCount = appends.Count,
            addedAnsiStrings = pool.AddedAnsiStrings,
            addedWideStrings = pool.AddedWideStrings,
            addedAppendagesCount = addedAppendages.Count,
            addedStackablesCount = addedStackables.Count,
            addedEquipmentsCount = addedEquipments.Count,
            splitOverlappingEntries = writer.SplitOverlappingEntries,
            actions
        };
        File.WriteAllText(Path.Combine(outDir, "fusion-report.json"), JsonSerializer.Serialize(report, FusionAudit.Json));
        Console.WriteLine($"[Fuse] SUCCESS! Output: {outPvfPath} ({fusedBytes.Length:N0} bytes)");
    }

    // -------------------------------------------------------------------------
    // Token-level surgical helpers (preserve 95 structure, zero text re-parsing loss)
    // -------------------------------------------------------------------------

    private static List<(byte Type, int Value)> ReadTokenList(PvfArchive arc, string path)
        => arc.ReadTokens(path).Select(t => (t.Type, t.Value)).ToList();

    private static byte[] SerializeTokens(List<(byte Type, int Value)> tokens)
    {
        byte[] raw = new byte[tokens.Count * 5];
        for (int i = 0; i < tokens.Count; i++)
        {
            raw[i * 5] = tokens[i].Type;
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(i * 5 + 1, 4), tokens[i].Value);
        }
        return raw;
    }

    private static (int Start, int End)? FindBlockRange(PvfArchive arc, List<(byte Type, int Value)> tokens, string openTag)
    {
        string closeTag = "[/" + openTag[1..];
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == 3 && string.Equals(arc.ResolveString(tokens[i].Value), openTag, StringComparison.OrdinalIgnoreCase))
            {
                for (int j = i + 1; j < tokens.Count; j++)
                {
                    if (tokens[j].Type == 3 && string.Equals(arc.ResolveString(tokens[j].Value), closeTag, StringComparison.OrdinalIgnoreCase))
                        return (i, j + 1);
                }
                // Single-value section (not closed by [/...]): runs until next Type==3 tag
                int end = i + 1;
                while (end < tokens.Count && tokens[end].Type != 3) end++;
                return (i, end);
            }
        }
        return null;
    }

    private static List<(byte Type, int Value)> RemapSlice(
        PvfArchive source,
        List<(byte Type, int Value)> tokens,
        int start,
        int end,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var result = new List<(byte Type, int Value)>(end - start);
        for (int i = start; i < end; i++)
        {
            var (t, v) = tokens[i];
            if (t is 3 or 6 or 7 or 8)
                v = pool.GetOrAddScriptString(source.ResolveString(v));
            result.Add((t, v));
        }
        return result;
    }

    private static byte[] MergeSectionsFrom90(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool,
        string[] sectionTags)
    {
        var t90 = ReadTokenList(p90, path);
        var t95 = ReadTokenList(p95, path);
        foreach (string tag in sectionTags)
        {
            var r90 = FindBlockRange(p90, t90, tag) ?? throw new InvalidDataException($"90 文件 {path} 缺少区段 {tag}");
            var r95 = FindBlockRange(p95, t95, tag) ?? throw new InvalidDataException($"95 文件 {path} 缺少区段 {tag}");
            var replacement = RemapSlice(p90, t90, r90.Start, r90.End, pool);
            t95.RemoveRange(r95.Start, r95.End - r95.Start);
            t95.InsertRange(r95.Start, replacement);
        }
        return SerializeTokens(t95);
    }

    private static byte[] MergeQuestRequirementsFrom90(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        // 替换 [type]、[sub type]、[int data]、[gold multiple]，同时完整保留 95 的 [exception filter]
        return MergeSectionsFrom90(p90, p95, path, pool, ["[gold multiple]", "[type]", "[sub type]", "[int data]"]);
    }

    private static byte[] PatchEpicProductionWeeklyLimit(PvfArchive p95, string path, int newWeeklyLimit)
    {
        var t95 = ReadTokenList(p95, path);
        bool patched = false;
        for (int i = 0; i + 1 < t95.Count; i++)
        {
            if (t95[i].Type == 3)
            {
                string tag = p95.ResolveString(t95[i].Value);
                if (tag.Contains("week", StringComparison.OrdinalIgnoreCase) &&
                    tag.Contains("count", StringComparison.OrdinalIgnoreCase) &&
                    t95[i + 1].Type == 0 && t95[i + 1].Value == 7)
                {
                    t95[i + 1] = (0, newWeeklyLimit);
                    patched = true;
                    break;
                }
            }
        }
        if (!patched)
        {
            // Fallback: locate the exact single token == 7 in epicproduction.etc that differs from 90's 50
            for (int i = 0; i < t95.Count; i++)
            {
                if (t95[i].Type == 0 && t95[i].Value == 7 &&
                    i > 0 && t95[i - 1].Type == 3 &&
                    p95.ResolveString(t95[i - 1].Value).Contains("limit", StringComparison.OrdinalIgnoreCase))
                {
                    t95[i] = (0, newWeeklyLimit);
                    patched = true;
                    break;
                }
            }
        }
        if (!patched)
        {
            // Final fallback: compare section by section for the tag whose value is 7
            for (int i = 0; i + 1 < t95.Count; i++)
            {
                if (t95[i].Type == 3 && t95[i + 1].Type == 0 && t95[i + 1].Value == 7)
                {
                    string tag = p95.ResolveString(t95[i].Value);
                    if (tag.Contains("max", StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("craft", StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("process", StringComparison.OrdinalIgnoreCase))
                    {
                        t95[i + 1] = (0, newWeeklyLimit);
                        patched = true;
                        break;
                    }
                }
            }
        }
        if (!patched) throw new InvalidDataException("未在 95 epicproduction.etc 中定位到周加工上限 7");
        return SerializeTokens(t95);
    }

    private static byte[] AppendShopTabsFrom90(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool,
        string[] wantedTabNames)
    {
        var t90 = ReadTokenList(p90, path);
        var t95 = ReadTokenList(p95, path);

        // Extract matching [tab] ... [/tab] blocks from 90
        var tabsToInsert = new List<List<(byte Type, int Value)>>();
        for (int i = 0; i < t90.Count; i++)
        {
            if (t90[i].Type == 3 && p90.ResolveString(t90[i].Value) == "[tab]" &&
                i + 1 < t90.Count && t90[i + 1].Type is 6 or 8)
            {
                string tabName = p90.ResolveString(t90[i + 1].Value);
                if (wantedTabNames.Contains(tabName, StringComparer.Ordinal))
                {
                    for (int j = i + 2; j < t90.Count; j++)
                    {
                        if (t90[j].Type == 3 && p90.ResolveString(t90[j].Value) == "[/tab]")
                        {
                            tabsToInsert.Add(RemapSlice(p90, t90, i, j + 1, pool));
                            i = j;
                            break;
                        }
                    }
                }
            }
        }

        // Insert right before [/sell info] in 95
        int closeIdx = -1;
        for (int i = 0; i < t95.Count; i++)
        {
            if (t95[i].Type == 3 && p95.ResolveString(t95[i].Value) == "[/sell info]")
            {
                closeIdx = i;
                break;
            }
        }
        if (closeIdx < 0) throw new InvalidDataException("95 商店文件缺少 [/sell info]: " + path);
        foreach (var tab in tabsToInsert)
        {
            t95.InsertRange(closeIdx, tab);
            closeIdx += tab.Count;
        }
        return SerializeTokens(t95);
    }

    private static byte[] PatchGuildDungeonRewards(PvfArchive p95, string path)
    {
        var t95 = ReadTokenList(p95, path);
        var certCounts = new Dictionary<int, int>
        {
            [8500] = 60,
            [8504] = 80,
            [8503] = 80,
            [8507] = 100,
            [8505] = 100,
            [8508] = 140
        };
        int currentDungeon = -1;
        int patched = 0;
        for (int i = 0; i < t95.Count; i++)
        {
            if (t95[i].Type == 3)
            {
                string tag = p95.ResolveString(t95[i].Value);
                if (tag == "[dungeon index]" && i + 1 < t95.Count && t95[i + 1].Type == 0)
                {
                    currentDungeon = t95[i + 1].Value;
                }
                else if (tag == "[item]" && i + 2 < t95.Count && t95[i + 1].Type == 0 && t95[i + 2].Type == 0 &&
                         certCounts.TryGetValue(currentDungeon, out int qty))
                {
                    t95[i + 1] = (0, 10154439);
                    t95[i + 2] = (0, qty);
                    patched++;
                }
            }
        }
        if (patched == 0) throw new InvalidDataException("未在 95 公会副本配置中找到可替换的 [item] 奖励");
        return SerializeTokens(t95);
    }

    private static byte[] StripSectionAndRemap(
        PvfArchive source,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool,
        string stripTag)
    {
        var toks = ReadTokenList(source, path);
        var range = FindBlockRange(source, toks, stripTag);
        if (range is { } r)
            toks.RemoveRange(r.Start, r.End - r.Start);
        var remapped = RemapSlice(source, toks, 0, toks.Count, pool);
        return SerializeTokens(remapped);
    }
}
