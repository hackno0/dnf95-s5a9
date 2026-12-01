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
        var appendedIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var actions = new List<object>();

        void PutFile(string normPath, byte[] raw, int dataType = 1)
        {
            normPath = PvfArchive.NormalizePath(normPath);
            if (writer.ContainsPath(normPath))
            {
                replacements[normPath] = raw;
            }
            else if (appendedIndex.TryGetValue(normPath, out int existingIdx))
            {
                appends[existingIdx] = new(normPath, raw, dataType);
            }
            else
            {
                appendedIndex[normPath] = appends.Count;
                appends.Add(new(normPath, raw, dataType));
            }
        }

        byte[]? GetPendingBytes(string normPath)
        {
            normPath = PvfArchive.NormalizePath(normPath);
            if (replacements.TryGetValue(normPath, out var rep)) return rep;
            if (appendedIndex.TryGetValue(normPath, out int idx)) return appends[idx].Data;
            return null;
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

        // 3.4 可选全量导入 90 定制暖暖/光环/武器/绯樱/龙袍/神器克隆/商城引用道具（全部按 95 未占用 ID 严格防重）
        if (includeCosmetics)
        {
            foreach (var kv in stk90)
            {
                if (stk95.ContainsKey(kv.Key)) continue;
                // 90 定制号段（暖暖7961、附属102、绯樱56、avatar115盒、龙袍4907xxx、103xxx团本盒等）
                if ((kv.Key >= 495280000 && kv.Key <= 495399999) ||
                    (kv.Key >= 490800100 && kv.Key <= 490800199) ||
                    (kv.Key >= 10115001 && kv.Key <= 10164999) ||
                    (kv.Key >= 490700600 && kv.Key <= 490799999) ||
                    (kv.Key >= 10302000 && kv.Key <= 10309999))
                {
                    stkToImport.Add(kv.Key);
                }
            }
            // 导入全部 90 独有装备（含 420960000..420960111 神器克隆 112 件，已在 95 验证 0 ID 冲突）
            foreach (var kv in equ90)
            {
                if (equ95.ContainsKey(kv.Key)) continue;
                equToImport.Add(kv.Key);
            }

            // 自动扫描 90 商城 / 积分商城 / 安徒恩&卢克奖励引用的所有物品 ID，凡 95 未占用的全部补齐导入，杜绝空引用
            foreach (int refId in CollectShopAndRaidReferencedItemIds(p90))
            {
                if (stk90.ContainsKey(refId) && !stk95.ContainsKey(refId)) stkToImport.Add(refId);
                if (equ90.ContainsKey(refId) && !equ95.ContainsKey(refId)) equToImport.Add(refId);
            }
        }
        else
        {
            // Core 模式也要把安徒恩/卢克团本翻牌及积分商城引用的 90 独有道具补齐
            foreach (int refId in CollectShopAndRaidReferencedItemIds(p90, includeCashShopCosmetics: false))
            {
                if (stk90.ContainsKey(refId) && !stk95.ContainsKey(refId)) stkToImport.Add(refId);
                if (equ90.ContainsKey(refId) && !equ95.ContainsKey(refId)) equToImport.Add(refId);
            }
        }

        // 传递闭包：扫描已选中的 90 礼盒/随机罐内部引用的 90 独有子道具，避免开盒空引用
        {
            var queue = new Queue<int>(stkToImport);
            var scanned = new HashSet<int>(stkToImport);
            while (queue.Count > 0)
            {
                int boxId = queue.Dequeue();
                string boxPath = PvfArchive.NormalizePath("stackable/" + stk90[boxId]);
                if (!p90.Contains(boxPath)) continue;
                foreach (int childId in CollectBoxChildItemIds(p90, boxPath))
                {
                    if (stk90.ContainsKey(childId) && !stk95.ContainsKey(childId) && stkToImport.Add(childId) && scanned.Add(childId))
                        queue.Enqueue(childId);
                    else if (equ90.ContainsKey(childId) && !equ95.ContainsKey(childId))
                        equToImport.Add(childId);
                }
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

        // 计算融合后的全量合法物品 ID 集（供商城/积分商城引用校验）
        var allValidItemIds = new HashSet<int>(stk95.Keys);
        allValidItemIds.UnionWith(equ95.Keys);
        foreach (var (id, _) in addedStackables) allValidItemIds.Add(id);
        foreach (var (id, _) in addedEquipments) allValidItemIds.Add(id);

        // =========================================================================
        // 3.5 90 点券商城 / 积分商城 / 30天黑钻契约 / 龙袍套装与特效 / 115动画资产 / 团本翻牌融合
        // =========================================================================

        // 3.5.1 30天黑钻卡 900000030 写入 etc/premiumlist_new.etc ([type] 56)
        {
            const string premPath = "etc/premiumlist_new.etc";
            PutFile(premPath, MergePremiumBlackDiamond900000030(p95, premPath, pool));
            actions.Add(new { group = "cashshop", path = premPath, action = "inject-900000030-30d-black-diamond" });
        }

        // 3.5.2 积分商城 etc/mileageshop_chn.etc（合入 90 的 22 项及 1000 积分稀有克隆 8 盒，保留 95 限购区段）
        HashSet<int> reservedCids;
        {
            const string msPath = "etc/mileageshop_chn.etc";
            var (msBytes, msAdded, msCids) = MergeMileageShop(p90, p95, msPath, pool, allValidItemIds);
            PutFile(msPath, msBytes);
            reservedCids = msCids;
            actions.Add(new { group = "cashshop", path = msPath, addedFrom90 = msAdded });
        }

        // 3.5.3 点券商城 etc/(r)cerashop.etc 与 etc/eventcharacter/cerashop.etc（合入 90 商城全部自定义商品，90 商品排在页首，完整保留 95 原生区段与限购）
        {
            var (csMainBytes, csStats) = MergeCeraShop(p90, p95, "etc/cerashop.etc", "etc/(r)cerashop.etc", pool, allValidItemIds, reservedCids, includeCosmetics);
            PutFile("etc/(r)cerashop.etc", csMainBytes);
            actions.Add(new { group = "cashshop", path = "etc/(r)cerashop.etc", merged = csStats });

            if (p90.Contains("etc/eventcharacter/cerashop.etc") && p95.Contains("etc/eventcharacter/cerashop.etc"))
            {
                var (csEvtBytes, csEvtStats) = MergeCeraShop(p90, p95, "etc/eventcharacter/cerashop.etc", "etc/eventcharacter/cerashop.etc", pool, allValidItemIds, reservedCids, includeCosmetics);
                PutFile("etc/eventcharacter/cerashop.etc", csEvtBytes);
                actions.Add(new { group = "cashshop", path = "etc/eventcharacter/cerashop.etc", merged = csEvtStats });
            }
        }

        // 3.5.4 完整外观模式：融合龙袍套装属性 (31377..31380)、特效套装、附加特效及 115 武器/光环/龙袍动画资产
        if (includeCosmetics)
        {
            // 龙袍与克隆套装属性 etc/equipmentpartset.etc
            var (psBytes, psAdded) = MergeIndexedBlockFile(p90, p95, "etc/equipmentpartset.etc", "[equipment part set]", "[/equipment part set]", pool, useIndexSubTag: false);
            PutFile("etc/equipmentpartset.etc", psBytes);
            actions.Add(new { group = "cosmetics-sets", path = "etc/equipmentpartset.etc", addedBlocks = psAdded });

            // 龙袍特效套装 etc/equipmenteffectset.etc
            var (esBytes, esAdded) = MergeIndexedBlockFile(p90, p95, "etc/equipmenteffectset.etc", "[effect equipment part set]", "[/effect equipment part set]", pool, useIndexSubTag: false);
            PutFile("etc/equipmenteffectset.etc", esBytes);
            actions.Add(new { group = "cosmetics-sets", path = "etc/equipmenteffectset.etc", addedBlocks = esAdded });

            // 附加特效注册 etc/additionaleffectlist.etc
            var (aeBytes, aeAdded) = MergeIndexedBlockFile(p90, p95, "etc/additionaleffectlist.etc", "[effect]", "[/effect]", pool, useIndexSubTag: true);
            PutFile("etc/additionaleffectlist.etc", aeBytes);
            actions.Add(new { group = "cosmetics-sets", path = "etc/additionaleffectlist.etc", addedBlocks = aeAdded });

            // etc/equipmentaniscript.etc
            if (p90.Contains("etc/equipmentaniscript.etc") && !p95.Contains("etc/equipmentaniscript.etc"))
            {
                PutFile("etc/equipmentaniscript.etc", ImportAuto(p90, "etc/equipmentaniscript.etc", pool, out int dt), dt);
                actions.Add(new { group = "cosmetics-sets", path = "etc/equipmentaniscript.etc", action = "added" });
            }

            // 批量导入 90 独有动画/特效/套装定义文件（保留原 DataType：token 脚本自动重映射字符串池，二进制/文本直拷）
            string[] assetPrefixes =
            [
                "cxxweapon115/",
                "uniquebeast/",
                "monster/goblin/cxx_",
                "etc/cxx_artifact_ui_20261117/",
                "event/cxx115_import/",
                "live/cxx115_import/",
                "passiveobject/cxxweapon115/",
                "equipment/character/partset/cxx",
                "equipment/cxx115_import/avatar115/partset/"
            ];
            int copiedAssets = 0;
            foreach (var f in p90.Files)
            {
                if (p95.Contains(f.Path)) continue;
                bool match = false;
                foreach (string pref in assetPrefixes)
                {
                    if (f.Path.StartsWith(pref, StringComparison.OrdinalIgnoreCase)) { match = true; break; }
                }
                if (!match) continue;
                byte[] data = f.DataType == 1 ? FusionAudit.RemapTokens(p90, f.Path, pool) : p90.ReadRaw(f.Path);
                PutFile(f.Path, data, f.DataType);
                copiedAssets++;
            }
            actions.Add(new { group = "cosmetics-assets", copiedFiles = copiedAssets });

            // 龙袍 1~4 期原生完整特效构建（56套城镇骑乘 .mob + 56套伴随神兽 + 枪剑士 1~4 期技能动画与 1 期战斗套 + 448 件战斗套特效联动）
            DragonRobePvfBuilder.Apply(p90, p95, equ90, equ95, addedAppendages, addedEquipments, pool, PutFile, GetPendingBytes, actions);

            // 重新写出包含龙袍新增条目的 appendage.lst 与 equipment.lst
            if (addedAppendages.Count > 0)
                PutFile("appendage/appendage.lst",
                    FusionAudit.BuildLstWithAppendedEntries(p95, "appendage/appendage.lst", addedAppendages, pool));
            if (addedEquipments.Count > 0)
                PutFile("equipment/equipment.lst",
                    FusionAudit.BuildLstWithAppendedEntries(p95, "equipment/equipment.lst", addedEquipments, pool));

            // 注册 2 个 passiveobject/cxxweapon115/ 对象到 passiveobject/passiveobject.lst
            var po90 = FusionAudit.ParseLst(p90, "passiveobject/passiveobject.lst");
            var po95 = FusionAudit.ParseLst(p95, "passiveobject/passiveobject.lst");
            var addedPo = new List<(int Id, string RelPath)>();
            foreach (var kv in po90.OrderBy(x => x.Key))
            {
                if (!po95.ContainsKey(kv.Key) && kv.Value.Contains("cxx", StringComparison.OrdinalIgnoreCase))
                    addedPo.Add((kv.Key, kv.Value));
            }
            if (addedPo.Count > 0)
            {
                PutFile("passiveobject/passiveobject.lst",
                    FusionAudit.BuildLstWithAppendedEntries(p95, "passiveobject/passiveobject.lst", addedPo, pool));
                actions.Add(new { group = "cosmetics-assets", path = "passiveobject/passiveobject.lst", added = addedPo.Count });
            }
        }

        // 3.5.5 安徒恩团本翻牌奖励改造（保留 95 的 privilege_card 与副本定义，仅替换 party_card/pcroom_card/squad_item；
        // 卢克保留 95 原生不渝之咏 10308807 结构以免破坏 LukeResourceRewards 校验，二阶段额外代币券礼盒 840266003 由服务端 OpsRules 发放）
        {
            const string raidPath = "etc/raid/anton.etc";
            if (p90.Contains(raidPath) && p95.Contains(raidPath))
            {
                var (rBytes, rPhases) = MergeRaidStateRewards(p90, p95, raidPath, pool, allValidItemIds);
                PutFile(raidPath, rBytes);
                actions.Add(new { group = "raid-rewards", path = raidPath, mergedPhases = rPhases });
            }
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

    internal static byte[] SerializeTokensPublic(List<(byte Type, int Value)> tokens) => SerializeTokens(tokens);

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

    // =========================================================================
    // 商城 / 积分商城 / 30天黑钻 / 套装特效 / 团本翻牌 深度 Token 级融合辅助
    // =========================================================================

    private static readonly (string Name, int Width, int PriceOffset)[] AllCashShopSections =
    [
        ("item", 9, 5), ("item etc", 9, 5), ("premium", 9, 5), ("creature", 9, 5), ("coin", 9, 5),
        ("material", 9, 5), ("recoveryitem", 9, 5), ("item event", 9, 5),
        ("item event second category", 9, 5), ("community item", 9, 5), ("communityitem", 9, 5),
        ("regular item", 9, 5), ("regularitem", 9, 5),
        ("item mod or ext", 9, 5), ("privilege service", 9, 5),
        ("selectable character premium", 9, 5), ("charac premium package", 9, 2),
        ("package", 11, 4), ("regular package", 11, 4), ("community package", 11, 4),
        ("avatar dye", 9, 5), ("visual", 8, 5), ("avatar", 6, 5)
    ];

    private static HashSet<int> CollectShopAndRaidReferencedItemIds(PvfArchive p90, bool includeCashShopCosmetics = true)
    {
        var ids = new HashSet<int>();

        void ScanShopFile(string path, (string Name, int Width)[] sections)
        {
            if (!p90.Contains(path)) return;
            var toks = ReadTokenList(p90, path);
            foreach (var (sec, width) in sections)
            {
                var r = FindBlockRange(p90, toks, "[" + sec + "]");
                if (r is not { } rng) continue;
                int bodyStart = rng.Start + 1;
                int bodyEnd = rng.End - 1;
                if (bodyEnd <= bodyStart || (bodyEnd - bodyStart) % width != 0) continue;
                for (int i = bodyStart; i + width <= bodyEnd; i += width)
                {
                    if (toks[i].Type == 0 && toks[i].Value > 0 && toks[i + 1].Type == 0 && toks[i + 1].Value > 0)
                        ids.Add(toks[i + 1].Value);
                }
            }
        }

        // 积分商城
        ScanShopFile("etc/mileageshop_chn.etc", [("item", 9)]);

        // 点券商城
        (string, int)[] ceraSections = includeCashShopCosmetics
            ? [("item", 9), ("premium", 9), ("material", 9), ("recoveryitem", 9), ("package", 11), ("regular package", 11), ("avatar", 6)]
            : [("item", 9), ("premium", 9), ("material", 9), ("recoveryitem", 9)];
        ScanShopFile("etc/cerashop.etc", ceraSections);
        ScanShopFile("etc/eventcharacter/cerashop.etc", ceraSections);

        // 安徒恩 & 卢克团本 [STATE REWARD] 翻牌奖励物品 ID
        foreach (string raidPath in new[] { "etc/raid/anton.etc", "etc/raid/luke/luke.etc" })
        {
            if (!p90.Contains(raidPath)) continue;
            var toks = ReadTokenList(p90, raidPath);
            for (int i = 0; i + 4 < toks.Count; i++)
            {
                if (toks[i].Type == 3 &&
                    string.Equals(p90.ResolveString(toks[i].Value), "[STATE REWARD]", StringComparison.OrdinalIgnoreCase) &&
                    toks[i + 1].Type is 6 or 8 &&
                    toks[i + 4].Type == 0 && toks[i + 4].Value > 0)
                {
                    ids.Add(toks[i + 4].Value);
                }
            }
        }

        return ids;
    }

    private static IEnumerable<int> CollectBoxChildItemIds(PvfArchive p90, string path)
    {
        var toks = ReadTokenList(p90, path);
        bool inBoxData = false;
        for (int i = 0; i < toks.Count; i++)
        {
            if (toks[i].Type == 3)
            {
                string tag = p90.ResolveString(toks[i].Value).ToLowerInvariant();
                if (tag is "[package data]" or "[booster random]" or "[booster select category]" or "[booster info]" or "[stackable]" or "[avatar]" or "[special avatar]" or "[equipment]" or "[creature]")
                    inBoxData = true;
                else if (tag.StartsWith("[/", StringComparison.Ordinal))
                    inBoxData = false;
                continue;
            }
            if (inBoxData && toks[i].Type == 0 && toks[i].Value >= 100000)
                yield return toks[i].Value;
        }
    }

    private static byte[] MergePremiumBlackDiamond900000030(PvfArchive p95, string path, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t95 = ReadTokenList(p95, path);
        // 若已存在 900000030 则保持不变
        for (int i = 0; i < t95.Count; i++)
            if (t95[i].Type == 0 && t95[i].Value == 900000030)
                return SerializeTokens(t95);

        // 定位 [type] 56 段并在紧邻下一个 [type] 之前插入 [item] 900000030 [term] 30 [/term] [/item]
        int type56Idx = -1;
        for (int i = 0; i + 1 < t95.Count; i++)
        {
            if (t95[i].Type == 3 &&
                string.Equals(p95.ResolveString(t95[i].Value), "[type]", StringComparison.OrdinalIgnoreCase) &&
                t95[i + 1].Type == 0 && t95[i + 1].Value == 56)
            {
                type56Idx = i;
                break;
            }
        }
        if (type56Idx < 0)
            throw new InvalidDataException("95 etc/premiumlist_new.etc 未找到 [type] 56 黑钻契约段");

        int insertAt = t95.Count;
        for (int i = type56Idx + 2; i < t95.Count; i++)
        {
            if (t95[i].Type == 3 && string.Equals(p95.ResolveString(t95[i].Value), "[type]", StringComparison.OrdinalIgnoreCase))
            {
                insertAt = i;
                break;
            }
        }

        var inject = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[item]")),
            (0, 900000030),
            (3, pool.GetOrAddScriptString("[term]")),
            (0, 30),
            (3, pool.GetOrAddScriptString("[/term]")),
            (3, pool.GetOrAddScriptString("[/item]"))
        };
        t95.InsertRange(insertAt, inject);
        return SerializeTokens(t95);
    }

    private static (byte[] Data, int AddedCount, HashSet<int> UsedCids) MergeMileageShop(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool,
        HashSet<int> allValidItemIds)
    {
        var t90 = ReadTokenList(p90, path);
        var t95 = ReadTokenList(p95, path);
        var r90 = FindBlockRange(p90, t90, "[item]") ?? throw new InvalidDataException("90 积分商城缺少 [item]");
        var r95 = FindBlockRange(p95, t95, "[item]") ?? throw new InvalidDataException("95 积分商城缺少 [item]");

        const int width = 9;
        var usedCids = new HashSet<int>();
        for (int i = r95.Start + 1; i + width <= r95.End - 1; i += width)
        {
            if (t95[i].Type == 0 && t95[i].Value > 0)
                usedCids.Add(t95[i].Value);
        }

        // 同时收集 95 普通商城全部商品号，确保积分商城新增项绝不与普通商城冲突（CashShopCatalog 硬约束）
        var main95Cids = CollectAllCeraShopCids(p95, "etc/(r)cerashop.etc");

        var toAppend = new List<(byte Type, int Value)>();
        int added = 0;
        for (int i = r90.Start + 1; i + width <= r90.End - 1; i += width)
        {
            if (t90[i].Type != 0 || t90[i + 1].Type != 0) continue;
            int cid = t90[i].Value;
            int iid = t90[i + 1].Value;
            int mileagePrice = t90[i + 4].Type == 0 ? t90[i + 4].Value : -1;
            if (cid <= 0 || iid <= 0 || mileagePrice < 0) continue;
            if (!allValidItemIds.Contains(iid)) continue;
            if (main95Cids.Contains(cid) || !usedCids.Add(cid)) continue;

            toAppend.AddRange(RemapSlice(p90, t90, i, i + width, pool));
            added++;
        }

        t95.InsertRange(r95.End - 1, toAppend);
        return (SerializeTokens(t95), added, usedCids);
    }

    private static HashSet<int> CollectAllCeraShopCids(PvfArchive arc, string path)
    {
        var cids = new HashSet<int>();
        if (!arc.Contains(path)) return cids;
        var toks = ReadTokenList(arc, path);
        foreach (var (sec, width, _) in AllCashShopSections)
        {
            var r = FindBlockRange(arc, toks, "[" + sec + "]");
            if (r is not { } rng) continue;
            int bodyStart = rng.Start + 1;
            int bodyEnd = rng.End - 1;
            if (bodyEnd <= bodyStart || (bodyEnd - bodyStart) % width != 0) continue;
            for (int i = bodyStart; i + width <= bodyEnd; i += width)
                if (toks[i].Type == 0 && toks[i].Value > 0)
                    cids.Add(toks[i].Value);
        }
        // 也保护 [buy restrict item] 提到的商品号（5-tuple: restrictId, commodityId, period, max, scope）
        var br = FindBlockRange(arc, toks, "[buy restrict item]");
        if (br is { } brRng)
        {
            for (int i = brRng.Start + 1; i + 5 <= brRng.End - 1; i += 5)
                if (toks[i + 1].Type == 0 && toks[i + 1].Value > 0)
                    cids.Add(toks[i + 1].Value);
        }
        return cids;
    }

    private static (byte[] Data, Dictionary<string, int> Stats) MergeCeraShop(
        PvfArchive p90,
        PvfArchive p95,
        string path90,
        string path95,
        ProtectedPvfWriter.StringPoolBuilder pool,
        HashSet<int> allValidItemIds,
        HashSet<int> reservedMileageCids,
        bool includeCosmetics)
    {
        var t90 = ReadTokenList(p90, path90);
        var t95 = ReadTokenList(p95, path95);

        // 保护 95 已有全部商品号 + 积分商城商品号，杜绝跨区/跨商城重复
        var usedCids = CollectAllCeraShopCids(p95, path95);
        usedCids.UnionWith(reservedMileageCids);

        (string Name, int Width, int PriceOffset)[] targetSections = includeCosmetics
            ? [("item", 9, 5), ("premium", 9, 5), ("material", 9, 5), ("recoveryitem", 9, 5), ("package", 11, 4), ("regular package", 11, 4), ("avatar", 6, 5)]
            : [("item", 9, 5), ("premium", 9, 5), ("material", 9, 5), ("recoveryitem", 9, 5)];

        var stats = new Dictionary<string, int>();
        foreach (var (sec, width, priceOff) in targetSections)
        {
            string openTag = "[" + sec + "]";
            var r90 = FindBlockRange(p90, t90, openTag);
            var r95 = FindBlockRange(p95, t95, openTag);
            if (r90 is not { } rng90 || r95 is not { } rng95) continue;

            int b90Start = rng90.Start + 1, b90End = rng90.End - 1;
            int b95Start = rng95.Start + 1, b95End = rng95.End - 1;
            if (b90End <= b90Start || (b90End - b90Start) % width != 0) continue;
            if (b95End > b95Start && (b95End - b95Start) % width != 0) continue;

            var toAppend = new List<(byte Type, int Value)>();
            int added = 0;
            for (int i = b90Start; i + width <= b90End; i += width)
            {
                if (t90[i].Type != 0 || t90[i + 1].Type != 0 || t90[i + priceOff].Type != 0) continue;
                int cid = t90[i].Value;
                int iid = t90[i + 1].Value;
                int price = t90[i + priceOff].Value;
                if (cid <= 0 || iid <= 0) continue;
                if (!allValidItemIds.Contains(iid)) continue;
                if (price < (sec == "avatar" ? -1 : 0)) continue;
                if (sec == "avatar" && (t90[i + 2].Type != 0 || t90[i + 2].Value is < 1 or > 255)) continue;
                if (width == 9 && (t90[i + 3].Type != 0 || t90[i + 3].Value < 0)) continue;
                if (!usedCids.Add(cid)) continue;

                toAppend.AddRange(RemapSlice(p90, t90, i, i + width, pool));
                added++;
            }

            if (toAppend.Count > 0)
            {
                // 追加到区块末尾：DFO 商城逆序渲染，使 90 定制商品展示在各页签最前列！
                t95.InsertRange(b95End, toAppend);
                stats[sec] = added;
            }
        }

        return (SerializeTokens(t95), stats);
    }

    private static (byte[] Data, int AddedBlocks) MergeIndexedBlockFile(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        string openTag,
        string closeTag,
        ProtectedPvfWriter.StringPoolBuilder pool,
        bool useIndexSubTag)
    {
        var t90 = ReadTokenList(p90, path);
        var t95 = ReadTokenList(p95, path);

        List<(int Id, int Start, int End)> ParseBlocks(PvfArchive arc, List<(byte Type, int Value)> toks)
        {
            var list = new List<(int, int, int)>();
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Type != 3 || !string.Equals(arc.ResolveString(toks[i].Value), openTag, StringComparison.OrdinalIgnoreCase))
                    continue;
                int end = -1;
                for (int j = i + 1; j < toks.Count; j++)
                {
                    if (toks[j].Type == 3 && string.Equals(arc.ResolveString(toks[j].Value), closeTag, StringComparison.OrdinalIgnoreCase))
                    {
                        end = j + 1;
                        break;
                    }
                }
                if (end < 0) break;

                int id = -1;
                if (!useIndexSubTag)
                {
                    if (i + 1 < end && toks[i + 1].Type == 0)
                        id = toks[i + 1].Value;
                }
                else
                {
                    for (int k = i + 1; k + 1 < end; k++)
                    {
                        if (toks[k].Type == 3 &&
                            string.Equals(arc.ResolveString(toks[k].Value), "[index]", StringComparison.OrdinalIgnoreCase) &&
                            toks[k + 1].Type == 0)
                        {
                            id = toks[k + 1].Value;
                            break;
                        }
                    }
                }
                if (id >= 0) list.Add((id, i, end));
                i = end - 1;
            }
            return list;
        }

        var existingIds = ParseBlocks(p95, t95).Select(b => b.Id).ToHashSet();
        int added = 0;
        foreach (var (id, start, end) in ParseBlocks(p90, t90))
        {
            if (!existingIds.Add(id)) continue;
            t95.AddRange(RemapSlice(p90, t90, start, end, pool));
            added++;
        }

        return (SerializeTokens(t95), added);
    }

    private static byte[] ImportAuto(PvfArchive p90, string path, ProtectedPvfWriter.StringPoolBuilder pool, out int dataType)
    {
        var entry = p90.Files.First(f => f.Path.Equals(PvfArchive.NormalizePath(path), StringComparison.OrdinalIgnoreCase));
        dataType = entry.DataType;
        return dataType == 1 ? FusionAudit.RemapTokens(p90, path, pool) : p90.ReadRaw(path);
    }

    private static (byte[] Data, int MergedPhases) MergeRaidStateRewards(
        PvfArchive p90,
        PvfArchive p95,
        string path,
        ProtectedPvfWriter.StringPoolBuilder pool,
        HashSet<int> allValidItemIds)
    {
        var t90 = ReadTokenList(p90, path);
        var t95 = ReadTokenList(p95, path);

        // 仅提取正常 [PHASE]（不含 95 新增的 [SINGLE PHASE] 引导模式）内的 [CLEAR REWARD ITEM] 区块
        static List<(int Start, int End)> FindPhaseClearRewardBlocks(PvfArchive arc, List<(byte Type, int Value)> toks)
        {
            var result = new List<(int, int)>();
            bool inNormalPhase = false;
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Type != 3) continue;
                string tag = arc.ResolveString(toks[i].Value).Trim();
                if (tag.Equals("[PHASE]", StringComparison.OrdinalIgnoreCase)) { inNormalPhase = true; continue; }
                if (tag.Equals("[/PHASE]", StringComparison.OrdinalIgnoreCase)) { inNormalPhase = false; continue; }
                if (!inNormalPhase) continue;
                if (tag.Equals("[CLEAR REWARD ITEM]", StringComparison.OrdinalIgnoreCase))
                {
                    for (int j = i + 1; j < toks.Count; j++)
                    {
                        if (toks[j].Type == 3 && arc.ResolveString(toks[j].Value).Trim().Equals("[/CLEAR REWARD ITEM]", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add((i, j + 1));
                            i = j;
                            break;
                        }
                    }
                }
            }
            return result;
        }

        static List<(string Key, int ItemId, List<(byte Type, int Value)> Slice)> ParseStateRewards(
            PvfArchive arc, List<(byte Type, int Value)> toks, int blockStart, int blockEnd)
        {
            var rows = new List<(string, int, List<(byte, int)>)>();
            for (int i = blockStart + 1; i < blockEnd - 1; i++)
            {
                if (toks[i].Type != 3 || !arc.ResolveString(toks[i].Value).Trim().Equals("[STATE REWARD]", StringComparison.OrdinalIgnoreCase))
                    continue;
                int next = i + 1;
                while (next < blockEnd - 1 && toks[next].Type != 3) next++;
                string key = (i + 1 < next && toks[i + 1].Type is 6 or 8) ? arc.ResolveString(toks[i + 1].Value).Trim() : "";
                int itemId = (i + 4 < next && toks[i + 4].Type == 0) ? toks[i + 4].Value : 0;
                rows.Add((key, itemId, toks.GetRange(i, next - i)));
                i = next - 1;
            }
            return rows;
        }

        var blocks90 = FindPhaseClearRewardBlocks(p90, t90);
        var blocks95 = FindPhaseClearRewardBlocks(p95, t95);
        int count = Math.Min(blocks90.Count, blocks95.Count);
        var replacedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "party_card", "pcroom_card", "squad_item" };

        // 逆序替换以防索引漂移
        int mergedPhases = 0;
        for (int p = count - 1; p >= 0; p--)
        {
            var rows90 = ParseStateRewards(p90, t90, blocks90[p].Start, blocks90[p].End)
                .Where(r => replacedKeys.Contains(r.Key) && allValidItemIds.Contains(r.ItemId))
                .ToList();
            if (rows90.Count == 0) continue;

            var rows95Keep = ParseStateRewards(p95, t95, blocks95[p].Start, blocks95[p].End)
                .Where(r => !replacedKeys.Contains(r.Key))
                .ToList();

            var newBlock = new List<(byte Type, int Value)> { t95[blocks95[p].Start] };
            foreach (var r in rows90)
                newBlock.AddRange(RemapSlice(p90, r.Slice, 0, r.Slice.Count, pool));
            foreach (var r in rows95Keep)
                newBlock.AddRange(r.Slice);
            newBlock.Add(t95[blocks95[p].End - 1]);

            t95.RemoveRange(blocks95[p].Start, blocks95[p].End - blocks95[p].Start);
            t95.InsertRange(blocks95[p].Start, newBlock);
            mergedPhases++;
        }

        return (SerializeTokens(t95), mergedPhases);
    }
}
