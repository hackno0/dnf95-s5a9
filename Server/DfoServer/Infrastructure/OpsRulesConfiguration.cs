using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DfoServer.Game.Settings;

namespace DfoServer.Infrastructure;

// Data/ops-rules.json 持久化与热加载管理器（与 DungeonDropConfiguration 同构）。
internal sealed class OpsRulesConfiguration(string dataDirectory)
{
    readonly object gate = new();
    long revision;
    public OpsRulesSettings Settings { get; } = new();

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public void Reload()
    {
        lock (gate) ReloadCore();
    }

    void ReloadCore()
    {
        string path = Path.Combine(dataDirectory, "ops-rules.json");
        FileStream stream;
        try { stream = File.OpenRead(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            Settings.Replace(OpsRulesDocument.UpstreamDefault);
            revision++;
            return;
        }
        using var input = stream;
        if (stream.Length > 128 * 1024) throw new InvalidDataException("运营规则配置不能超过 128 KiB");
        var document = JsonSerializer.Deserialize<OpsRulesDocument>(stream, Json)
            ?? throw new InvalidDataException("运营规则配置不能为空");
        Settings.Replace(document);
        revision++;
    }

    public object Read()
    {
        lock (gate)
        {
            var current = Settings.Current;
            return new
            {
                revision,
                configuration = JsonSerializer.SerializeToElement(current, Json),
                preset90Samsara = JsonSerializer.SerializeToElement(OpsRulesDocument.Preset90Samsara, Json)
            };
        }
    }

    public object Save(long expectedRevision, JsonElement configuration)
    {
        lock (gate)
        {
            if (revision != expectedRevision)
                throw new InvalidDataException("运营规则已被其他操作修改，请重新读取后保存");
            var document = configuration.Deserialize<OpsRulesDocument>(Json)
                ?? throw new InvalidDataException("运营规则不能为空");
            document.Validate();
            RuntimeConfigurationFile.Write(dataDirectory, "ops-rules.json", JsonSerializer.Serialize(document, Json));
            Settings.Replace(document);
            revision++;
            return Read();
        }
    }

    public string? Answer(string line)
    {
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words[0] != "ops-rules") return null;
        try
        {
            if (words.Length == 2 && words[1] == "reload") { Reload(); return "OK " + JsonSerializer.Serialize(Settings.Current, Json); }
            if (words.Length == 2 && words[1] == "status") return "OK " + JsonSerializer.Serialize(Settings.Current, Json);
            return "ERR usage: ops-rules status|reload";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return "ERR " + error.Message;
        }
    }
}

// 轻量级深渊史诗掉落事件流水（Logs/abyss-events.jsonl），供控制中心实时统计深渊排行榜。
internal sealed record AbyssDropEvent(
    long Sequence,
    DateTimeOffset Utc,
    string WeekKey,
    string Account,
    ushort CharacterId,
    string CharacterName,
    uint DungeonId,
    int ItemId,
    string ItemName,
    bool IsHell,
    int CeraRewarded);

internal sealed class AbyssEventSink
{
    readonly object gate = new();
    readonly string filePath;
    readonly Queue<AbyssDropEvent> recent = new();
    long sequence;
    const int MemoryCap = 2000;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public AbyssEventSink(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        filePath = Path.Combine(dataDirectory, "abyss-events.jsonl");
        if (File.Exists(filePath))
        {
            try
            {
                foreach (string line in File.ReadLines(filePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var item = JsonSerializer.Deserialize<AbyssDropEvent>(line, Json);
                    if (item is null) continue;
                    sequence = Math.Max(sequence, item.Sequence);
                    recent.Enqueue(item);
                    while (recent.Count > MemoryCap) recent.Dequeue();
                }
            }
            catch (Exception) { /* 历史坏行不阻断启动 */ }
        }
    }

    public static string CurrentWeekKey(DateTimeOffset utc)
    {
        var bj = utc.ToOffset(TimeSpan.FromHours(8));
        var cal = System.Globalization.ISOWeek.GetYear(bj.DateTime);
        int week = System.Globalization.ISOWeek.GetWeekOfYear(bj.DateTime);
        return $"{cal}-W{week:00}";
    }

    public AbyssDropEvent Record(string account, ushort characterId, string characterName, uint dungeonId,
        int itemId, string itemName, bool isHell, int ceraRewarded, DateTimeOffset utc)
    {
        lock (gate)
        {
            var ev = new AbyssDropEvent(++sequence, utc, CurrentWeekKey(utc), account, characterId, characterName,
                dungeonId, itemId, itemName, isHell, ceraRewarded);
            recent.Enqueue(ev);
            while (recent.Count > MemoryCap) recent.Dequeue();
            try
            {
                File.AppendAllText(filePath, JsonSerializer.Serialize(ev, Json) + "\n", Encoding.UTF8);
            }
            catch (IOException) { }
            return ev;
        }
    }

    public AbyssDropEvent[] ReadSince(long afterSequence, int limit = 200)
    {
        lock (gate)
        {
            return recent.Where(e => e.Sequence > afterSequence).Take(Math.Clamp(limit, 1, 1000)).ToArray();
        }
    }
}
