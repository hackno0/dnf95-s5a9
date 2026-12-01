using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PvfLib;
using static PvfLib.Format.PvfCodec;

namespace Pvf90Fusion;

// 支持替换既有条目与追加新条目的 protected_nkpi 写包器。
// 保持原 Ansi/Wide 池前缀不变，仅向池尾追加新串，并按精确规范重建 hash 表。
internal sealed class ProtectedPvfWriter
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding FallbackGb18030;
    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(false, false, true);

    static ProtectedPvfWriter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        FallbackGb18030 = Encoding.GetEncoding("GB18030");
    }

    private readonly byte[] source;
    private readonly byte[] header;
    private readonly byte[] table;
    private readonly byte[] names;
    private readonly int count, hashOffset, nameOffset, groupOffset, bodyOffset, bodySize;
    private readonly (int End, int Size)[] groups;
    private readonly Dictionary<string, int> pathToIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly int wideRecord, tailOffset;
    private readonly bool namesPrefixMirrorsAnsiHeader;

    public byte[] OriginalAnsi { get; }
    public byte[] OriginalWide { get; }
    public int OriginalFileCount => count;
    public int OriginalGroupCount => groups.Length;
    public int SplitOverlappingEntries { get; private set; }

    public ProtectedPvfWriter(byte[] input)
    {
        source = input;
        if (input.Length < 48) throw new InvalidDataException("PVF 归档头不完整");
        header = input[..48];
        Crypt(header, "hEAd", true);
        if (U32(header, 0) != 0x69706B6E) throw new InvalidDataException("仅支持 protected_nkpi 格式");
        count = Size(header, 24);
        bodySize = Size(header, 32);
        int groupCount = Size(header, 36), hashSize = Size(header, 40), nameSize = Size(header, 44);
        hashOffset = checked(48 + count * 24);
        nameOffset = checked(hashOffset + hashSize);
        groupOffset = checked(nameOffset + nameSize);
        bodyOffset = checked(groupOffset + groupCount * 8);
        if ((long)bodyOffset + bodySize != input.Length) throw new InvalidDataException("PVF 区段边界不符");

        table = input[48..hashOffset];
        names = input[nameOffset..groupOffset];
        namesPrefixMirrorsAnsiHeader = names.Length >= 16 && names.AsSpan(0, 8).SequenceEqual(names.AsSpan(8, 8));

        int at = 8;
        OriginalAnsi = ReadPool(ref at, "StRa", 0xAA74472E);
        wideRecord = at;
        OriginalWide = ReadPool(ref at, "StRw", 0x9A82F037);
        tailOffset = at;
        if ((OriginalWide.Length & 1) != 0) throw new InvalidDataException("Unicode 字符串池长度不是偶数");

        byte[] groupTable = input[groupOffset..bodyOffset];
        Crypt(groupTable, "grpi", true);
        groups = new (int, int)[groupCount];
        int previous = 0;
        for (int i = 0; i < groupCount; i++)
        {
            int end = Size(groupTable, i * 8), size = Size(groupTable, i * 8 + 4);
            if (end <= previous || end > bodySize) throw new InvalidDataException("PVF 压缩组边界无效");
            groups[i] = (end, size);
            previous = end;
        }
        if (previous != bodySize) throw new InvalidDataException("PVF 压缩组未覆盖归档体");

        for (int i = 0; i < count; i++)
        {
            int off = i * 24;
            int group = Size(table, off + 8), start = Size(table, off + 12), size = Size(table, off + 16);
            if (group >= groups.Length || (long)start + size > groups[group].Size)
                throw new InvalidDataException("PVF 条目越界");
            string dir = Resolve(I32(table, off + 4), OriginalAnsi, OriginalWide);
            string leaf = Resolve(I32(table, off), OriginalAnsi, OriginalWide);
            string fullPath = PvfArchive.NormalizePath(dir.Length == 0 ? leaf : dir + "/" + leaf);
            pathToIndex.TryAdd(fullPath, i);
        }
    }

    public bool ContainsPath(string normalizedPath) => pathToIndex.ContainsKey(normalizedPath);

    public StringPoolBuilder CreateStringPoolBuilder() => new(OriginalAnsi, OriginalWide);

    private byte[] ReadPool(ref int at, string key, uint xor)
    {
        uint packed = U32(names, at) ^ xor;
        uint size = U32(names, at + 4) ^ packed;
        at = checked(at + 8);
        if (packed == 0 || packed > MaxBytes || size > MaxBytes || (long)at + packed > names.Length)
            throw new InvalidDataException("字符串池边界错误");
        byte[] raw = names.AsSpan(at, (int)packed).ToArray();
        at += (int)packed;
        Crypt(raw, key, true, 0x269EC9);
        return Inflate(raw, (int)size);
    }

    private static string Resolve(int value, byte[] ansi, byte[] wide)
    {
        if (value < 0) return "";
        bool isWide = (value & 1) != 0;
        byte[] bytes = isWide ? wide : ansi;
        int start = isWide ? value - 1 : value / 2;
        int step = isWide ? 2 : 1;
        int end = start;
        if (start >= bytes.Length || (isWide && (start & 1) != 0))
            throw new InvalidDataException($"字符串偏移越界: {value}");
        while (end + step <= bytes.Length && (bytes[end] != 0 || (isWide && bytes[end + 1] != 0)))
            end += step;
        if (end + step > bytes.Length)
            throw new InvalidDataException($"字符串未终止: {value}");
        if (isWide) return Encoding.Unicode.GetString(bytes, start, end - start);
        var span = bytes.AsSpan(start, end - start);
        try { return StrictUtf8.GetString(span); }
        catch (DecoderFallbackException) { return FallbackGb18030.GetString(span); }
    }

    private static byte[] Deflate(byte[] raw, string key, uint magic = 0x269EC3)
    {
        using var result = new MemoryStream();
        using (var zlib = new ZLibStream(result, CompressionLevel.SmallestSize, true))
            zlib.Write(raw);
        byte[] packed = result.ToArray();
        Crypt(packed, key, true, magic);
        return packed;
    }

    private static void Put(byte[] buffer, int at, int value)
        => BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(at, 4), value);

    public sealed record AppendEntry(string NormalizedPath, byte[] Data, int DataType = 1);

    public byte[] Build(
        IReadOnlyDictionary<string, byte[]> replacements,
        IReadOnlyList<AppendEntry> appends,
        StringPoolBuilder poolBuilder,
        int appendGroupMaxRawBytes = 256 * 1024)
    {
        // 1. Validate replacements & appends
        var replaceByIndex = new Dictionary<int, byte[]>();
        var touchedGroups = new HashSet<int>();
        foreach (var (path, raw) in replacements)
        {
            string norm = PvfArchive.NormalizePath(path);
            if (!pathToIndex.TryGetValue(norm, out int idx))
                throw new InvalidDataException("替换目标不存在: " + norm);
            if (I32(table, idx * 24 + 20) == 1 && raw.Length % 5 != 0)
                throw new InvalidDataException("脚本替换长度不是5的倍数: " + norm);
            replaceByIndex.Add(idx, raw);
            touchedGroups.Add(I32(table, idx * 24 + 8));
        }

        var seenAppends = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolvedAppends = new List<(int NameRef, int DirRef, byte[] Data, int DataType, string Path)>(appends.Count);
        foreach (var item in appends)
        {
            string norm = PvfArchive.NormalizePath(item.NormalizedPath);
            if (pathToIndex.ContainsKey(norm))
                throw new InvalidDataException("追加目标已存在，应走替换路径: " + norm);
            if (!seenAppends.Add(norm))
                throw new InvalidDataException("追加列表含重复路径: " + norm);
            if (item.DataType == 1 && item.Data.Length % 5 != 0)
                throw new InvalidDataException("追加脚本长度不是5的倍数: " + norm);
            int slash = norm.LastIndexOf('/');
            string dir = slash < 0 ? "" : norm[..slash];
            string leaf = slash < 0 ? norm : norm[(slash + 1)..];
            int dirRef = dir.Length == 0 ? -1 : poolBuilder.GetOrAddPath(dir);
            int nameRef = poolBuilder.GetOrAddPath(leaf);
            resolvedAppends.Add((nameRef, dirRef, item.Data, item.DataType, norm));
        }

        byte[] newAnsi = poolBuilder.ToAnsiArray();
        byte[] newWide = poolBuilder.ToWideArray();
        if (newAnsi.Length < OriginalAnsi.Length || !newAnsi.AsSpan(0, OriginalAnsi.Length).SequenceEqual(OriginalAnsi))
            throw new InvalidDataException("Ansi 字符串池原前缀遭到破坏");
        if (newWide.Length < OriginalWide.Length || !newWide.AsSpan(0, OriginalWide.Length).SequenceEqual(OriginalWide))
            throw new InvalidDataException("Wide 字符串池原前缀遭到破坏");

        // 2. Rebuild existing groups + append new groups
        var membersByGroup = Enumerable.Range(0, count)
            .Where(i => touchedGroups.Contains(I32(table, i * 24 + 8)))
            .GroupBy(i => I32(table, i * 24 + 8))
            .ToDictionary(g => g.Key, g => g.OrderBy(i => I32(table, i * 24 + 12)).ToArray());

        int newCount = checked(count + resolvedAppends.Count);
        byte[] newTable = new byte[checked(newCount * 24)];
        Buffer.BlockCopy(table, 0, newTable, 0, table.Length);

        var newGroupsList = new List<(int End, int Size)>(groups.Length + Math.Max(1, resolvedAppends.Count / 64));
        using var body = new MemoryStream(checked(bodySize + resolvedAppends.Sum(x => x.Data.Length / 2 + 16)));
        int previous = 0;

        for (int group = 0; group < groups.Length; group++)
        {
            int size = groups[group].Size;
            byte[] compressed = source.AsSpan(bodyOffset + previous, groups[group].End - previous).ToArray();
            if (touchedGroups.Contains(group))
            {
                Crypt(compressed, "bODy", true);
                byte[] raw = Inflate(compressed, size);
                using var rebuilt = new MemoryStream(raw.Length + 4096);
                int end = 0;
                foreach (int idx in membersByGroup[group])
                {
                    int off = idx * 24;
                    int start = I32(table, off + 12);
                    int length = I32(table, off + 16);
                    if (start < end && length > 0) SplitOverlappingEntries++;
                    if (start > end) rebuilt.Write(raw.AsSpan(end, start - end));
                    Put(newTable, off + 12, checked((int)rebuilt.Length));
                    if (replaceByIndex.TryGetValue(idx, out var replacement))
                    {
                        rebuilt.Write(replacement);
                        Put(newTable, off + 16, replacement.Length);
                    }
                    else
                    {
                        rebuilt.Write(raw.AsSpan(start, length));
                    }
                    end = Math.Max(end, start + length);
                }
                if (end < raw.Length) rebuilt.Write(raw.AsSpan(end));
                size = checked((int)rebuilt.Length);
                compressed = Deflate(rebuilt.ToArray(), "bODy");
            }
            body.Write(compressed);
            newGroupsList.Add((checked((int)body.Length), size));
            previous = groups[group].End;
        }

        // Pack appended entries into new compressed groups
        if (resolvedAppends.Count > 0)
        {
            using var chunk = new MemoryStream(appendGroupMaxRawBytes);
            int curGroupIndex = newGroupsList.Count;
            void FlushChunk()
            {
                if (chunk.Length == 0) return;
                byte[] rawChunk = chunk.ToArray();
                byte[] packed = Deflate(rawChunk, "bODy");
                body.Write(packed);
                newGroupsList.Add((checked((int)body.Length), rawChunk.Length));
                chunk.SetLength(0);
                curGroupIndex = newGroupsList.Count;
            }

            for (int i = 0; i < resolvedAppends.Count; i++)
            {
                var app = resolvedAppends[i];
                if (chunk.Length > 0 && chunk.Length + app.Data.Length > appendGroupMaxRawBytes)
                    FlushChunk();
                int entryIdx = count + i;
                int off = entryIdx * 24;
                Put(newTable, off + 0, app.NameRef);
                Put(newTable, off + 4, app.DirRef);
                Put(newTable, off + 8, curGroupIndex);
                Put(newTable, off + 12, checked((int)chunk.Length));
                Put(newTable, off + 16, app.Data.Length);
                Put(newTable, off + 20, app.DataType);
                chunk.Write(app.Data);
            }
            FlushChunk();
        }

        // 3. Build hash section (exact protected_nkpi spec)
        byte[] newHash;
        if (resolvedAppends.Count == 0)
        {
            newHash = source.AsSpan(hashOffset, nameOffset - hashOffset).ToArray();
        }
        else
        {
            var uniqueRefs = new HashSet<int>(newCount);
            for (int i = 0; i < newCount; i++)
            {
                int off = i * 24;
                int nameRef = I32(newTable, off);
                int dirRef = I32(newTable, off + 4);
                if (nameRef >= 0) uniqueRefs.Add(nameRef);
                if (dirRef >= 0) uniqueRefs.Add(dirRef);
            }
            var sorted = uniqueRefs
                .Select(r => (Ref: r, Text: Resolve(r, newAnsi, newWide)))
                .OrderBy(x => x.Text, StringComparer.Ordinal)
                .Select(x => x.Ref)
                .ToArray();

            int hashBytes = checked((1 + newCount * 2 + 1 + sorted.Length) * 4);
            newHash = new byte[hashBytes];
            int cursor = 0;
            Put(newHash, cursor, newCount); cursor += 4;
            for (int i = 0; i < newCount; i++)
            {
                int off = i * 24;
                Put(newHash, cursor, I32(newTable, off)); cursor += 4;
                Put(newHash, cursor, I32(newTable, off + 4)); cursor += 4;
            }
            Put(newHash, cursor, sorted.Length); cursor += 4;
            foreach (int r in sorted)
            {
                Put(newHash, cursor, r); cursor += 4;
            }
            Crypt(newHash, "hash", true);
        }

        // 4. Rebuild names section if Ansi or Wide changed
        byte[] newNames;
        if (newAnsi.Length == OriginalAnsi.Length && newWide.Length == OriginalWide.Length)
        {
            newNames = names;
        }
        else
        {
            using var nameStream = new MemoryStream(names.Length + 65536);
            if (newAnsi.Length == OriginalAnsi.Length)
            {
                nameStream.Write(names.AsSpan(0, wideRecord));
            }
            else
            {
                byte[] encodedAnsi = Deflate(newAnsi, "StRa", 0x269EC9);
                byte[] ansiHeader = new byte[8];
                Put(ansiHeader, 0, unchecked((int)((uint)encodedAnsi.Length ^ 0xAA74472E)));
                Put(ansiHeader, 4, newAnsi.Length ^ encodedAnsi.Length);
                if (namesPrefixMirrorsAnsiHeader)
                    nameStream.Write(ansiHeader);
                else
                    nameStream.Write(names.AsSpan(0, 8));
                nameStream.Write(ansiHeader);
                nameStream.Write(encodedAnsi);
            }

            if (newWide.Length == OriginalWide.Length)
            {
                nameStream.Write(names.AsSpan(wideRecord, tailOffset - wideRecord));
            }
            else
            {
                byte[] encodedWide = Deflate(newWide, "StRw", 0x269EC9);
                byte[] wideHeader = new byte[8];
                Put(wideHeader, 0, unchecked((int)((uint)encodedWide.Length ^ 0x9A82F037)));
                Put(wideHeader, 4, newWide.Length ^ encodedWide.Length);
                nameStream.Write(wideHeader);
                nameStream.Write(encodedWide);
            }

            if (tailOffset < names.Length)
                nameStream.Write(names.AsSpan(tailOffset));
            newNames = nameStream.ToArray();
        }

        // 5. Build groups table & header
        byte[] newGroupTable = new byte[checked(newGroupsList.Count * 8)];
        for (int i = 0; i < newGroupsList.Count; i++)
        {
            Put(newGroupTable, i * 8, newGroupsList[i].End);
            Put(newGroupTable, i * 8 + 4, newGroupsList[i].Size);
        }
        Crypt(newGroupTable, "grpi", true);

        byte[] newHeader = (byte[])header.Clone();
        Put(newHeader, 24, newCount);
        Put(newHeader, 32, checked((int)body.Length));
        Put(newHeader, 36, newGroupsList.Count);
        Put(newHeader, 40, newHash.Length);
        Put(newHeader, 44, newNames.Length);
        Crypt(newHeader, "hEAd", true);

        using var output = new MemoryStream(checked(48 + newTable.Length + newHash.Length + newNames.Length + newGroupTable.Length + (int)body.Length));
        output.Write(newHeader);
        output.Write(newTable);
        output.Write(newHash);
        output.Write(newNames);
        output.Write(newGroupTable);
        body.Position = 0;
        body.CopyTo(output);
        return output.ToArray();
    }

    public sealed class StringPoolBuilder
    {
        private readonly MemoryStream ansiStream;
        private readonly MemoryStream wideStream;
        private readonly Dictionary<string, int> ansiMap = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> wideMap = new(StringComparer.Ordinal);

        public int AddedAnsiStrings { get; private set; }
        public int AddedWideStrings { get; private set; }

        internal StringPoolBuilder(byte[] originalAnsi, byte[] originalWide)
        {
            ansiStream = new MemoryStream(originalAnsi.Length + 1024 * 1024);
            ansiStream.Write(originalAnsi);
            wideStream = new MemoryStream(originalWide.Length + 2 * 1024 * 1024);
            wideStream.Write(originalWide);

            // Index existing strings for zero-bloat deduplication
            for (int at = 0; at < originalAnsi.Length;)
            {
                int end = at;
                while (end < originalAnsi.Length && originalAnsi[end] != 0) end++;
                if (end >= originalAnsi.Length) break;
                var span = originalAnsi.AsSpan(at, end - at);
                string text;
                try { text = StrictUtf8.GetString(span); }
                catch (DecoderFallbackException) { text = FallbackGb18030.GetString(span); }
                ansiMap.TryAdd(text, checked(at * 2));
                at = end + 1;
            }
            for (int at = 0; at < originalWide.Length;)
            {
                int end = at;
                while (end + 2 <= originalWide.Length && (originalWide[end] != 0 || originalWide[end + 1] != 0))
                    end += 2;
                if (end + 2 > originalWide.Length) break;
                string text = Encoding.Unicode.GetString(originalWide, at, end - at);
                wideMap.TryAdd(text, checked(at + 1));
                at = end + 2;
            }
        }

        // 文件路径与纯 ASCII 优先放 Ansi 池（与原包 100% 风格一致），含非 ASCII 文本放 Wide (UTF-16LE) 池
        public int GetOrAddPath(string text)
        {
            if (text.Contains('\0')) throw new ArgumentException("PVF 路径含 NUL 字符");
            if (ansiMap.TryGetValue(text, out int existingAnsi)) return existingAnsi;
            if (wideMap.TryGetValue(text, out int existingWide)) return existingWide;
            if (IsAscii(text))
            {
                int val = checked((int)ansiStream.Length * 2);
                ansiStream.Write(StrictUtf8.GetBytes(text));
                ansiStream.WriteByte(0);
                ansiMap.Add(text, val);
                AddedAnsiStrings++;
                return val;
            }
            return AddWide(text);
        }

        public int GetOrAddScriptString(string text)
        {
            if (text.Contains('\0')) throw new ArgumentException("PVF 字符串含 NUL 字符");
            if (ansiMap.TryGetValue(text, out int existingAnsi)) return existingAnsi;
            if (wideMap.TryGetValue(text, out int existingWide)) return existingWide;
            if (IsAscii(text))
            {
                int val = checked((int)ansiStream.Length * 2);
                ansiStream.Write(StrictUtf8.GetBytes(text));
                ansiStream.WriteByte(0);
                ansiMap.Add(text, val);
                AddedAnsiStrings++;
                return val;
            }
            return AddWide(text);
        }

        private int AddWide(string text)
        {
            int val = checked((int)wideStream.Length + 1);
            wideStream.Write(StrictUtf16.GetBytes(text));
            wideStream.WriteByte(0);
            wideStream.WriteByte(0);
            wideMap.Add(text, val);
            AddedWideStrings++;
            return val;
        }

        private static bool IsAscii(string text)
        {
            foreach (char c in text)
                if (c >= 0x80) return false;
            return true;
        }

        internal byte[] ToAnsiArray() => ansiStream.ToArray();
        internal byte[] ToWideArray() => wideStream.ToArray();

        public bool TryResolveString(int id, out string? value)
        {
            if (id < 0) { value = null; return false; }
            if ((id & 1) == 0)
            {
                int off = id / 2;
                byte[] buf = ansiStream.GetBuffer();
                int len = (int)ansiStream.Length;
                if (off >= len) { value = null; return false; }
                int end = off;
                while (end < len && buf[end] != 0) end++;
                var span = buf.AsSpan(off, end - off);
                try { value = StrictUtf8.GetString(span); }
                catch (DecoderFallbackException) { value = FallbackGb18030.GetString(span); }
                return true;
            }
            else
            {
                int off = id - 1;
                byte[] buf = wideStream.GetBuffer();
                int len = (int)wideStream.Length;
                if (off + 2 > len) { value = null; return false; }
                int end = off;
                while (end + 2 <= len && (buf[end] != 0 || buf[end + 1] != 0)) end += 2;
                value = Encoding.Unicode.GetString(buf, off, end - off);
                return true;
            }
        }
    }
}
