using Microsoft.Data.Sqlite;

namespace OpsControlCenter.Services;

// SQLite 在线热备份服务（调用原生 SQLite Online Backup API，WAL 运行期间安全零损坏）。
public sealed class SqliteBackupService : BackgroundService
{
    private readonly OpsControlOptions options;
    private readonly OpsDatabase opsDb;
    private readonly object backupLock = new();

    public string BackupDir => Path.Combine(options.OpsDataDir, "backups");

    public SqliteBackupService(OpsControlOptions options, OpsDatabase opsDb)
    {
        this.options = options;
        this.opsDb = opsDb;
        Directory.CreateDirectory(BackupDir);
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
            string fileName = $"game_backup_{stamp}_{trigger}.db";
            string destPath = Path.Combine(BackupDir, fileName);

            try
            {
                var srcCs = new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly }.ToString();
                var dstCs = new SqliteConnectionStringBuilder { DataSource = destPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
                using var srcConn = new SqliteConnection(srcCs);
                using var dstConn = new SqliteConnection(dstCs);
                srcConn.Open();
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);

                PruneOldBackups();
                long size = new FileInfo(destPath).Length;
                opsDb.AppendAudit("system", "hot-backup", fileName, $"trigger={trigger}, bytes={size}", true);
                return (true, $"热备份成功：{fileName} ({size / 1024.0 / 1024.0:F2} MB)", fileName);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                opsDb.AppendAudit("system", "hot-backup", fileName, ex.Message, false);
                return (false, "热备份失败: " + ex.Message, null);
            }
        }
    }

    private void PruneOldBackups()
    {
        int keep = Math.Clamp(options.AutoBackupKeepCount, 1, 200);
        var files = new DirectoryInfo(BackupDir).GetFiles("game_backup_*.db")
            .OrderByDescending(f => f.CreationTimeUtc)
            .ToArray();
        for (int i = keep; i < files.Length; i++)
        {
            try { files[i].Delete(); } catch { }
        }
    }

    public object[] ListBackups()
    {
        if (!Directory.Exists(BackupDir)) return [];
        return new DirectoryInfo(BackupDir).GetFiles("game_backup_*.db")
            .OrderByDescending(f => f.CreationTimeUtc)
            .Select(f => (object)new { name = f.Name, bytes = f.Length, createdAt = f.CreationTimeUtc })
            .ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int mins = Math.Clamp(options.AutoBackupIntervalMinutes, 5, 1440);
            try { await Task.Delay(TimeSpan.FromMinutes(mins), stoppingToken); }
            catch (OperationCanceledException) { break; }
            if (options.AutoBackupEnabled)
                RunHotBackupNow("auto");
        }
    }
}
