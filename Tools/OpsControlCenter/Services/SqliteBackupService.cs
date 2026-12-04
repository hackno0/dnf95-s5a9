using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpsControlCenter.Services;

public sealed record BackupRestoreState(
    string Status,      // idle | running | succeeded | failed
    string TargetFile,
    string Step,
    string? SafetyBackupFile,
    string? Error,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

// SQLite 在线热备份与安全覆盖还原服务（原生 Online Backup API + ZIP 归档 meta.json + 还原前自动创建安全快照）。
public sealed class SqliteBackupService : BackgroundService
{
    private readonly OpsControlOptions options;
    private readonly OpsDatabase opsDb;
    private readonly ServerProcessManager procMgr;
    private readonly object backupLock = new();
    private DateTimeOffset? nextAutoBackupUtc;
    private BackupRestoreState restoreState = new("idle", "", "暂无恢复任务", null, null, null, null);

    public string BackupDir => Path.Combine(options.OpsDataDir, "backups");
    public DateTimeOffset? NextAutoBackupUtc { get { lock (backupLock) return options.AutoBackupEnabled ? nextAutoBackupUtc : null; } }
    public BackupRestoreState CurrentRestoreState { get { lock (backupLock) return restoreState; } }

    public SqliteBackupService(OpsControlOptions options, OpsDatabase opsDb, ServerProcessManager procMgr)
    {
        this.options = options;
        this.opsDb = opsDb;
        this.procMgr = procMgr;
        Directory.CreateDirectory(BackupDir);
        LoadEffectivePolicyFromDb();
    }

    private void LoadEffectivePolicyFromDb()
    {
        string? raw = opsDb.GetKv("backup_policy_active");
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.TryGetProperty("enabled", out var en)) options.AutoBackupEnabled = en.GetBoolean();
            if (r.TryGetProperty("intervalHours", out var ih)) options.AutoBackupIntervalMinutes = Math.Clamp(ih.GetInt32(), 1, 168) * 60;
            if (r.TryGetProperty("keepCount", out var kc)) options.AutoBackupKeepCount = Math.Clamp(kc.GetInt32(), 1, 200);
        }
        catch { }
    }

    public void ApplyActivePolicy(bool enabled, int intervalHours, int keepCount)
    {
        lock (backupLock)
        {
            options.AutoBackupEnabled = enabled;
            options.AutoBackupIntervalMinutes = Math.Clamp(intervalHours, 1, 168) * 60;
            options.AutoBackupKeepCount = Math.Clamp(keepCount, 1, 200);
            nextAutoBackupUtc = enabled ? DateTimeOffset.UtcNow.AddMinutes(options.AutoBackupIntervalMinutes) : null;
        }
    }

    public (bool Ok, string Message, string? FileName) RunHotBackupNow(string trigger)
    {
        lock (backupLock)
        {
            string source = options.GameDbPath;
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                return (false, "未找到游戏存档 game.db（请确认 gameDataDir 配置）", null);

            Directory.CreateDirectory(BackupDir);
            string stamp = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss");
            string zipName = $"dnf95db_{stamp}_{trigger}.zip";
            string zipPath = Path.Combine(BackupDir, zipName);
            string tmpDir = Path.Combine(BackupDir, ".tmp_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmpDir);

            try
            {
                string tmpGameDb = Path.Combine(tmpDir, "game.db");
                HotCopySqlite(source, tmpGameDb);

                string tmpOpsDb = Path.Combine(tmpDir, "ops.db");
                bool hasOps = false;
                if (File.Exists(opsDb.DbPath))
                {
                    HotCopySqlite(opsDb.DbPath, tmpOpsDb);
                    hasOps = true;
                }

                using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    zip.CreateEntryFromFile(tmpGameDb, "game.db", CompressionLevel.Fastest);
                    if (hasOps)
                        zip.CreateEntryFromFile(tmpOpsDb, "ops.db", CompressionLevel.Fastest);

                    string rulesPath = Path.Combine(options.GameDataDir, "ops-rules.json");
                    if (File.Exists(rulesPath))
                        zip.CreateEntryFromFile(rulesPath, "ops-rules.json", CompressionLevel.Fastest);

                    var meta = new
                    {
                        format = "dnf95-backup-v1",
                        serverName = options.ServerName,
                        trigger,
                        createdUtc = DateTimeOffset.UtcNow,
                        gameDbBytes = new FileInfo(tmpGameDb).Length,
                        includesOpsDb = hasOps
                    };
                    var metaEntry = zip.CreateEntry("meta.json");
                    using var sw = new StreamWriter(metaEntry.Open(), new UTF8Encoding(false));
                    sw.Write(JsonSerializer.Serialize(meta, OpsControlOptions.Json));
                }

                PruneOldBackups();
                long size = new FileInfo(zipPath).Length;
                opsDb.AppendAudit("system", "hot-backup", zipName, $"trigger={trigger}, bytes={size}", true);
                return (true, $"热备份成功：{zipName} ({size / 1048576.0:F2} MiB)", zipName);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                opsDb.AppendAudit("system", "hot-backup", zipName, ex.Message, false);
                return (false, "热备份失败: " + ex.Message, null);
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
        }
    }

    private static void HotCopySqlite(string srcPath, string dstPath)
    {
        var srcCs = new SqliteConnectionStringBuilder { DataSource = srcPath, Mode = SqliteOpenMode.ReadOnly }.ToString();
        var dstCs = new SqliteConnectionStringBuilder { DataSource = dstPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        using var srcConn = new SqliteConnection(srcCs);
        using var dstConn = new SqliteConnection(dstCs);
        srcConn.Open();
        dstConn.Open();
        srcConn.BackupDatabase(dstConn);
    }

    public async Task<(bool Ok, string Message, string? FileName)> ImportBackupZipAsync(Stream uploadStream, string originalName, string operatorName, CancellationToken ct)
    {
        Directory.CreateDirectory(BackupDir);
        string safeName = Path.GetFileName(originalName);
        if (string.IsNullOrWhiteSpace(safeName) || !safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            safeName = $"dnf95db_imported_{DateTimeOffset.Now:yyyyMMdd_HHmmss}.zip";
        foreach (char bad in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(bad, '_');

        string destPath = Path.Combine(BackupDir, safeName);
        if (File.Exists(destPath))
            destPath = Path.Combine(BackupDir, $"{Path.GetFileNameWithoutExtension(safeName)}_{DateTimeOffset.Now:HHmmss}.zip");

        string tmpPath = destPath + ".upload.tmp";
        try
        {
            await using (var fs = File.Create(tmpPath))
                await uploadStream.CopyToAsync(fs, ct);

            long fileSize = new FileInfo(tmpPath).Length;
            if (fileSize <= 0 || fileSize > 8L * 1024 * 1024 * 1024)
                throw new InvalidOperationException("压缩包大小须在 1B – 8 GiB 之间");

            using (var zip = ZipFile.OpenRead(tmpPath))
            {
                long totalUncompressed = 0;
                bool hasMeta = false, hasDb = false;
                foreach (var entry in zip.Entries)
                {
                    totalUncompressed += entry.Length;
                    if (totalUncompressed > 8L * 1024 * 1024 * 1024)
                        throw new InvalidOperationException("压缩包解压总大小超过 8 GiB 限制");
                    if (entry.FullName.Equals("meta.json", StringComparison.OrdinalIgnoreCase)) hasMeta = true;
                    if (entry.FullName.Equals("game.db", StringComparison.OrdinalIgnoreCase)) hasDb = true;
                }
                if (!hasMeta || !hasDb)
                    throw new InvalidOperationException("备份 ZIP 格式无效：必须包含 meta.json 与 game.db");
            }

            File.Move(tmpPath, destPath, overwrite: true);
            string finalName = Path.GetFileName(destPath);
            opsDb.AppendAudit(operatorName, "backup-import", finalName, $"bytes={fileSize}", true);
            return (true, $"已导入外部备份包：{finalName}（尚未覆盖还原，请在下方确认执行还原）", finalName);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return (false, "导入备份失败：" + ex.Message, null);
        }
    }

    public (bool Ok, string Message) StartOverwriteRestore(string fileName, string operatorName)
    {
        string? fullPath = ResolveSafeBackupFile(fileName);
        if (fullPath is null) return (false, "未找到指定的备份文件");

        lock (backupLock)
        {
            if (restoreState.Status == "running")
                return (false, "已有正在进行的数据库还原任务，请等待完成");
            restoreState = new("running", fileName, "正在创建覆盖前安全快照…", null, null, DateTimeOffset.UtcNow, null);
        }

        _ = Task.Run(async () => await ExecuteOverwriteRestoreAsync(fileName, fullPath, operatorName));
        return (true, "已开始覆盖还原任务（还原前将自动备份当前数据库并安全停服）");
    }

    private async Task ExecuteOverwriteRestoreAsync(string fileName, string fullPath, string operatorName)
    {
        string? safetyFile = null;
        bool wasRunning = procMgr.IsManagedRunning;
        try
        {
            var (bakOk, bakMsg, bakName) = RunHotBackupNow("pre_restore");
            if (!bakOk) throw new InvalidOperationException("覆盖前安全备份失败，已中止还原：" + bakMsg);
            safetyFile = bakName;

            SetRestoreStep("running", fileName, "正在安全停止游戏服务端…", safetyFile, null);
            if (wasRunning)
                await procMgr.StopGracefulAsync();
            await Task.Delay(600);

            SetRestoreStep("running", fileName, "正在解压并覆盖还原 game.db…", safetyFile, null);
            string gameDb = options.GameDbPath;
            if (string.IsNullOrWhiteSpace(gameDb)) throw new InvalidOperationException("未配置 GameDataDir");
            Directory.CreateDirectory(Path.GetDirectoryName(gameDb)!);

            // 清理 WAL/SHM 残余避免损坏
            foreach (string side in new[] { gameDb + "-wal", gameDb + "-shm" })
                try { if (File.Exists(side)) File.Delete(side); } catch { }

            if (fullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(fullPath);
                var gameEntry = zip.GetEntry("game.db") ?? throw new InvalidOperationException("备份包内缺少 game.db");
                gameEntry.ExtractToFile(gameDb, overwrite: true);

                var rulesEntry = zip.GetEntry("ops-rules.json");
                if (rulesEntry is not null)
                    rulesEntry.ExtractToFile(Path.Combine(options.GameDataDir, "ops-rules.json"), overwrite: true);
            }
            else
            {
                File.Copy(fullPath, gameDb, overwrite: true);
            }

            if (wasRunning)
            {
                SetRestoreStep("running", fileName, "数据库还原完成，正在重新启动游戏服务端…", safetyFile, null);
                procMgr.Start();
            }

            lock (backupLock)
            {
                restoreState = new("succeeded", fileName,
                    $"还原成功！已从 {fileName} 覆盖还原{(wasRunning ? "并已自动拉起游戏服务端" : "")}（安全快照：{safetyFile}）",
                    safetyFile, null, restoreState.StartedAt, DateTimeOffset.UtcNow);
            }
            opsDb.AppendAudit(operatorName, "backup-restore", fileName, $"safety={safetyFile}", true);
        }
        catch (Exception ex)
        {
            lock (backupLock)
            {
                restoreState = new("failed", fileName, "覆盖还原失败", safetyFile, ex.Message, restoreState.StartedAt, DateTimeOffset.UtcNow);
            }
            opsDb.AppendAudit(operatorName, "backup-restore", fileName, ex.Message, false);
        }
    }

    private void SetRestoreStep(string status, string file, string step, string? safety, string? err)
    {
        lock (backupLock)
            restoreState = new(status, file, step, safety, err, restoreState.StartedAt, null);
    }

    public string? ResolveSafeBackupFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(".."))
            return null;
        string full = Path.Combine(BackupDir, fileName);
        return File.Exists(full) ? full : null;
    }

    private void PruneOldBackups()
    {
        int keep = Math.Clamp(options.AutoBackupKeepCount, 1, 200);
        var files = new DirectoryInfo(BackupDir).GetFiles()
            .Where(f => (f.Name.StartsWith("dnf95db_", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                     || (f.Name.StartsWith("game_backup_", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)))
            .Where(f => !f.Name.Contains("_pre_restore", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToArray();
        for (int i = keep; i < files.Length; i++)
        {
            try { files[i].Delete(); } catch { }
        }
    }

    public object[] ListBackups()
    {
        if (!Directory.Exists(BackupDir)) return [];
        return new DirectoryInfo(BackupDir).GetFiles()
            .Where(f => f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => (object)new { name = f.Name, bytes = f.Length, createdAt = f.LastWriteTimeUtc })
            .ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset? scheduledUtc;
            bool enabled;
            int mins = Math.Clamp(options.AutoBackupIntervalMinutes, 5, 10080);
            lock (backupLock)
            {
                enabled = options.AutoBackupEnabled;
                if (!enabled)
                {
                    nextAutoBackupUtc = null;
                    scheduledUtc = null;
                }
                else
                {
                    nextAutoBackupUtc ??= DateTimeOffset.UtcNow.AddMinutes(mins);
                    scheduledUtc = nextAutoBackupUtc;
                }
            }

            TimeSpan delay = TimeSpan.FromMinutes(1);
            if (enabled && scheduledUtc.HasValue)
            {
                TimeSpan remaining = scheduledUtc.Value - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    RunHotBackupNow("auto");
                    lock (backupLock)
                    {
                        nextAutoBackupUtc = options.AutoBackupEnabled
                            ? DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(options.AutoBackupIntervalMinutes, 5, 10080))
                            : null;
                    }
                    continue;
                }
                if (remaining < delay)
                    delay = remaining < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : remaining;
            }

            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
