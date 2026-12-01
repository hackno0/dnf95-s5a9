using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpsControlCenter.Services;

// 读取 95JP 2.2.7 catalog.browse.db (285k 物品) + icon-cache/icon-index.json + icons.pack (107k 预渲染 PNG 图标)
// 同时内置 90 融合核心自定义道具索引，确保 GM 发物品栏即搜即见。
public sealed class CatalogIconService
{
    private readonly OpsControlOptions options;
    private readonly Dictionary<(string Path, int Frame), (long Offset, int Bytes)> iconMap = new();
    private readonly Dictionary<int, (string Path, int Frame)> itemIconCache = new();
    private readonly object iconLock = new();
    private bool iconsLoaded;

    // 90 融合核心自定义道具快捷目录（即使 catalog.browse.db 尚未重建也可秒搜）
    private static readonly CatalogItemDto[] BuiltinFusionItems =
    [
        new(840266001, "200代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840266002, "500代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840266003, "1000代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840266004, "2000代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840266005, "5000代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840266006, "10000代币券兑换券", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1250),
        new(840264999, "异界徽章自选礼盒", "消耗品", "全部职业", "史诗", "booster", 1, "Item/emblem/emblem_platinum.img", 172),
        new(840265000, "新手高级装扮自选礼盒", "消耗品", "全部职业", "稀有", "booster", 30, "Item/stackable/cash.img", 3164),
        new(10009990, "装扮徽章提取器", "徽章", "全部职业", "普通", "emblem", 1, "Item/stackable/consumption.img", 313),
        new(10010001, "装扮属性调整箱（神器）", "消耗品", "全部职业", "神器", "etc", 1, "Item/stackable/consumption.img", 899),
        new(900000030, "30天黑钻特权卡", "消耗品", "全部职业", "神器", "cash", 1, "Item/stackable/cash.img", 1),
        new(2683400, "特权每日疲劳药", "消耗品", "全部职业", "稀有", "etc", 1, "Item/IconStackable.img", 0),
        new(2682582, "深渊派对通行证", "消耗品", "全部职业", "稀有", "etc", 1, "Item/IconStackable.img", 0),
        new(3326, "深渊派对邀请函", "材料", "全部职业", "稀有", "material", 1, "Item/IconMaterial.img", 0),
        new(15, "装备品级调整箱", "消耗品", "全部职业", "稀有", "cash", 1, "Item/IconStackable.img", 0),
        new(1, "复活币", "材料", "全部职业", "普通", "etc", 1, "Item/IconStackable.img", 5),
        new(490912001, "黑色小晶块补给包（100个）", "消耗品", "全部职业", "普通", "booster", 1, "Item/IconMaterial.img", 9),
        new(490912002, "蓝色小晶块补给包（100个）", "消耗品", "全部职业", "普通", "booster", 1, "Item/IconMaterial.img", 9),
        new(490912003, "红色小晶块补给包（100个）", "消耗品", "全部职业", "普通", "booster", 1, "Item/IconMaterial.img", 9),
        new(490912004, "白色小晶块补给包（100个）", "消耗品", "全部职业", "普通", "booster", 1, "Item/IconMaterial.img", 9),
        new(490912005, "无色小晶块补给包（100个）", "消耗品", "全部职业", "普通", "booster", 1, "Item/IconMaterial.img", 9),
        new(490799920, "一期神器装扮礼盒（男鬼剑士）", "消耗品", "鬼剑士", "神器", "booster", 1, "Item/stackable/cash.img", 1),
        new(420960000, "神器克隆装扮 帽子", "装备", "全部职业", "神器", "hat avatar", 1, "Item/stackable/cash.img", 1),
        new(495280000, "2013吉蛇祈福装扮套装礼盒（暖暖）", "消耗品", "鬼剑士", "高级", "booster", 1, "Item/stackable/cash.img", 1),
        new(840269100, "天1 冥域天空套自选礼盒", "消耗品", "全部职业", "稀有", "booster", 1, "Item/stackable/cash.img", 1),
        new(10309901, "浓缩的魔能石 (30~50个)", "消耗品", "全部职业", "史诗", "booster", 1, "Item/IconMaterial.img", 0),
        new(2675334, "装备继承核心材料", "材料", "全部职业", "神器", "material", 1, "Item/IconMaterial.img", 0)
    ];

    public sealed record CatalogItemDto(int Id, string Name, string Kind, string Job, string Rarity, string Slot, int Level, string IconPath, int IconFrame);

    public CatalogIconService(OpsControlOptions options)
    {
        this.options = options;
    }

    public bool IsCatalogReady => !string.IsNullOrWhiteSpace(options.CatalogDbPath) && File.Exists(options.CatalogDbPath);

    private void EnsureIconsLoaded()
    {
        if (iconsLoaded) return;
        lock (iconLock)
        {
            if (iconsLoaded) return;
            iconsLoaded = true;
            if (string.IsNullOrWhiteSpace(options.IconIndexPath) || !File.Exists(options.IconIndexPath) ||
                string.IsNullOrWhiteSpace(options.IconsPackPath) || !File.Exists(options.IconsPackPath))
                return;
            try
            {
                using var fs = File.OpenRead(options.IconIndexPath);
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("icons", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        string path = (el.GetProperty("path").GetString() ?? "").Replace('\\', '/').ToLowerInvariant();
                        int frame = el.GetProperty("frame").GetInt32();
                        long offset = el.GetProperty("offset").GetInt64();
                        int bytes = el.GetProperty("bytes").GetInt32();
                        iconMap.TryAdd((path, frame), (offset, bytes));
                    }
                }
            }
            catch { }
        }
    }

    public CatalogItemDto[] Search(string? query, string? kind, string? rarity, int page = 1, int pageSize = 40)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        string q = (query ?? "").Trim();
        string normKind = (kind ?? "").Trim().ToLowerInvariant() switch
        {
            "equipment" => "装备",
            "stackable" => "消耗品",
            _ => (kind ?? "").Trim()
        };

        // Always match built-in 90 fusion items first on page 1
        var results = new List<CatalogItemDto>(pageSize);
        var seenIds = new HashSet<int>();
        if (page == 1)
        {
            foreach (var item in BuiltinFusionItems)
            {
                if (!string.IsNullOrEmpty(normKind) && !item.Kind.Contains(normKind, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(rarity) && !item.Rarity.Contains(rarity, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(q) ||
                    item.Id.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    item.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(item);
                    seenIds.Add(item.Id);
                    lock (iconLock) itemIconCache.TryAdd(item.Id, (item.IconPath.ToLowerInvariant(), item.IconFrame));
                }
            }
        }

        if (!IsCatalogReady || results.Count >= pageSize) return results.Take(pageSize).ToArray();

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = options.CatalogDbPath, Mode = SqliteOpenMode.ReadOnly }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();

            // 若是纯数字精确 ID，仅走 PRIMARY KEY 索引 0.1ms 命中，绝不触发 529MB 全表 LIKE 扫描！
            if (!string.IsNullOrEmpty(q) && int.TryParse(q, out int exactId))
            {
                using var pkCmd = conn.CreateCommand();
                pkCmd.CommandText = "SELECT id,name,kind,job,rarity,slot,level,summary FROM items WHERE id=$eid LIMIT 1";
                pkCmd.Parameters.AddWithValue("$eid", exactId);
                using var pr = pkCmd.ExecuteReader();
                if (pr.Read() && seenIds.Add(pr.GetInt32(0)))
                {
                    AddRow(pr, results);
                }
                return results.Take(pageSize).ToArray();
            }

            var where = new List<string>();
            if (!string.IsNullOrEmpty(q))
            {
                where.Add("name LIKE $q");
                cmd.Parameters.AddWithValue("$q", "%" + q + "%");
            }
            if (!string.IsNullOrEmpty(normKind))
            {
                where.Add("kind = $kind");
                cmd.Parameters.AddWithValue("$kind", normKind);
            }
            if (!string.IsNullOrEmpty(rarity))
            {
                where.Add("rarity = $rarity");
                cmd.Parameters.AddWithValue("$rarity", rarity);
            }

            string whereSql = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
            int offset = (page - 1) * pageSize;
            // 不对 529MB 大表做无索引全表排序，命中 LIMIT 即止
            cmd.CommandText = $"SELECT id,name,kind,job,rarity,slot,level,summary FROM items {whereSql} LIMIT $lim OFFSET $off";
            cmd.Parameters.AddWithValue("$lim", pageSize);
            cmd.Parameters.AddWithValue("$off", offset);

            using var r = cmd.ExecuteReader();
            while (r.Read() && results.Count < pageSize)
            {
                int id = r.GetInt32(0);
                if (!seenIds.Add(id)) continue;
                AddRow(r, results);
            }
        }
        catch { }
        return results.ToArray();
    }

    private void AddRow(SqliteDataReader r, List<CatalogItemDto> results)
    {
        int id = r.GetInt32(0);
        string iconPath = "";
        int iconFrame = 0;
        try
        {
            using var doc = JsonDocument.Parse(r.GetString(7));
            if (doc.RootElement.TryGetProperty("iconPath", out var ip)) iconPath = ip.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("iconFrame", out var ifr)) iconFrame = ifr.GetInt32();
        }
        catch { }
        results.Add(new(id, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6), iconPath, iconFrame));
        if (!string.IsNullOrEmpty(iconPath))
            lock (iconLock) itemIconCache[id] = (iconPath.Replace('\\', '/').ToLowerInvariant(), iconFrame);
    }

    public byte[]? TryGetIconPng(int itemId)
    {
        EnsureIconsLoaded();
        if (iconMap.Count == 0 || string.IsNullOrWhiteSpace(options.IconsPackPath) || !File.Exists(options.IconsPackPath))
            return null;

        (string Path, int Frame) key;
        bool found;
        lock (iconLock) found = itemIconCache.TryGetValue(itemId, out key);

        if (!found)
        {
            var builtin = BuiltinFusionItems.FirstOrDefault(x => x.Id == itemId);
            if (builtin is not null)
            {
                key = (builtin.IconPath.Replace('\\', '/').ToLowerInvariant(), builtin.IconFrame);
                found = true;
            }
            else if (IsCatalogReady)
            {
                try
                {
                    var cs = new SqliteConnectionStringBuilder { DataSource = options.CatalogDbPath, Mode = SqliteOpenMode.ReadOnly }.ToString();
                    using var conn = new SqliteConnection(cs);
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT summary FROM items WHERE id=$id";
                    cmd.Parameters.AddWithValue("$id", itemId);
                    if (cmd.ExecuteScalar() is string summary)
                    {
                        using var doc = JsonDocument.Parse(summary);
                        string ip = doc.RootElement.TryGetProperty("iconPath", out var p) ? (p.GetString() ?? "") : "";
                        int ifr = doc.RootElement.TryGetProperty("iconFrame", out var f) ? f.GetInt32() : 0;
                        if (!string.IsNullOrEmpty(ip))
                        {
                            key = (ip.Replace('\\', '/').ToLowerInvariant(), ifr);
                            found = true;
                            lock (iconLock) itemIconCache[itemId] = key;
                        }
                    }
                }
                catch { }
            }
        }

        if (!found || !iconMap.TryGetValue(key, out var loc)) return null;
        try
        {
            using var fs = new FileStream(options.IconsPackPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] buf = new byte[loc.Bytes];
            fs.Seek(loc.Offset, SeekOrigin.Begin);
            fs.ReadExactly(buf);
            return buf;
        }
        catch { return null; }
    }
}
