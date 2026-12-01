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
        // ParallelFileDownloader 要求 AllowAutoRedirect = false
        var dlHandler = new HttpClientHandler { AllowAutoRedirect = false };
        downloadClient = new HttpClient(dlHandler) { Timeout = Timeout.InfiniteTimeSpan };
        apiClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public HttpClient Api => apiClient;

    // 同步写入 client.ini 与 DisplayCompat.ini（并在 DisplayProfiles 存在时自动切换 native / wide 视觉档案）
    public static void ApplyClientSettings(LauncherConfig cfg, string gameIp, int channelPort)
    {
        string dir = cfg.ClientDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException("请先选择有效的 95JP 客户端目录（包含 ARAD.exe）");

        // 1. 写入 client.ini
        var sb = new StringBuilder();
        sb.AppendLine("[server]");
        sb.AppendLine($"address={gameIp}");
        sb.AppendLine($"port={channelPort}");
        sb.AppendLine("[Debug]");
        sb.AppendLine("PacketLog=0");
        sb.AppendLine("PacketLogUnknown=0");
        sb.AppendLine("StartupLog=0");
        sb.AppendLine("[StartupPlugins]");
        int spIdx = 0;
        if (cfg.EnableMultiInstance) sb.AppendLine($"Plugin{spIdx++}=MultiInstance.dll");
        if (cfg.EnableDisplayCompat) sb.AppendLine($"Plugin{spIdx++}=DisplayCompat.dll");
        sb.AppendLine("[Plugins]");
        int pIdx = 0;
        if (cfg.EnableGameNative) sb.AppendLine($"Plugin{pIdx++}=GameNative.dll");
        if (cfg.EnableAutoFire) sb.AppendLine($"Plugin{pIdx++}=AutoFire.dll");
        sb.AppendLine("[Game]");
        sb.AppendLine("EpicRoadResources=1");
        sb.AppendLine("[Logs]");
        sb.AppendLine("Console=0");
        sb.AppendLine("File=0");
        File.WriteAllText(Path.Combine(dir, "client.ini"), sb.ToString(), new UTF8Encoding(false));

        // 2. 如需切换原生 / 真宽屏档案，同步 DisplayProfiles/{native|wide}/*
        string modeName = cfg.TrueWidescreen ? "wide" : "native";
        string profileDir = Path.Combine(dir, "DisplayProfiles", modeName);
        string activeProfileFile = Path.Combine(dir, "DisplayCompat.active-profile.json");
        bool needsProfileCopy = Directory.Exists(profileDir);
        if (needsProfileCopy && File.Exists(activeProfileFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(activeProfileFile));
                if (doc.RootElement.TryGetProperty("mode", out var m) &&
                    string.Equals(m.GetString(), modeName, StringComparison.OrdinalIgnoreCase))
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
            string profJson = Path.Combine(profileDir, "profile.json");
            if (File.Exists(profJson)) File.Copy(profJson, activeProfileFile, overwrite: true);
        }

        // 3. 写入 DisplayCompat.ini（保留原有 ProfileIdentity）
        string profileId = "1051C3C73083F968D719ABA1D90E99DEEC2706AD0EF9224A69BE3557384B1B7A";
        string dcIniPath = Path.Combine(dir, "DisplayCompat.ini");
        if (File.Exists(dcIniPath))
        {
            foreach (string line in File.ReadAllLines(dcIniPath))
            {
                if (line.StartsWith("ProfileIdentity=", StringComparison.OrdinalIgnoreCase))
                {
                    profileId = line["ProfileIdentity=".Length..].Trim();
                    break;
                }
            }
        }
        string worldUrl = $"http://{gameIp}:{cfg.DisplayCompatPort}/client/displaycompat-world";
        var dc = new StringBuilder();
        dc.AppendLine("[DisplayCompat]");
        dc.AppendLine($"Enabled={(cfg.EnableDisplayCompat ? 1 : 0)}");
        dc.AppendLine($"TrueWidescreen={(cfg.TrueWidescreen ? 1 : 0)}");
        dc.AppendLine($"SwordmanModel={(cfg.SwordmanModel == "new" ? "new" : "original")}");
        dc.AppendLine($"FighterModel={(cfg.FighterModel == "new" ? "new" : "original")}");
        dc.AppendLine($"WorldEndpoint={worldUrl}");
        dc.AppendLine($"ProfileIdentity={profileId}");
        dc.AppendLine();
        dc.AppendLine("[Logs]");
        dc.AppendLine("File=0");
        dc.AppendLine("Console=0");
        File.WriteAllText(dcIniPath, dc.ToString(), new UTF8Encoding(false));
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

    // 直接启动 ARAD.exe（原生 PE 导入 95JP.dll，按已反汇编证实的 16 段 '?' 命令行格式传递账号与 MD5 凭据）
    public static Process LaunchArad(LauncherConfig cfg, string account, string md5Credential)
    {
        string aradPath = Path.Combine(cfg.ClientDirectory, "ARAD.exe");
        if (!File.Exists(aradPath))
            throw new FileNotFoundException("客户端目录下未找到 ARAD.exe", aradPath);
        if (string.IsNullOrWhiteSpace(account) || md5Credential.Length != 32)
            throw new ArgumentException("账号或 32 位 MD5 凭据无效");

        // 严格对齐 ARAD.exe 0x01FC3AE0 / 0x01FC3480 实证偏移：
        // 0-based [3]=account(+28h), [4]=md5(+48h), [5]=serverIndex=1(+88h), [7]=siteType=0(+8Ch)
        string nativeArg = $"0?0?0?{account}?{md5Credential}?1?0?0?0?0?0?0?0?0?0?0";
        var psi = new ProcessStartInfo(aradPath)
        {
            WorkingDirectory = cfg.ClientDirectory,
            Arguments = nativeArg,
            UseShellExecute = false
        };
        return Process.Start(psi) ?? throw new IOException("启动 ARAD.exe 失败");
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
