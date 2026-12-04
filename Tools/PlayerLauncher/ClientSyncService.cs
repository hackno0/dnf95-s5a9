using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dnf90.PvfDownload;

namespace PlayerLauncher;

public sealed record UpdateManifestFile(string RelativePath, long Bytes, string Sha256, string DownloadUrl);
public sealed record UpdateManifest(string Version, DateTimeOffset GeneratedUtc, UpdateManifestFile[] Files);

public sealed class ClientSyncService
{
    private readonly HttpClient downloadClient;
    private readonly HttpClient apiClient;

    public ClientSyncService()
    {
        // ParallelFileDownloader 要求 AllowAutoRedirect = false；禁用系统代理避免本地代理拦截直连游戏服
        var dlHandler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        downloadClient = new HttpClient(dlHandler) { Timeout = Timeout.InfiniteTimeSpan };
        var apiHandler = new HttpClientHandler { UseProxy = false };
        apiClient = new HttpClient(apiHandler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    public HttpClient Api => apiClient;

    // 同步写入 client.ini 与 DisplayCompat.ini（并自动切换 native / wide 视觉档案与实时计算 ProfileIdentity SHA256）
    public static string ApplyClientSettings(LauncherConfig cfg, string gameIp, int channelPort)
    {
        string dir = cfg.ClientDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException("请先选择有效的 95JP 客户端目录（包含 ARAD.exe）");

        // 1. 写入 95JP 2.2.7 原生格式 client.ini（含 [server].web_port 与 [ClientModules]）
        var sb = new StringBuilder();
        sb.AppendLine("[server]");
        sb.AppendLine($"address={gameIp}");
        sb.AppendLine($"port={channelPort}");
        sb.AppendLine($"web_port={cfg.DisplayCompatPort}");
        sb.AppendLine("[Debug]");
        sb.AppendLine("PacketLog=0");
        sb.AppendLine("PacketLogUnknown=0");
        sb.AppendLine("StartupLog=0");
        sb.AppendLine("[ClientModules]");
        sb.AppendLine("Version=1");
        sb.AppendLine($"MultiInstance={(cfg.EnableMultiInstance ? 1 : 0)}");
        sb.AppendLine($"DisplayCompat={(cfg.EnableDisplayCompat ? 1 : 0)}");
        sb.AppendLine($"GameNative={(cfg.EnableGameNative ? 1 : 0)}");
        sb.AppendLine($"AutoFire={(cfg.EnableAutoFire ? 1 : 0)}");
        sb.AppendLine("SupportCompanion=1");
        sb.AppendLine("[Game]");
        sb.AppendLine("EpicRoadResources=1");
        sb.AppendLine("[Logs]");
        sb.AppendLine("Console=0");
        sb.AppendLine("File=0");
        File.WriteAllText(Path.Combine(dir, "client.ini"), sb.ToString(), new UTF8Encoding(false));

        // 2. 同步 DisplayProfiles/{native|wide}/* 并计算精确的 ProfileIdentity = SHA256(profile.json)
        string modeName = cfg.TrueWidescreen ? "wide" : "native";
        string profileDir = Path.Combine(dir, "DisplayProfiles", modeName);
        string activeProfileFile = Path.Combine(dir, "DisplayCompat.active-profile.json");
        string profJson = Path.Combine(profileDir, "profile.json");
        bool needsProfileCopy = Directory.Exists(profileDir);
        if (needsProfileCopy && File.Exists(activeProfileFile) && File.Exists(profJson))
        {
            try
            {
                byte[] activeBytes = File.ReadAllBytes(activeProfileFile);
                byte[] targetBytes = File.ReadAllBytes(profJson);
                if (activeBytes.AsSpan().SequenceEqual(targetBytes))
                    needsProfileCopy = false;
            }
            catch { }
        }
        if (needsProfileCopy)
        {
            foreach (string name in new[] { "DisplayCompat.images", "DisplayCompat.mapimages", "DisplayCompat.models",
                "DisplayCompat.visual", "DisplayCompat.visual.json", "DisplayCompat.world.json" })
            {
                string src = Path.Combine(profileDir, name);
                if (File.Exists(src)) File.Copy(src, Path.Combine(dir, name), overwrite: true);
            }
            if (File.Exists(profJson)) File.Copy(profJson, activeProfileFile, overwrite: true);
        }

        // 3. 实时计算 ProfileIdentity = SHA256(DisplayCompat.active-profile.json) 大写十六进制，确保与 95JP.dll 完全一致
        string profileId = "";
        string idSource = File.Exists(activeProfileFile) ? activeProfileFile : profJson;
        if (File.Exists(idSource))
        {
            profileId = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(idSource)));
        }

        string dcIniPath = Path.Combine(dir, "DisplayCompat.ini");
        string worldUrl = $"http://{gameIp}:{cfg.DisplayCompatPort}/client/displaycompat-world";
        string swordModel = cfg.SwordmanModel is "modern" or "new" ? "modern" : "original";
        string fighterModel = cfg.FighterModel is "modern" or "new" ? "modern" : "original";
        var dc = new StringBuilder();
        dc.AppendLine("[DisplayCompat]");
        dc.AppendLine($"Enabled={(cfg.EnableDisplayCompat ? 1 : 0)}");
        dc.AppendLine($"TrueWidescreen={(cfg.TrueWidescreen ? 1 : 0)}");
        dc.AppendLine($"SwordmanModel={swordModel}");
        dc.AppendLine($"FighterModel={fighterModel}");
        dc.AppendLine($"WorldEndpoint={worldUrl}");
        if (!string.IsNullOrEmpty(profileId))
            dc.AppendLine($"ProfileIdentity={profileId}");
        dc.AppendLine();
        dc.AppendLine("[Logs]");
        dc.AppendLine("File=0");
        dc.AppendLine("Console=0");
        File.WriteAllText(dcIniPath, dc.ToString(), new UTF8Encoding(false));

        // 3. 同步 DXVK 开关（默认关闭以使用原生 Direct3D9，避免多显卡/Win11 帧数骤降至 10~12 FPS）
        try
        {
            if (Process.GetProcessesByName("ARAD").Length == 0)
            {
                string d3d9Path = Path.Combine(dir, "d3d9.dll");
                string d3d9BakPath = Path.Combine(dir, "d3d9.dll.dxvk_bak");
                string optD3d9 = Path.Combine(dir, ".95jp-launcher", "resources", "optional", "d3d9.dll");
                string dxvkConfPath = Path.Combine(dir, "dxvk.conf");
                string optDxvkConf = Path.Combine(dir, ".95jp-launcher", "resources", "optional", "dxvk.conf");
                if (cfg.EnableDxvk)
                {
                    if (!File.Exists(d3d9Path))
                    {
                        if (File.Exists(optD3d9))
                            File.Copy(optD3d9, d3d9Path, overwrite: true);
                        else if (File.Exists(d3d9BakPath))
                            File.Move(d3d9BakPath, d3d9Path);
                    }
                    if (File.Exists(optDxvkConf))
                        File.Copy(optDxvkConf, dxvkConfPath, overwrite: true);
                }
                else
                {
                    if (File.Exists(d3d9Path))
                    {
                        if (File.Exists(d3d9BakPath)) File.Delete(d3d9BakPath);
                        File.Move(d3d9Path, d3d9BakPath);
                    }
                    if (File.Exists(dxvkConfPath))
                        File.Delete(dxvkConfPath);
                }
            }
        }
        catch { }

        return profileId;
    }

    // 6 路并发增量更新客户端补丁（自动比对 SHA256，仅下载缺失或变更的文件）
    public async Task<(int UpdatedCount, int SkippedCount)> SyncPatchesAsync(
        LauncherConfig cfg,
        Action<string> statusCallback,
        Action<int, string> progressCallback,
        CancellationToken ct)
    {
        string baseUrl = cfg.ControlCenterUrl.TrimEnd('/');
        statusCallback("正在检查客户端补丁清单…");
        var manifest = await apiClient.GetFromJsonAsync<UpdateManifest>($"{baseUrl}/api/public/update/manifest", LauncherConfig.Json, ct);
        if (manifest is null || manifest.Files.Length == 0)
        {
            statusCallback("当前服务器无需额外补丁更新。");
            progressCallback(100, "已是最新版本");
            return (0, 0);
        }

        string clientRoot = Path.GetFullPath(cfg.ClientDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int updated = 0, skipped = 0;

        for (int i = 0; i < manifest.Files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = manifest.Files[i];
            string targetPath = Path.GetFullPath(Path.Combine(clientRoot, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!targetPath.StartsWith(clientRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新清单包含非法路径: " + entry.RelativePath);

            if (File.Exists(targetPath) && new FileInfo(targetPath).Length == entry.Bytes)
            {
                statusCallback($"校验本地文件 ({i + 1}/{manifest.Files.Length}): {entry.RelativePath}");
                string localSha = await ComputeSha256Async(targetPath, ct);
                if (localSha.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            string tempPath = targetPath + ".dl_" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            string fileUrl = entry.DownloadUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? entry.DownloadUrl
                : baseUrl + entry.DownloadUrl;

            statusCallback($"6路并发下载 ({i + 1}/{manifest.Files.Length}): {entry.RelativePath}");
            try
            {
                await ParallelFileDownloader.DownloadAsync(downloadClient, fileUrl, tempPath, (done, total, mibPerSec) =>
                {
                    int pct = total > 0 ? (int)Math.Clamp(done * 100L / total, 0, 100) : 0;
                    progressCallback(pct, $"{entry.RelativePath} — {done / 1048576.0:F1}/{total / 1048576.0:F1} MB ({mibPerSec:F2} MiB/s)");
                }, ct);

                string dlSha = await ComputeSha256Async(tempPath, ct);
                if (!dlSha.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"文件校验失败（SHA256不匹配）: {entry.RelativePath}");

                File.Move(tempPath, targetPath, overwrite: true);
                updated++;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        progressCallback(100, $"更新完成（更新 {updated} 项，已最新 {skipped} 项）");
        statusCallback($"客户端补丁检查完成：更新 {updated} 项，跳过 {skipped} 项。");
        return (updated, skipped);
    }

    // 直接启动 ARAD.exe（严格遵循 95JP 2.2.7 16 段 '?' CLI 格式、95JP.dll 会话环境变量及游戏内嵌水果机会话令牌）
    public static Process LaunchArad(LauncherConfig cfg, string gameIp, int channelPort, string account, string md5Credential, string profileIdentity, string? playerToken = null)
    {
        string aradPath = Path.Combine(cfg.ClientDirectory, "ARAD.exe");
        if (!File.Exists(aradPath))
            throw new FileNotFoundException("客户端目录下未找到 ARAD.exe", aradPath);
        if (string.IsNullOrWhiteSpace(account) || md5Credential.Length != 32)
            throw new ArgumentException("账号或 32 位 MD5 凭据无效");

        // 严格对齐 95JP.dll + ARAD.exe 实证格式：
        // 0-based [1]=serverIp, [2]=channelPort, [3]=account, [4]=32位小写MD5, [5]=serverIndex=1, [7]=siteType=0
        string nativeArg = $"0?{gameIp}?{channelPort}?{account}?{md5Credential}?1?0?0?0?0?0?0?0?0?0?0";
        var psi = new ProcessStartInfo(aradPath)
        {
            WorkingDirectory = cfg.ClientDirectory,
            Arguments = nativeArg,
            UseShellExecute = false
        };
        psi.Environment["S5A9_LAUNCHER_SESSION"] = Guid.NewGuid().ToString("N");
        psi.Environment["S5A9_CLIENT_WEB_PORT"] = cfg.DisplayCompatPort.ToString();
        psi.Environment["S5A9_DISPLAY_MODE"] = cfg.TrueWidescreen ? "wide" : "native";
        if (!string.IsNullOrEmpty(profileIdentity))
            psi.Environment["S5A9_DISPLAY_PROFILE_IDENTITY"] = profileIdentity;
        psi.Environment["S5A9_DISPLAY_WORLD_ENDPOINT"] = $"http://{gameIp}:{cfg.DisplayCompatPort}/client/displaycompat-world";
        psi.Environment["S5A9_DXVK_ENABLED"] = cfg.EnableDxvk ? "1" : "0";
        // 供游戏进程内 version.dll 原生《幸运水果机》自动同步账号与在线点券（零外部窗口）
        psi.Environment["S5A9_OPS_URL"] = cfg.ControlCenterUrl.TrimEnd('/');
        psi.Environment["S5A9_PLAYER_ACCOUNT"] = account;
        if (!string.IsNullOrWhiteSpace(playerToken))
            psi.Environment["S5A9_PLAYER_TOKEN"] = playerToken;
        return Process.Start(psi) ?? throw new IOException("启动 ARAD.exe 失败");
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
