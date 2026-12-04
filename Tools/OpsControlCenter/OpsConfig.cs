using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpsControlCenter;

public sealed class OpsControlOptions
{
    public string ListenUrl { get; set; } = "http://0.0.0.0:28080";
    public string OpsDataDir { get; set; } = "OpsData";
    public string ServerName { get; set; } = "轮回 95融合服";

    // 游戏服务端连接与进程托管配置
    public string DfoServerExecutable { get; set; } = "";
    public string DfoServerWorkDir { get; set; } = "";
    public string PvfPath { get; set; } = "";
    public string GameDataDir { get; set; } = "";
    public string PublicGameIp { get; set; } = "127.0.0.1";
    public int ChannelPort { get; set; } = 23100;
    public int GamePort { get; set; } = 23101;
    public int NativePort { get; set; } = 23149;
    public int ChannelEntryPortBase { get; set; } = 23105;
    public int GmPort { get; set; } = 23102;
    public int GmWebPort { get; set; } = 23103;
    public int MaxGameConnections { get; set; } = 512;
    public int MinClearMs { get; set; } = 3000;
    public string FastClearAction { get; set; } = "Audit";

    // 物品目录与图标缓存路径（指向 95JP 2.2.7 app-runtime 目录）
    public string CatalogDbPath { get; set; } = "";
    public string IconIndexPath { get; set; } = "";
    public string IconsPackPath { get; set; } = "";

    // 客户端热更新补丁分发目录（供 6 路登录器下载更新）
    public string ClientUpdateDir { get; set; } = "";
    public string ClientVersion { get; set; } = "2.2.7-fusion-r1";

    // 备份设置
    public bool AutoBackupEnabled { get; set; } = true;
    public int AutoBackupIntervalMinutes { get; set; } = 60;
    public int AutoBackupKeepCount { get; set; } = 20;

    // 进程托管守护（控制中心启动自动拉起游戏服 + 意外崩溃自动拉起）
    public bool AutoStartDfoServer { get; set; } = true;
    public bool AutoRestartOnCrash { get; set; } = true;

    public string GmWebBaseUrl => $"http://127.0.0.1:{GmWebPort}";
    public string GameDbPath => string.IsNullOrWhiteSpace(GameDataDir) ? "" : Path.Combine(GameDataDir, "game.db");

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static OpsControlOptions Load(string[] args, out string configFilePath)
    {
        configFilePath = Path.Combine(AppContext.BaseDirectory, "ops-control.json");
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] is "--config" or "-c") configFilePath = Path.GetFullPath(args[i + 1]);
        }

        OpsControlOptions opts;
        if (File.Exists(configFilePath))
        {
            opts = JsonSerializer.Deserialize<OpsControlOptions>(File.ReadAllText(configFilePath), Json) ?? new();
        }
        else
        {
            opts = new OpsControlOptions();
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--listen": opts.ListenUrl = args[++i]; break;
                case "--ops-data": opts.OpsDataDir = args[++i]; break;
                case "--server-exe": opts.DfoServerExecutable = args[++i]; break;
                case "--pvf-path": opts.PvfPath = args[++i]; break;
                case "--game-data": opts.GameDataDir = args[++i]; break;
                case "--gm-web-port": if (int.TryParse(args[++i], out int gp)) opts.GmWebPort = gp; break;
                case "--catalog-db": opts.CatalogDbPath = args[++i]; break;
                case "--icon-index": opts.IconIndexPath = args[++i]; break;
                case "--icons-pack": opts.IconsPackPath = args[++i]; break;
                case "--update-dir": opts.ClientUpdateDir = args[++i]; break;
            }
        }
        return opts;
    }

    public void Save(string configFilePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(configFilePath))!);
        File.WriteAllText(configFilePath, JsonSerializer.Serialize(this, Json));
    }
}
