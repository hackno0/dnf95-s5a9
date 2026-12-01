using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pvf90Fusion;

// 安全 NPK 补丁生成器：
// 1. copy-safe / pack-delta 绝不覆盖 95JP 2.2.7 ImagePacks2 中的任何既有 IMG（彻底保护宽屏、新模型与 4758 稀有时装）。
// 2. 将部分重叠的 90 定制 NPK（如 7961 精确补图、女枪面部补帧）中仅 95 缺失的 IMG 无损抽取打包成单个 zz_dnf90_delta_missing_imgs.NPK。
// 3. 完整列出 85 个零冲突 NPK 的部署清单（可直接硬链接/复制到 95 客户端 ImagePacks2）。
internal static class NpkOverlayPacker
{
    private static readonly byte[] Magic = "NeoplePack_Bill\0"u8.ToArray();
    private static readonly byte[] PathXorKey = BuildPathXorKey();

    private static byte[] BuildPathXorKey()
    {
        const string key = "puchikon@neople dungeon and fighter DNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNF";
        byte[] buf = new byte[256];
        byte[] ascii = Encoding.ASCII.GetBytes(key);
        Array.Copy(ascii, buf, Math.Min(ascii.Length, 255));
        buf[255] = 0;
        return buf;
    }

    public static void PackSafeOverlay(string npkAuditJsonPath, string npk95Dir, string outNpkDir, string mode)
    {
        Directory.CreateDirectory(outNpkDir);
        using var doc = JsonDocument.Parse(File.ReadAllText(npkAuditJsonPath));
        var root = doc.RootElement;

        // Build complete set of 95 IMG paths
        var img95 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(npk95Dir, "*.npk", SearchOption.TopDirectoryOnly))
        {
            foreach (var e in NpkAuditor.ReadIndex(file))
                img95.Add(e.ImgPath);
        }

        // Extract genuinely missing IMGs from safe partial-overlap fashion/face NPKs (explicitly excluding cxx_newmodel_partial_*)
        var deltaItems = new List<(string ImgPath, byte[] Data, string SourceNpk)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in root.GetProperty("partialOverlap").EnumerateArray())
        {
            string file = item.GetProperty("file").GetString()!;
            string sourcePath = item.GetProperty("sourcePath").GetString()!;
            // 95JP 2.2.7 原生支持新旧模型切换（DisplayCompat.ini），严禁搬入旧 90 新模型补丁
            if (file.StartsWith("cxx_newmodel_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!File.Exists(sourcePath)) continue;

            var entries = NpkAuditor.ReadIndex(sourcePath);
            using var fs = File.OpenRead(sourcePath);
            foreach (var entry in entries)
            {
                if (img95.Contains(entry.ImgPath)) continue;
                if (!seen.Add(entry.ImgPath)) continue;
                byte[] buf = new byte[entry.Size];
                fs.Seek(entry.Offset, SeekOrigin.Begin);
                fs.ReadExactly(buf);
                deltaItems.Add((entry.ImgPath, buf, file));
            }
        }

        string deltaNpkPath = Path.Combine(outNpkDir, "zz_dnf90_delta_missing_imgs.NPK");
        if (deltaItems.Count > 0)
        {
            WriteNpk(deltaNpkPath, deltaItems.Select(x => (x.ImgPath, x.Data)).ToList());
            // Readback check
            var verify = NpkAuditor.ReadIndex(deltaNpkPath);
            if (verify.Count != deltaItems.Count)
                throw new InvalidDataException($"打包后 NPK 条目数不符: expected={deltaItems.Count}, actual={verify.Count}");
            Console.WriteLine($"[NPK-Overlay] Packed {deltaItems.Count} missing IMGs -> {deltaNpkPath} ({new FileInfo(deltaNpkPath).Length:N0} bytes)");
        }

        // Build clean manifest of zero-collision NPKs (categorized so operator can choose full vs light)
        var zeroCollisionList = new List<object>();
        foreach (var item in root.GetProperty("zeroCollision").EnumerateArray())
        {
            string file = item.GetProperty("file").GetString()!;
            string sourcePath = item.GetProperty("sourcePath").GetString()!;
            long bytes = item.GetProperty("bytes").GetInt64();
            int totalImgs = item.GetProperty("totalImgs").GetInt32();
            string category = ClassifyNpk(file);
            zeroCollisionList.Add(new { file, sourcePath, bytes, totalImgs, category });

            if (mode.Equals("copy-safe", StringComparison.OrdinalIgnoreCase) && File.Exists(sourcePath))
            {
                string dest = Path.Combine(outNpkDir, file);
                if (!File.Exists(dest)) File.Copy(sourcePath, dest);
            }
        }

        var manifest = new
        {
            createdUtc = DateTimeOffset.UtcNow,
            mode,
            deltaNpk = deltaItems.Count > 0 ? deltaNpkPath : null,
            deltaImgCount = deltaItems.Count,
            excludedNewModelNpks = new[] { "cxx_newmodel_partial_01_20261122.NPK", "cxx_newmodel_partial_02_20261122.NPK" },
            zeroCollisionCount = zeroCollisionList.Count,
            zeroCollisionNpks = zeroCollisionList
        };
        File.WriteAllText(Path.Combine(outNpkDir, "npk-overlay-manifest.json"), JsonSerializer.Serialize(manifest, FusionAudit.Json));
        Console.WriteLine($"[NPK-Overlay] Manifest written with {zeroCollisionList.Count} zero-collision NPKs + {deltaItems.Count} delta IMGs.");
    }

    private static string ClassifyNpk(string file)
    {
        string f = file.ToLowerInvariant();
        if (f.Contains("dragon") || f.Contains("atpriest_artifact") || f.Contains("cxx_artifact_")) return "dragon-artifact";
        if (f.Contains("aura")) return "aura-446";
        if (f.Contains("weapon")) return "weapon-1329";
        if (f.Contains("fashion") || f.Contains("avatar115") || f.Contains("future_") || f.Contains("delta") || f.Contains("conflict_") || f.Contains("remaining_")) return "warm-fashion-7961";
        return "misc-safe";
    }

    private static void WriteNpk(string outPath, List<(string ImgPath, byte[] Data)> entries)
    {
        int count = entries.Count;
        // Header (16) + Count (4) + Entries (count * 264) + SHA256 (32)
        int headerAndTableLen = 16 + 4 + count * 264;
        uint dataStartOffset = checked((uint)(headerAndTableLen + 32));

        byte[] headerAndTable = new byte[headerAndTableLen];
        Buffer.BlockCopy(Magic, 0, headerAndTable, 0, 16);
        BinaryPrimitives.WriteInt32LittleEndian(headerAndTable.AsSpan(16, 4), count);

        uint cursor = dataStartOffset;
        for (int i = 0; i < count; i++)
        {
            int off = 20 + i * 264;
            BinaryPrimitives.WriteUInt32LittleEndian(headerAndTable.AsSpan(off, 4), cursor);
            BinaryPrimitives.WriteUInt32LittleEndian(headerAndTable.AsSpan(off + 4, 4), (uint)entries[i].Data.Length);
            byte[] pathBytes = Encoding.UTF8.GetBytes(entries[i].ImgPath);
            if (pathBytes.Length >= 256) throw new InvalidDataException("IMG 路径超过 255 字节: " + entries[i].ImgPath);
            for (int j = 0; j < 256; j++)
            {
                byte plain = j < pathBytes.Length ? pathBytes[j] : (byte)0;
                headerAndTable[off + 8 + j] = (byte)(plain ^ PathXorKey[j]);
            }
            cursor = checked(cursor + (uint)entries[i].Data.Length);
        }

        // Standard DNF NPK SHA256 covers the first (headerAndTableLen / 17 * 17) bytes
        int hashLen = (headerAndTableLen / 17) * 17;
        byte[] sha256 = SHA256.HashData(headerAndTable.AsSpan(0, hashLen));

        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(headerAndTable);
        fs.Write(sha256);
        foreach (var (_, data) in entries)
            fs.Write(data);
    }
}
