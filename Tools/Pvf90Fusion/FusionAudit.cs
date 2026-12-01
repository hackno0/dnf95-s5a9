using System.Buffers.Binary;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PvfLib;

namespace Pvf90Fusion;

internal static class FusionAudit
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // 核心玩法/经济/副职业/商店/任务 PVF 文件清单
    public static readonly string[] CoreGameplayFiles =
    [
        "etc/pcroomtimepoint.etc",
        "character/expertjob/enchanter.exj",
        "character/expertjob/alchemist.exj",
        "etc/epicproduction/epicproduction.etc",
        "etc/guilddungeoncompound.etc",
        "etc/guild/guilddungeon/0_2way6dungeon.etc",
        "etc/raid/anton.etc",
        "etc/raid/luke/luke.etc",
        "itemshop/(r)equipmentshop7.shp",
        "etc/mileageshop_chn.etc",
        "etc/premiumlist_new.etc",
        "etc/chn_cerashop_multibonus.etc",
        "n_quest/common/westcost/achievement_22_skycastle_albert_6.qst",
        "n_quest/westcost/darkentrance/achievement_22_darkentrance_albert_1.qst",
        "n_quest/new_quest/daily_90_legend_cdnf_02.qst",
        "etc/emblem_compound_chn.etc",
        "etc/emblem_compound.etc",
        "etc/emblemcompound.etc"
    ];

    // 核心功能道具 ID（代币券、提取器、神器调整箱、新手装扮盒、副职材料包、异界徽章盒、自定义掉落等）
    public static readonly int[] CoreFunctionalStackableIds =
    [
        // 6档代币券礼盒
        840266001, 840266002, 840266003, 840266004, 840266005, 840266006,
        // 徽章单枚提取器 & 神器装扮属性调整箱 R4
        10009990, 10010001,
        // 异界技能徽章随机盒 & 新手装扮大礼盒
        840264999, 840265000,
        // 赛丽亚18个副职业材料包
        490912001, 490912002, 490912003, 490912004, 490912005, 490912006,
        490912007, 490912008, 490912009, 490912010, 490912011, 490912012,
        490912013, 490912014, 490912015, 490912016, 490912017, 490912018,
        // 90定制掉落物
        10000395, 10000396, 10000397
    ];

    public static Dictionary<int, string> ParseLst(PvfArchive archive, string lstPath)
    {
        var map = new Dictionary<int, string>();
        if (!archive.Contains(lstPath)) return map;
        var tokens = archive.ReadTokens(lstPath);
        int i = 0;
        // Skip optional leading header token(s) before int+string pairs
        while (i + 1 < tokens.Length)
        {
            if (tokens[i].Type == 0 && tokens[i + 1].Type is 3 or 6 or 7)
            {
                int id = tokens[i].Value;
                string rel = archive.ResolveString(tokens[i + 1].Value);
                map[id] = rel;
                i += 2;
            }
            else
            {
                i++;
            }
        }
        return map;
    }

    public static byte[] RemapTokens(PvfArchive source, string path, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var tokens = source.ReadTokens(path);
        byte[] output = new byte[tokens.Length * 5];
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            int val = tok.Value;
            if (tok.Type is 3 or 6 or 7 or 8)
            {
                string resolved = source.ResolveString(tok.Value);
                val = pool.GetOrAddScriptString(resolved);
            }
            output[i * 5] = tok.Type;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(i * 5 + 1, 4), val);
        }
        return output;
    }

    public static byte[] BuildLstWithAppendedEntries(
        PvfArchive target,
        string lstPath,
        IEnumerable<(int Id, string RelativePath)> additions,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        byte[] origRaw = target.ReadRaw(lstPath);
        var existing = ParseLst(target, lstPath);
        using var ms = new MemoryStream(origRaw.Length + 4096);
        ms.Write(origRaw);
        Span<byte> buf = stackalloc byte[5];
        foreach (var (id, relPath) in additions)
        {
            if (existing.ContainsKey(id)) continue;
            existing.Add(id, relPath);
            buf[0] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(buf[1..], id);
            ms.Write(buf);
            buf[0] = 7; // standard .lst path string token type (verify from target!)
            // Detect exact string token type used in target .lst
            byte strType = DetectLstStringTokenType(target, lstPath);
            buf[0] = strType;
            int strRef = pool.GetOrAddPath(relPath);
            BinaryPrimitives.WriteInt32LittleEndian(buf[1..], strRef);
            ms.Write(buf);
        }
        return ms.ToArray();
    }

    public static byte DetectLstStringTokenType(PvfArchive archive, string lstPath)
    {
        var tokens = archive.ReadTokens(lstPath);
        for (int i = 0; i + 1 < tokens.Length; i++)
        {
            if (tokens[i].Type == 0 && tokens[i + 1].Type is 3 or 6 or 7)
                return tokens[i + 1].Type;
        }
        return 7;
    }

    public static void RunAudit(string pvf90Path, string pvf95Path, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var readOpts = new PvfReadOptions { ChunkCacheBytes = 64 * 1024 * 1024, TextCacheBytes = 0 };
        using var p90 = PvfArchive.Open(pvf90Path, readOpts);
        using var p95 = PvfArchive.Open(pvf95Path, readOpts);

        Console.WriteLine($"[Audit] 90 PVF: {p90.FileCount} files ({p90.Format})");
        Console.WriteLine($"[Audit] 95 PVF: {p95.FileCount} files ({p95.Format})");

        var stk90 = ParseLst(p90, "stackable/stackable.lst");
        var stk95 = ParseLst(p95, "stackable/stackable.lst");
        var equ90 = ParseLst(p90, "equipment/equipment.lst");
        var equ95 = ParseLst(p95, "equipment/equipment.lst");
        var apd90 = ParseLst(p90, "appendage/appendage.lst");
        var apd95 = ParseLst(p95, "appendage/appendage.lst");

        Console.WriteLine($"[Audit] stackable.lst: 90={stk90.Count}, 95={stk95.Count}, type95={DetectLstStringTokenType(p95, "stackable/stackable.lst")}");
        Console.WriteLine($"[Audit] equipment.lst: 90={equ90.Count}, 95={equ95.Count}, type95={DetectLstStringTokenType(p95, "equipment/equipment.lst")}");
        Console.WriteLine($"[Audit] appendage.lst: 90={apd90.Count}, 95={apd95.Count}, type95={DetectLstStringTokenType(p95, "appendage/appendage.lst")}");

        // 1. Dump core gameplay text diffs
        string diffDir = Path.Combine(outDir, "gameplay_diffs");
        Directory.CreateDirectory(diffDir);
        var gameplaySummary = new List<object>();
        foreach (string path in CoreGameplayFiles)
        {
            bool in90 = p90.Contains(path);
            bool in95 = p95.Contains(path);
            string safe = path.Replace('/', '_');
            string? t90 = in90 ? p90.ReadText(path) : null;
            string? t95 = in95 ? p95.ReadText(path) : null;
            if (t90 is not null) File.WriteAllText(Path.Combine(diffDir, safe + ".90.txt"), t90);
            if (t95 is not null) File.WriteAllText(Path.Combine(diffDir, safe + ".95.txt"), t95);
            gameplaySummary.Add(new
            {
                path,
                in90,
                in95,
                bytes90 = in90 ? p90.FindFile(path)!.Size : 0,
                bytes95 = in95 ? p95.FindFile(path)!.Size : 0,
                sameText = t90 == t95
            });
        }

        // Also search for emblem/daphne etc files in both PVFs
        var daphneFiles90 = p90.Files.Where(f => f.Path.Contains("emblem", StringComparison.OrdinalIgnoreCase) && f.Path.EndsWith(".etc", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).OrderBy(x => x).ToArray();
        var daphneFiles95 = p95.Files.Where(f => f.Path.Contains("emblem", StringComparison.OrdinalIgnoreCase) && f.Path.EndsWith(".etc", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).OrderBy(x => x).ToArray();

        // 2. Inspect CoreFunctionalStackableIds + discover sub-items
        var coreItems = new List<object>();
        string itemDir = Path.Combine(outDir, "core_items");
        Directory.CreateDirectory(itemDir);
        foreach (int id in CoreFunctionalStackableIds)
        {
            bool has90 = stk90.TryGetValue(id, out string? rel90);
            bool has95 = stk95.TryGetValue(id, out string? rel95);
            string? full90 = has90 ? PvfArchive.NormalizePath("stackable/" + rel90) : null;
            string? full95 = has95 ? PvfArchive.NormalizePath("stackable/" + rel95) : null;
            if (full90 is not null && p90.Contains(full90))
                File.WriteAllText(Path.Combine(itemDir, $"{id}.90.txt"), p90.ReadText(full90));
            if (full95 is not null && p95.Contains(full95))
                File.WriteAllText(Path.Combine(itemDir, $"{id}.95.txt"), p95.ReadText(full95));
            coreItems.Add(new { id, in90 = has90, path90 = full90, in95 = has95, path95 = full95 });
        }

        // 3. Discover ALL 90-only stackables & equipments (by prefix / range) and check collisions with 95
        var onlyIn90Stk = stk90.Where(kv => !stk95.ContainsKey(kv.Key)).OrderBy(kv => kv.Key).ToList();
        var onlyIn90Equ = equ90.Where(kv => !equ95.ContainsKey(kv.Key)).OrderBy(kv => kv.Key).ToList();
        var onlyIn90Apd = apd90.Where(kv => !apd95.ContainsKey(kv.Key)).OrderBy(kv => kv.Key).ToList();

        // Check custom 90 ranges:
        // - 840264000..840266999 (Otherverse emblems / starter boxes / token cera vouchers)
        // - 490912000..490912999 (Celia expert job packs)
        // - 10000000..10020000 (custom drops, extractor, adjust box)
        // - 420960000..420960999 (artifact clones - note 95 has native!)
        // - 520xxxxxx / 70xxxxxxx / etc.
        var otherverseEmblems90 = stk90.Where(kv =>
            kv.Value.Contains("otherverse", StringComparison.OrdinalIgnoreCase) ||
            kv.Value.Contains("yijie", StringComparison.OrdinalIgnoreCase) ||
            kv.Value.Contains("skilldataup", StringComparison.OrdinalIgnoreCase) ||
            (kv.Key >= 840264000 && kv.Key <= 840266999)).OrderBy(kv => kv.Key).ToList();

        // Also inspect 840264999 contents if present to extract exact emblem IDs
        var apdIn90Only = onlyIn90Apd.Select(kv => new { id = kv.Key, path = kv.Value }).ToList();
        var apdConflictPaths = apd90.Where(kv => apd95.TryGetValue(kv.Key, out var p) && !string.Equals(p, kv.Value, StringComparison.OrdinalIgnoreCase))
            .Select(kv => new { id = kv.Key, path90 = kv.Value, path95 = apd95[kv.Key] }).ToList();

        // Sample 95JP item name string pool encoding (Ansi vs Wide)
        var sampleStk95 = stk95.Take(50).Select(kv => PvfArchive.NormalizePath("stackable/" + kv.Value)).Where(p95.Contains).ToList();
        int ansiNameTokens = 0, wideNameTokens = 0;
        foreach (string sp in sampleStk95)
        {
            var toks = p95.ReadTokens(sp);
            for (int i = 0; i + 1 < toks.Length; i++)
            {
                if (toks[i].Type == 3 && p95.ResolveString(toks[i].Value) == "[name]" && toks[i + 1].Type is 6 or 8)
                {
                    if ((toks[i + 1].Value & 1) != 0) wideNameTokens++; else ansiNameTokens++;
                }
            }
        }

        var report = new
        {
            pvf90 = new { path = pvf90Path, files = p90.FileCount, format = p90.Format, stackables = stk90.Count, equipments = equ90.Count, appendages = apd90.Count },
            pvf95 = new { path = pvf95Path, files = p95.FileCount, format = p95.Format, stackables = stk95.Count, equipments = equ95.Count, appendages = apd95.Count },
            sample95NameEncoding = new { ansiNameTokens, wideNameTokens },
            gameplaySummary,
            daphneFiles90,
            daphneFiles95,
            coreItems,
            onlyIn90Counts = new
            {
                stackables = onlyIn90Stk.Count,
                equipments = onlyIn90Equ.Count,
                appendages = onlyIn90Apd.Count
            },
            range840264_840266_count = otherverseEmblems90.Count,
            apdIn90OnlyCount = apdIn90Only.Count,
            apdConflictCount = apdConflictPaths.Count,
            apdIn90OnlySample = apdIn90Only.Take(20),
            apdConflictsSample = apdConflictPaths.Take(20)
        };

        File.WriteAllText(Path.Combine(outDir, "audit-summary.json"), JsonSerializer.Serialize(report, Json));
        File.WriteAllText(Path.Combine(outDir, "only_in_90_stackables_summary.txt"),
            string.Join('\n', onlyIn90Stk.GroupBy(kv => kv.Key / 100000).OrderBy(g => g.Key)
                .Select(g => $"prefix {g.Key}xxxxx: count={g.Count()}, min={g.Min(x => x.Key)}, max={g.Max(x => x.Key)}, sample={g.First().Value}")));
        File.WriteAllText(Path.Combine(outDir, "only_in_90_equipments_summary.txt"),
            string.Join('\n', onlyIn90Equ.GroupBy(kv => kv.Key / 100000).OrderBy(g => g.Key)
                .Select(g => $"prefix {g.Key}xxxxx: count={g.Count()}, min={g.Min(x => x.Key)}, max={g.Max(x => x.Key)}, sample={g.First().Value}")));

        Console.WriteLine($"[Audit] Done! Report saved to {Path.Combine(outDir, "audit-summary.json")}");
    }
}
