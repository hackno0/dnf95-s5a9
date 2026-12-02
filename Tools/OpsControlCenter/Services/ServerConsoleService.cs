using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpsControlCenter.Services;

public sealed record PvfReleaseDraft(
    string SourcePvfPath,
    string OutputPvfPath,
    string OutputZipPath,
    string PvfSha256,
    long PvfBytes,
    string Version,
    string UpdateDirectUrl,
    string FullClientUrl,
    bool Enabled,
    bool Encrypted,
    long UpdatedAt);

public sealed record LauncherCheckState(
    string Status,          // idle | checking | passed | failed
    string CheckingUrl,
    long DownloadedBytes,
    long TotalBytes,
    string? Sha256,
    string? Error,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

public sealed record LauncherReleaseState(
    string LauncherName,
    string DirectZipUrl,
    string? ActiveVerifiedUrl,
    string? ActiveSha256,
    long ActiveBytes,
    long? ActivePublishedAt,
    string? LastGeneratedZipName,
    long LastGeneratedBytes,
    bool BaseExeAvailable);

public sealed record BackupPolicyDraft(
    int DraftRevision,
    bool Enabled,
    int IntervalHours,
    int KeepCount);

// DNF95 管理中心（Server Console）核心服务：PVF 替换与发布、登录器打包与直链验真、备份策略版本管理、服务端更新与日志诊断。
public sealed class ServerConsoleService
{
    private readonly OpsControlOptions options;
    private readonly OpsDatabase db;
    private readonly ServerProcessManager procMgr;
    private readonly UpdateManifestService manifestSvc;
    private readonly SqliteBackupService backupSvc;
    private readonly SystemTelemetryService telemetry;
    private readonly HttpClient verifyHttp;
    private readonly object checkGate = new();
    private LauncherCheckState launcherCheck = new("idle", "", 0, 0, null, null, null, null);

    public string DiagnosticsDir => Path.Combine(options.OpsDataDir, "diagnostics");
    public string PackagesDir => Path.Combine(string.IsNullOrWhiteSpace(options.ClientUpdateDir) ? options.OpsDataDir : options.ClientUpdateDir, "packages");
    public string LauncherBaseDir => Path.Combine(string.IsNullOrWhiteSpace(options.ClientUpdateDir) ? options.OpsDataDir : options.ClientUpdateDir, "launcher_base");
    public string LauncherOutDir => Path.Combine(string.IsNullOrWhiteSpace(options.ClientUpdateDir) ? options.OpsDataDir : options.ClientUpdateDir, "launcher_out");

    public ServerConsoleService(
        OpsControlOptions options,
        OpsDatabase db,
        ServerProcessManager procMgr,
        UpdateManifestService manifestSvc,
        SqliteBackupService backupSvc,
        SystemTelemetryService telemetry)
    {
        this.options = options;
        this.db = db;
        this.procMgr = procMgr;
        this.manifestSvc = manifestSvc;
        this.backupSvc = backupSvc;
        this.telemetry = telemetry;
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        verifyHttp = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        Directory.CreateDirectory(DiagnosticsDir);
        Directory.CreateDirectory(PackagesDir);
        Directory.CreateDirectory(LauncherBaseDir);
        Directory.CreateDirectory(LauncherOutDir);
    }

    // =========================================================================
    // 1. Port & Health Helpers
    // =========================================================================
    public static async Task<bool> IsLocalPortOpenAsync(int port)
    {
        if (port <= 0) return false;
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await tcp.ConnectAsync("127.0.0.1", port, cts.Token);
            return true;
        }
        catch { return false; }
    }

    // =========================================================================
    // 2. Master PVF Status & Backup-Replace Upload
    // =========================================================================
    public object GetMasterPvfStatus()
    {
        string pvf = options.PvfPath ?? "";
        bool exists = !string.IsNullOrWhiteSpace(pvf) && File.Exists(pvf);
        long bytes = 0;
        string sha256 = "";
        DateTimeOffset? mtime = null;
        if (exists)
        {
            var fi = new FileInfo(pvf);
            bytes = fi.Length;
            mtime = fi.LastWriteTimeUtc;
            // Fast reuse from manifest if Script.pvf matches size
            var entry = manifestSvc.Current.Files.FirstOrDefault(f => f.RelativePath.Equals("Script.pvf", StringComparison.OrdinalIgnoreCase));
            if (entry is not null && entry.Bytes == bytes)
                sha256 = entry.Sha256;
            else
                sha256 = ComputeSha256Sync(pvf);
        }
        return new { exists, path = pvf, bytes, sha256, modifiedAt = mtime };
    }

    public async Task<(bool Ok, string Message, object? Status)> ReplaceMasterPvfAsync(Stream upload, string operatorName, CancellationToken ct)
    {
        string target = options.PvfPath;
        if (string.IsNullOrWhiteSpace(target))
            return (false, "未配置服务端 pvfPath", null);

        string dir = Path.GetDirectoryName(Path.GetFullPath(target))!;
        Directory.CreateDirectory(dir);
        string tmp = target + ".upload_" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await using (var fs = File.Create(tmp))
                await upload.CopyToAsync(fs, ct);

            long len = new FileInfo(tmp).Length;
            if (len < 1024 * 64)
                throw new InvalidOperationException("上传文件过小，不是有效的 Script.pvf");

            // Validate PVF GUID header (32-bit guidLen == 36)
            using (var br = new BinaryReader(File.OpenRead(tmp)))
            {
                int guidLen = br.ReadInt32();
                if (guidLen is < 16 or > 128)
                    throw new InvalidOperationException($"PVF 文件头校验失败（guidLen={guidLen}），请确认上传的是有效 Script.pvf");
            }

            string? backupName = null;
            if (File.Exists(target))
            {
                backupName = $"Script.pvf.bak_{DateTimeOffset.Now:yyyyMMdd_HHmmss}";
                File.Copy(target, Path.Combine(dir, backupName), overwrite: true);
            }

            File.Move(tmp, target, overwrite: true);

            // Sync into ClientUpdateDir/Script.pvf and refresh manifest
            if (!string.IsNullOrWhiteSpace(options.ClientUpdateDir) && Directory.Exists(options.ClientUpdateDir))
            {
                string updPvf = Path.Combine(options.ClientUpdateDir, "Script.pvf");
                if (!string.Equals(Path.GetFullPath(updPvf), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    File.Copy(target, updPvf, overwrite: true);
                manifestSvc.Refresh();
            }

            string sha = ComputeSha256Sync(target);
            db.AppendAudit(operatorName, "pvf-replace", target, $"bytes={len}, backup={backupName ?? "-"}, sha256={sha[..12]}", true);
            db.RecordUpdateTask($"pvf-{DateTimeOffset.Now:yyyyMMdd-HHmm}", "pvf", true,
                $"已备份原 PVF（{backupName ?? "无"}）并替换为新 Script.pvf（{len / 1048576.0:F1} MiB），重启服务端后生效");

            return (true, $"PVF 替换成功（{len / 1048576.0:F1} MiB，旧版已备份为 {backupName ?? "无"}）。请点击「安全停服」与「一键启动」生效。", GetMasterPvfStatus());
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            db.AppendAudit(operatorName, "pvf-replace", target, ex.Message, false);
            return (false, "PVF 替换失败：" + ex.Message, null);
        }
    }

    // =========================================================================
    // 3. PVF Packaging, Draft & Release
    // =========================================================================
    public (PvfReleaseDraft Draft, PvfReleaseDraft? Active) GetPvfReleaseState()
    {
        string defaultSrc = options.PvfPath ?? "";
        string defaultOutPvf = Path.Combine(PackagesDir, "Script.pvf");
        string defaultOutZip = Path.Combine(PackagesDir, "Script.pvf.zip");

        PvfReleaseDraft? draft = DeserializeKv<PvfReleaseDraft>("pvf_release_draft");
        PvfReleaseDraft? active = DeserializeKv<PvfReleaseDraft>("pvf_release_active");

        if (draft is null)
        {
            string sha = File.Exists(defaultSrc) ? (manifestSvc.Current.Files.FirstOrDefault(f => f.RelativePath == "Script.pvf")?.Sha256 ?? "") : "";
            long bytes = File.Exists(defaultSrc) ? new FileInfo(defaultSrc).Length : 0;
            draft = new PvfReleaseDraft(
                defaultSrc, defaultOutPvf, defaultOutZip, sha, bytes,
                $"95-{DateTimeOffset.Now:yyyyMMdd}-1", "", "", true, false, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        return (draft, active);
    }

    public async Task<(bool Ok, string Message, PvfReleaseDraft? Draft)> BuildPvfPackageAsync(
        string? sourcePath, string? outputPvfPath, string? secretKey, string operatorName, CancellationToken ct)
    {
        string src = string.IsNullOrWhiteSpace(sourcePath) ? options.PvfPath : sourcePath.Trim();
        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            return (false, "源 PVF 文件不存在：" + src, null);

        string outPvf = string.IsNullOrWhiteSpace(outputPvfPath)
            ? Path.Combine(PackagesDir, "Script.pvf")
            : outputPvfPath.Trim();
        string outDir = Path.GetDirectoryName(Path.GetFullPath(outPvf))!;
        Directory.CreateDirectory(outDir);
        string outZip = outPvf + ".zip";

        try
        {
            bool encrypted = !string.IsNullOrWhiteSpace(secretKey);
            if (!encrypted)
            {
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(outPvf), StringComparison.OrdinalIgnoreCase))
                    await CopyFileAsync(src, outPvf, ct);
            }
            else
            {
                // Optional XOR transform for custom protected archive distribution (source PVF remains untouched)
                byte[] keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(secretKey!));
                await TransformXorFileAsync(src, outPvf, keyBytes, ct);
            }

            string tmpZip = outZip + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
                {
                    zip.CreateEntryFromFile(outPvf, "Script.pvf", CompressionLevel.Fastest);
                }
                File.Move(tmpZip, outZip, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }

            string sha = ComputeSha256Sync(outPvf);
            long len = new FileInfo(outPvf).Length;
            var (curDraft, _) = GetPvfReleaseState();
            string ver = string.IsNullOrWhiteSpace(curDraft.Version) ? $"95-{DateTimeOffset.Now:yyyyMMdd}-1" : curDraft.Version;
            var nextDraft = curDraft with
            {
                SourcePvfPath = src,
                OutputPvfPath = outPvf,
                OutputZipPath = outZip,
                PvfSha256 = sha,
                PvfBytes = len,
                Version = ver,
                Encrypted = encrypted,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            SerializeKv("pvf_release_draft", nextDraft);
            db.AppendAudit(operatorName, "pvf-pack", outZip, $"sha256={sha[..12]}, encrypted={encrypted}", true);
            return (true, $"已生成玩家 PVF 与更新 ZIP（{len / 1048576.0:F1} MiB，SHA256={sha[..12]}…），请核对发布草稿后点击「确认发布」。", nextDraft);
        }
        catch (Exception ex)
        {
            db.AppendAudit(operatorName, "pvf-pack", src, ex.Message, false);
            return (false, "打包 PVF 失败：" + ex.Message, null);
        }
    }

    public PvfReleaseDraft SavePvfDraft(string version, string updateDirectUrl, string fullClientUrl, bool enabled)
    {
        var (cur, _) = GetPvfReleaseState();
        var next = cur with
        {
            Version = string.IsNullOrWhiteSpace(version) ? $"95-{DateTimeOffset.Now:yyyyMMdd}-1" : version.Trim(),
            UpdateDirectUrl = (updateDirectUrl ?? "").Trim(),
            FullClientUrl = (fullClientUrl ?? "").Trim(),
            Enabled = enabled,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
        SerializeKv("pvf_release_draft", next);
        return next;
    }

    public (bool Ok, string Message, PvfReleaseDraft Active) PublishPvfRelease(
        string version, string updateDirectUrl, string fullClientUrl, bool enabled, string operatorName, string configPath)
    {
        var draft = SavePvfDraft(version, updateDirectUrl, fullClientUrl, enabled);
        // Sync Script.pvf into built-in 6-route update dir when unencrypted package exists
        if (!draft.Encrypted && File.Exists(draft.OutputPvfPath) &&
            !string.IsNullOrWhiteSpace(options.ClientUpdateDir) && Directory.Exists(options.ClientUpdateDir))
        {
            string liveUpd = Path.Combine(options.ClientUpdateDir, "Script.pvf");
            if (!string.Equals(Path.GetFullPath(draft.OutputPvfPath), Path.GetFullPath(liveUpd), StringComparison.OrdinalIgnoreCase))
                File.Copy(draft.OutputPvfPath, liveUpd, overwrite: true);
        }
        options.ClientVersion = draft.Version;
        try { options.Save(configPath); } catch { }
        manifestSvc.Refresh();

        var active = draft with { UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        SerializeKv("pvf_release_active", active);
        db.AppendAudit(operatorName, "pvf-publish", active.Version, $"enabled={active.Enabled}, url={(string.IsNullOrEmpty(active.UpdateDirectUrl) ? "built-in-6route" : active.UpdateDirectUrl)}", true);
        db.RecordUpdateTask(active.Version, "pvf-release", true,
            $"已发布玩家 PVF 版本 {active.Version}（{(string.IsNullOrEmpty(active.UpdateDirectUrl) ? "内置6路直连分发" : "外部直链分发")}）");
        return (true, $"PVF 版本 {active.Version} 已正式发布生效！", active);
    }

    public string? ResolveGeneratedPvfZip()
    {
        var (draft, _) = GetPvfReleaseState();
        if (!string.IsNullOrWhiteSpace(draft.OutputZipPath) && File.Exists(draft.OutputZipPath))
            return draft.OutputZipPath;
        string fallback = Path.Combine(PackagesDir, "Script.pvf.zip");
        return File.Exists(fallback) ? fallback : null;
    }

    // =========================================================================
    // 4. Launcher Packaging, Direct-Link Verifier & Release
    // =========================================================================
    public LauncherReleaseState GetLauncherReleaseState()
    {
        var saved = DeserializeKv<LauncherReleaseState>("launcher_release_state");
        bool hasBase = File.Exists(Path.Combine(LauncherBaseDir, "DNF95Launcher.exe"));
        if (saved is null)
            return new LauncherReleaseState("95轮回登录器", "", null, null, 0, null, null, 0, hasBase);
        return saved with { BaseExeAvailable = hasBase };
    }

    public LauncherCheckState GetLauncherCheckState()
    {
        lock (checkGate) return launcherCheck;
    }

    public LauncherReleaseState SaveLauncherSettings(string launcherName, string directZipUrl, string operatorName)
    {
        string cleanName = string.IsNullOrWhiteSpace(launcherName) ? "95轮回登录器" : launcherName.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars()) cleanName = cleanName.Replace(bad, '_');
        if (cleanName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleanName = cleanName[..^4];

        var cur = GetLauncherReleaseState();
        var next = cur with { LauncherName = cleanName, DirectZipUrl = (directZipUrl ?? "").Trim() };
        SerializeKv("launcher_release_state", next);
        db.AppendAudit(operatorName, "launcher-settings", cleanName, $"url={next.DirectZipUrl}", true);
        return next;
    }

    public (bool Ok, string Message, string? ZipFileName, long Bytes) GenerateLauncherPackage(string launcherName, string operatorName)
    {
        var st = SaveLauncherSettings(launcherName, GetLauncherReleaseState().DirectZipUrl, operatorName);
        string baseExe = Path.Combine(LauncherBaseDir, "DNF95Launcher.exe");
        if (!File.Exists(baseExe))
            return (false, "服务端尚未放置登录器基础模板（launcher_base/DNF95Launcher.exe），请先上传登录器基础包。", null, 0);

        Directory.CreateDirectory(LauncherOutDir);
        string exeFileName = st.LauncherName + ".exe";
        string zipName = $"{st.LauncherName}_{DateTimeOffset.Now:yyyyMMdd_HHmmss}.zip";
        string zipPath = Path.Combine(LauncherOutDir, zipName);
        try
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(baseExe, exeFileName, CompressionLevel.NoCompression); // exe already compressed
                var cfgEntry = zip.CreateEntry("launcher.json");
                using (var sw = new StreamWriter(cfgEntry.Open(), new UTF8Encoding(false)))
                {
                    sw.Write(JsonSerializer.Serialize(new
                    {
                        controlCenterUrl = $"http://{options.PublicGameIp}:28080",
                        rememberAccount = true,
                        popOnGameExit = true
                    }, OpsControlOptions.Json));
                }
                var readmeEntry = zip.CreateEntry("使用说明.txt");
                using (var sw = new StreamWriter(readmeEntry.Open(), new UTF8Encoding(false)))
                {
                    sw.WriteLine($"{options.ServerName} — 玩家登录器使用说明");
                    sw.WriteLine($"1. 将 {exeFileName} 放入 95JP 2.2.7 客户端根目录（与 ARAD.exe 同目录）双击启动。");
                    sw.WriteLine($"2. 已预置服务器线路：http://{options.PublicGameIp}:28080，支持 6 路并发热更新与龙袍 1~4 期 Alt+1/2/3 零注入热键。");
                }
            }
            long size = new FileInfo(zipPath).Length;
            var updated = st with { LastGeneratedZipName = zipName, LastGeneratedBytes = size };
            SerializeKv("launcher_release_state", updated);
            db.AppendAudit(operatorName, "launcher-generate", zipName, $"bytes={size}", true);
            return (true, $"已生成配套玩家登录器包：{zipName}（{size / 1048576.0:F2} MiB）", zipName, size);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            return (false, "生成登录器包失败：" + ex.Message, null, 0);
        }
    }

    public string? ResolveGeneratedLauncherZip(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(".."))
            return null;
        string p = Path.Combine(LauncherOutDir, fileName);
        return File.Exists(p) ? p : null;
    }

    public (bool Ok, string Message) StartVerifyLauncherDirectUrl(string url, string operatorName)
    {
        string targetUrl = (url ?? "").Trim();
        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (false, "请输入有效的 http:// 或 https:// 登录器 ZIP 下载直链");

        lock (checkGate)
        {
            if (launcherCheck.Status == "checking")
                return (false, "当前已有直链验证任务正在执行，请稍候");
            launcherCheck = new("checking", targetUrl, 0, 0, null, null, DateTimeOffset.UtcNow, null);
        }

        _ = Task.Run(async () => await VerifyLauncherDirectUrlAsync(targetUrl, operatorName));
        return (true, "已开始后台下载并校验登录器 ZIP 直链…");
    }

    private async Task VerifyLauncherDirectUrlAsync(string targetUrl, string operatorName)
    {
        string tmp = Path.Combine(LauncherOutDir, ".verify_" + Guid.NewGuid().ToString("N")[..8] + ".zip.tmp");
        try
        {
            using var resp = await verifyHttp.GetAsync(targetUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            long downloaded = 0;

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var net = await resp.Content.ReadAsStreamAsync())
            await using (var fs = File.Create(tmp))
            {
                byte[] buf = new byte[64 * 1024];
                int read;
                while ((read = await net.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read));
                    sha.AppendData(buf, 0, read);
                    downloaded += read;
                    lock (checkGate)
                        launcherCheck = launcherCheck with { DownloadedBytes = downloaded, TotalBytes = total };
                }
            }

            // Validate it is a real ZIP archive containing an .exe
            using (var zip = ZipFile.OpenRead(tmp))
            {
                if (!zip.Entries.Any(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("下载的压缩包中未包含 .exe 登录器程序");
            }

            string hashHex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            var cur = GetLauncherReleaseState();
            var next = cur with
            {
                DirectZipUrl = targetUrl,
                ActiveVerifiedUrl = targetUrl,
                ActiveSha256 = hashHex,
                ActiveBytes = downloaded,
                ActivePublishedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            SerializeKv("launcher_release_state", next);

            lock (checkGate)
                launcherCheck = new("passed", targetUrl, downloaded, downloaded, hashHex, null, launcherCheck.StartedAt, DateTimeOffset.UtcNow);

            db.AppendAudit(operatorName, "launcher-verify-publish", targetUrl, $"bytes={downloaded}, sha256={hashHex[..12]}", true);
            db.RecordUpdateTask("launcher-v50", "launcher", true, $"登录器直链校验通过并发布（{downloaded / 1048576.0:F2} MiB，SHA256={hashHex[..12]}…）");
        }
        catch (Exception ex)
        {
            lock (checkGate)
                launcherCheck = new("failed", targetUrl, launcherCheck.DownloadedBytes, launcherCheck.TotalBytes, null, ex.Message, launcherCheck.StartedAt, DateTimeOffset.UtcNow);
            db.AppendAudit(operatorName, "launcher-verify-publish", targetUrl, ex.Message, false);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // =========================================================================
    // 5. Backup Policy Draft / Publish / Rollback
    // =========================================================================
    public object GetBackupPolicyState()
    {
        int effHours = Math.Max(1, options.AutoBackupIntervalMinutes / 60);
        var draft = DeserializeKv<BackupPolicyDraft>("backup_policy_draft")
            ?? new BackupPolicyDraft(1, options.AutoBackupEnabled, effHours, options.AutoBackupKeepCount);
        var versions = db.ListBackupPolicyVersions(30);
        return new
        {
            draft,
            effective = new
            {
                enabled = options.AutoBackupEnabled,
                intervalHours = effHours,
                keepCount = options.AutoBackupKeepCount,
                nextRunUtc = backupSvc.NextAutoBackupUtc,
                backupDir = Path.GetFullPath(backupSvc.BackupDir)
            },
            versions,
            restoreState = backupSvc.CurrentRestoreState,
            backups = backupSvc.ListBackups()
        };
    }

    public BackupPolicyDraft SaveBackupPolicyDraft(bool enabled, int intervalHours, int keepCount)
    {
        var cur = DeserializeKv<BackupPolicyDraft>("backup_policy_draft");
        var next = new BackupPolicyDraft(
            (cur?.DraftRevision ?? 0) + 1,
            enabled,
            Math.Clamp(intervalHours, 1, 168),
            Math.Clamp(keepCount, 1, 200));
        SerializeKv("backup_policy_draft", next);
        return next;
    }

    public BackupPolicyDraft RebuildBackupDraftFromEffective()
    {
        int effHours = Math.Max(1, options.AutoBackupIntervalMinutes / 60);
        return SaveBackupPolicyDraft(options.AutoBackupEnabled, effHours, options.AutoBackupKeepCount);
    }

    public (bool Ok, string Message, BackupPolicyVersionRow Version) PublishBackupPolicy(
        bool enabled, int intervalHours, int keepCount, string operatorName, string configPath)
    {
        int ih = Math.Clamp(intervalHours, 1, 168);
        int kc = Math.Clamp(keepCount, 1, 200);
        SaveBackupPolicyDraft(enabled, ih, kc);
        SerializeKv("backup_policy_active", new { enabled, intervalHours = ih, keepCount = kc });
        backupSvc.ApplyActivePolicy(enabled, ih, kc);
        try { options.Save(configPath); } catch { }
        var ver = db.RecordBackupPolicyVersion(enabled, ih, kc, operatorName);
        db.AppendAudit(operatorName, "backup-policy-publish", $"v{ver.Version}", $"enabled={enabled}, interval={ih}h, keep={kc}", true);
        return (true, $"自动备份策略 v{ver.Version} 已发布生效（{(enabled ? $"开启 / 每 {ih} 小时 / 保留 {kc} 份" : "已关闭")}）", ver);
    }

    public (bool Ok, string Message) RollbackBackupPolicy(int version, string operatorName, string configPath)
    {
        var target = db.GetBackupPolicyVersion(version);
        if (target is null) return (false, $"未找到备份策略版本 v{version}");
        var (ok, msg, _) = PublishBackupPolicy(target.Enabled, target.IntervalHours, target.KeepCount, operatorName, configPath);
        return (ok, $"已回滚至策略 v{version} 配置：{msg}");
    }

    // =========================================================================
    // 6. Server Binary Update Upload (.tar.gz / .zip)
    // =========================================================================
    public async Task<(bool Ok, string Message)> ApplyServerBinaryUpdateAsync(
        Stream archiveStream, string fileName, string targetVersion, string operatorName, CancellationToken ct)
    {
        string ver = string.IsNullOrWhiteSpace(targetVersion) ? $"v50-{DateTimeOffset.Now:yyyyMMddHHmm}" : targetVersion.Trim();
        string serverDir = !string.IsNullOrWhiteSpace(options.DfoServerExecutable)
            ? Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!
            : Path.GetFullPath(options.DfoServerWorkDir);
        if (string.IsNullOrWhiteSpace(serverDir) || !Directory.Exists(serverDir))
            return (false, "未找到有效的服务端程序目录");

        string tmpDir = Path.Combine(options.OpsDataDir, ".srv_upd_" + Guid.NewGuid().ToString("N")[..8]);
        string extractDir = Path.Combine(tmpDir, "extract");
        Directory.CreateDirectory(extractDir);
        string archivePath = Path.Combine(tmpDir, Path.GetFileName(fileName));

        bool wasRunning = procMgr.IsManagedRunning;
        try
        {
            await using (var fs = File.Create(archivePath))
                await archiveStream.CopyToAsync(fs, ct);

            if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true);
            }
            else if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo("tar", $"-xzf \"{archivePath}\" -C \"{extractDir}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法调用 tar 解压更新包");
                string err = await p.StandardError.ReadToEndAsync(ct);
                await p.WaitForExitAsync(ct);
                if (p.ExitCode != 0) throw new InvalidOperationException("tar 解压失败：" + err);
            }
            else
            {
                throw new InvalidOperationException("仅支持 .tar.gz / .tgz / .zip 格式的服务端更新包");
            }

            string expectedExeName = Path.GetFileName(options.DfoServerExecutable);
            bool hasBinary = Directory.EnumerateFiles(extractDir, expectedExeName, SearchOption.AllDirectories).Any();
            if (!hasBinary)
                throw new InvalidOperationException($"更新包中未找到 {expectedExeName}，已取消部署以保护当前服务端");

            if (wasRunning) await procMgr.StopGracefulAsync();
            await Task.Delay(500, ct);

            // Backup old server binary
            string prevBakDir = Path.Combine(backupSvc.BackupDir, $"server_bin_{DateTimeOffset.Now:yyyyMMdd_HHmmss}");
            Directory.CreateDirectory(prevBakDir);
            string oldExe = Path.Combine(serverDir, expectedExeName);
            if (File.Exists(oldExe)) File.Copy(oldExe, Path.Combine(prevBakDir, expectedExeName), overwrite: true);

            // Copy extracted program files (never touch Data/ or PVF/)
            foreach (string file in Directory.EnumerateFiles(extractDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(extractDir, file);
                if (rel.StartsWith("data", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".pvf", StringComparison.OrdinalIgnoreCase))
                    continue;
                string dst = Path.Combine(serverDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(file, dst, overwrite: true);
            }

            if (OperatingSystem.IsLinux() && File.Exists(oldExe))
            {
                try { Process.Start("chmod", $"+x \"{oldExe}\"")?.WaitForExit(3000); } catch { }
            }

            if (wasRunning) procMgr.Start();
            string detail = $"All programs updated ({fileName}); original game data and PVF preserved{(wasRunning ? ", service restarted" : "")}";
            db.RecordUpdateTask(ver, "server", true, detail);
            db.AppendAudit(operatorName, "server-update", ver, detail, true);
            return (true, $"服务端更新至 {ver} 成功！{(wasRunning ? "已自动重新拉起游戏服务端。" : "")}");
        }
        catch (Exception ex)
        {
            db.RecordUpdateTask(ver, "server", false, ex.Message);
            db.AppendAudit(operatorName, "server-update", ver, ex.Message, false);
            return (false, "服务端更新失败：" + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    // =========================================================================
    // 7. Diagnostics Packing & Log Shards Viewer
    // =========================================================================
    public async Task<(bool Ok, string Message, string? ZipFileName, long Bytes)> PackLogsAsync(
        string mode, int minutes, DateTimeOffset? startTime, string operatorName, CancellationToken ct)
    {
        Directory.CreateDirectory(DiagnosticsDir);
        CleanupOldDiagnostics();

        DateTimeOffset endUtc = DateTimeOffset.UtcNow;
        DateTimeOffset startUtc;
        string label;
        if (mode == "range" && startTime.HasValue)
        {
            startUtc = startTime.Value.ToUniversalTime();
            endUtc = startUtc.AddMinutes(Math.Clamp(minutes, 1, 1440));
            label = $"range_{startUtc.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmm}_{minutes}m";
        }
        else
        {
            int mins = Math.Clamp(minutes, 1, 1440);
            startUtc = endUtc.AddMinutes(-mins);
            label = mins == 1440 ? "last24h" : mins == 60 ? "last1h" : $"last{mins}m";
        }

        string zipName = $"diag_{DateTimeOffset.Now:yyyyMMdd_HHmmss}_{label}.zip";
        string zipPath = Path.Combine(DiagnosticsDir, zipName);
        var manifestLines = new List<string>
        {
            $"DNF95 Diagnostics Bundle ({zipName})",
            $"Range (UTC+8): {startUtc.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss} -> {endUtc.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}",
            $"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}"
        };

        try
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // 1. Live stdout/stderr ring buffer from DfoServer
                var ring = procMgr.GetRecentLogs(2000);
                AddZipText(zip, "dfo_console_buffer.log", string.Join("\n", ring));
                manifestLines.Add($"[OK] dfo_console_buffer.log ({ring.Length} lines)");

                // 2. Host telemetry snapshot
                AddZipText(zip, "telemetry_samples.json", JsonSerializer.Serialize(telemetry.GetSamples(), OpsControlOptions.Json));
                manifestLines.Add("[OK] telemetry_samples.json");

                // 3. Collect all discovered log files within window
                foreach (var shard in EnumerateLogFilePaths())
                {
                    try
                    {
                        var fi = new FileInfo(shard.FullPath);
                        if (mode != "range" && fi.LastWriteTimeUtc < startUtc.AddHours(-1) && !shard.AlwaysInclude)
                            continue;
                        using var fs = new FileStream(shard.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        long maxBytes = Math.Min(fs.Length, 20L * 1024 * 1024);
                        if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
                        var entry = zip.CreateEntry("logs/" + shard.DisplayName.Replace('\\', '/'), CompressionLevel.Fastest);
                        using var es = entry.Open();
                        await CopyLimitedAsync(fs, es, maxBytes, ct);
                        manifestLines.Add($"[OK] logs/{shard.DisplayName} ({maxBytes} bytes)");
                    }
                    catch (Exception ex)
                    {
                        manifestLines.Add($"[LOCKED/SKIP] {shard.DisplayName}: {ex.Message}");
                    }
                }

                // 4. On Linux, capture recent systemd journal for dnf95-ops.service
                if (OperatingSystem.IsLinux())
                {
                    try
                    {
                        string sinceStr = startUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
                        var psi = new ProcessStartInfo("journalctl", $"-u dnf95-ops.service --since \"{sinceStr}\" --no-pager -n 1500")
                        {
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        using var p = Process.Start(psi);
                        if (p is not null)
                        {
                            string jOut = await p.StandardOutput.ReadToEndAsync(ct);
                            await p.WaitForExitAsync(ct);
                            if (!string.IsNullOrWhiteSpace(jOut))
                            {
                                AddZipText(zip, "systemd_dnf95_ops.log", jOut);
                                manifestLines.Add($"[OK] systemd_dnf95_ops.log ({jOut.Length} chars)");
                            }
                        }
                    }
                    catch { }
                }

                AddZipText(zip, "MANIFEST.txt", string.Join("\n", manifestLines));
            }

            long size = new FileInfo(zipPath).Length;
            db.AppendAudit(operatorName, "diag-pack", zipName, $"mode={mode}, bytes={size}", true);
            return (true, $"诊断日志包已生成：{zipName}（{size / 1024.0:F1} KiB）", zipName, size);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            return (false, "打包诊断日志失败：" + ex.Message, null, 0);
        }
    }

    public object ListLogShardsAndDiagnostics()
    {
        CleanupOldDiagnostics();
        var shards = EnumerateLogFilePaths()
            .Select(s =>
            {
                var fi = new FileInfo(s.FullPath);
                return (object)new { id = s.Id, name = s.DisplayName, bytes = fi.Length, modifiedAt = fi.LastWriteTimeUtc };
            })
            .ToArray();

        var zips = Directory.Exists(DiagnosticsDir)
            ? new DirectoryInfo(DiagnosticsDir).GetFiles("diag_*.zip")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => (object)new { name = f.Name, bytes = f.Length, createdAt = f.LastWriteTimeUtc })
                .ToArray()
            : [];

        return new { shards, diagnostics = zips };
    }

    public (bool Ok, string Name, string Content, long TotalBytes) ReadLogShardTail(string shardId, int maxLines = 400)
    {
        var match = EnumerateLogFilePaths().FirstOrDefault(s => s.Id == shardId);
        if (match == default) return (false, "", "未找到指定日志文件", 0);
        try
        {
            using var fs = new FileStream(match.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long total = fs.Length;
            if (total > 512 * 1024) fs.Seek(-512 * 1024, SeekOrigin.End);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var q = new Queue<string>(maxLines + 1);
            while (sr.ReadLine() is { } line)
            {
                q.Enqueue(line);
                if (q.Count > maxLines) q.Dequeue();
            }
            return (true, match.DisplayName, string.Join("\n", q), total);
        }
        catch (Exception ex)
        {
            return (false, match.DisplayName, "读取失败：" + ex.Message, 0);
        }
    }

    public string? ResolveLogShardPath(string shardId) =>
        EnumerateLogFilePaths().FirstOrDefault(s => s.Id == shardId).FullPath;

    public string? ResolveDiagnosticZip(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(".."))
            return null;
        string full = Path.Combine(DiagnosticsDir, fileName);
        return File.Exists(full) ? full : null;
    }

    private List<(string Id, string DisplayName, string FullPath, bool AlwaysInclude)> EnumerateLogFilePaths()
    {
        var list = new List<(string Id, string DisplayName, string FullPath, bool AlwaysInclude)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDir(string? dir, string prefix, bool alwaysInclude)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".log" or ".jsonl" or ".txt" or ".gz")) continue;
                string full = Path.GetFullPath(f);
                if (!seen.Add(full)) continue;
                string rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                string disp = $"{prefix}/{rel}";
                string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16].ToLowerInvariant();
                list.Add((id, disp, full, alwaysInclude));
            }
        }

        if (!string.IsNullOrWhiteSpace(options.DfoServerExecutable))
        {
            string srvDir = Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!;
            TryAddDir(Path.Combine(srvDir, "Logs"), "server/Logs", true);
        }
        if (!string.IsNullOrWhiteSpace(options.GameDataDir))
            TryAddDir(options.GameDataDir, "data", true);
        TryAddDir(Path.Combine(options.OpsDataDir, "logs"), "ops/logs", true);

        return list.OrderByDescending(x => File.GetLastWriteTimeUtc(x.FullPath)).Take(80).ToList();
    }

    private void CleanupOldDiagnostics()
    {
        try
        {
            if (!Directory.Exists(DiagnosticsDir)) return;
            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var fi in new DirectoryInfo(DiagnosticsDir).GetFiles("diag_*.zip"))
                if (fi.LastWriteTimeUtc < cutoff) fi.Delete();
        }
        catch { }
    }

    // =========================================================================
    // Helpers
    // =========================================================================
    private T? DeserializeKv<T>(string key)
    {
        string? raw = db.GetKv(key);
        if (string.IsNullOrWhiteSpace(raw)) return default;
        try { return JsonSerializer.Deserialize<T>(raw, OpsControlOptions.Json); }
        catch { return default; }
    }

    private void SerializeKv<T>(string key, T value) =>
        db.SetKv(key, JsonSerializer.Serialize(value, OpsControlOptions.Json));

    private static string ComputeSha256Sync(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static async Task CopyFileAsync(string src, string dst, CancellationToken ct)
    {
        await using var s = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
        await using var d = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        await s.CopyToAsync(d, ct);
    }

    private static async Task TransformXorFileAsync(string src, string dst, byte[] key, CancellationToken ct)
    {
        await using var s = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
        await using var d = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        byte[] buf = new byte[256 * 1024];
        long offset = 0;
        int read;
        while ((read = await s.ReadAsync(buf, ct)) > 0)
        {
            for (int i = 0; i < read; i++)
                buf[i] ^= key[(offset + i) % key.Length];
            await d.WriteAsync(buf.AsMemory(0, read), ct);
            offset += read;
        }
    }

    private static async Task CopyLimitedAsync(Stream src, Stream dst, long maxBytes, CancellationToken ct)
    {
        byte[] buf = new byte[64 * 1024];
        long left = maxBytes;
        while (left > 0)
        {
            int toRead = (int)Math.Min(buf.Length, left);
            int r = await src.ReadAsync(buf.AsMemory(0, toRead), ct);
            if (r <= 0) break;
            await dst.WriteAsync(buf.AsMemory(0, r), ct);
            left -= r;
        }
    }

    private static void AddZipText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }
}
