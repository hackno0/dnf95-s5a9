using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Pvf90Fusion;

// DNF NPK (NeoplePack_Bill) 只读索引器与安全叠加打包器
internal static class NpkAuditor
{
    private static readonly byte[] Magic = "NeoplePack_Bill\0"u8.ToArray();
    private static readonly byte[] PathXorKey = BuildPathXorKey();

    private static byte[] BuildPathXorKey()
    {
        // Standard DNF NPK path XOR key (256 bytes)
        const string key = "puchikon@neople dungeon and fighter DNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNFDNF";
        byte[] buf = new byte[256];
        byte[] ascii = Encoding.ASCII.GetBytes(key);
        Array.Copy(ascii, buf, Math.Min(ascii.Length, 255));
        buf[255] = 0;
        return buf;
    }

    public readonly record struct NpkEntry(string ImgPath, uint Offset, uint Size);

    public static List<NpkEntry> ReadIndex(string npkPath)
    {
        using var fs = File.OpenRead(npkPath);
        byte[] header = new byte[20];
        if (fs.Read(header, 0, 20) < 20) return [];
        if (!header.AsSpan(0, 16).SequenceEqual(Magic)) return [];
        int count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16, 4));
        if (count <= 0 || count > 200_000) return [];

        byte[] indexBytes = new byte[count * 264];
        if (fs.Read(indexBytes, 0, indexBytes.Length) < indexBytes.Length) return [];

        var list = new List<NpkEntry>(count);
        byte[] nameBuf = new byte[256];
        for (int i = 0; i < count; i++)
        {
            int off = i * 264;
            uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(indexBytes.AsSpan(off, 4));
            uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(indexBytes.AsSpan(off + 4, 4));
            int len = 0;
            for (int j = 0; j < 256; j++)
            {
                byte dec = (byte)(indexBytes[off + 8 + j] ^ PathXorKey[j]);
                if (dec == 0) break;
                nameBuf[len++] = dec;
            }
            string imgPath = Encoding.UTF8.GetString(nameBuf, 0, len).Replace('\\', '/').ToLowerInvariant();
            list.Add(new(imgPath, dataOffset, dataSize));
        }
        return list;
    }

    public static void AuditNpkDirectories(string npk90Dir, string npk95Dir, string? clientArtifactsCsv, string outDir)
    {
        Directory.CreateDirectory(outDir);
        Console.WriteLine($"[NPK] Scanning 95 ImagePacks2: {npk95Dir}");
        var img95 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int npk95Count = 0;
        foreach (string file in Directory.EnumerateFiles(npk95Dir, "*.npk", SearchOption.TopDirectoryOnly))
        {
            npk95Count++;
            string name = Path.GetFileName(file);
            foreach (var entry in ReadIndex(file))
                img95.TryAdd(entry.ImgPath, name);
        }
        Console.WriteLine($"[NPK] 95 indexed {npk95Count} NPKs, {img95.Count} unique IMGs");

        // Collect 90 customized NPK names from client_artifacts.csv if provided, else scan npk90Dir directly
        var custom90Npks = new List<string>();
        if (!string.IsNullOrEmpty(clientArtifactsCsv) && File.Exists(clientArtifactsCsv))
        {
            foreach (string line in File.ReadLines(clientArtifactsCsv).Skip(1))
            {
                if (!line.Contains(".npk", StringComparison.OrdinalIgnoreCase)) continue;
                // Extract .npk filename or full path
                foreach (string part in line.Split(','))
                {
                    string trimmed = part.Trim().Trim('"');
                    if (trimmed.EndsWith(".npk", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
                    {
                        custom90Npks.Add(trimmed);
                        break;
                    }
                }
            }
            custom90Npks = custom90Npks.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (custom90Npks.Count == 0)
        {
            custom90Npks = Directory.EnumerateFiles(npk90Dir, "*.npk", SearchOption.TopDirectoryOnly).ToList();
        }

        Console.WriteLine($"[NPK] Auditing {custom90Npks.Count} 90-end custom NPKs against 95 ImagePacks2...");
        var zeroCollision = new List<object>();
        var partialOverlap = new List<object>();
        var fullOverlap = new List<object>();
        long zeroCollisionBytes = 0;

        foreach (string npkPath in custom90Npks.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            var entries = ReadIndex(npkPath);
            int total = entries.Count;
            int overlap = 0;
            var sampleOverlaps = new List<string>();
            foreach (var e in entries)
            {
                if (img95.TryGetValue(e.ImgPath, out string? owner95))
                {
                    overlap++;
                    if (sampleOverlaps.Count < 5) sampleOverlaps.Add($"{e.ImgPath} (95:{owner95})");
                }
            }
            long size = new FileInfo(npkPath).Length;
            var rec = new
            {
                file = Path.GetFileName(npkPath),
                sourcePath = npkPath,
                bytes = size,
                totalImgs = total,
                newImgs = total - overlap,
                overlapImgs = overlap,
                sampleOverlaps
            };
            if (overlap == 0) { zeroCollision.Add(rec); zeroCollisionBytes += size; }
            else if (overlap < total) partialOverlap.Add(rec);
            else fullOverlap.Add(rec);
        }

        var summary = new
        {
            npk95Count,
            img95Unique = img95.Count,
            audited90CustomNpks = custom90Npks.Count,
            zeroCollisionCount = zeroCollision.Count,
            zeroCollisionBytes,
            partialOverlapCount = partialOverlap.Count,
            fullOverlapCount = fullOverlap.Count,
            zeroCollision,
            partialOverlap,
            fullOverlap
        };
        string reportPath = Path.Combine(outDir, "npk-audit.json");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(summary, FusionAudit.Json));
        Console.WriteLine($"[NPK] Zero-collision: {zeroCollision.Count} ({zeroCollisionBytes / 1024.0 / 1024.0:F1} MB), Partial overlap: {partialOverlap.Count}, Full overlap: {fullOverlap.Count}");
        Console.WriteLine($"[NPK] Report written to {reportPath}");
    }
}
