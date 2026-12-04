namespace OpsControlCenter.Services;

// 游戏服务端开机自启与意外崩溃自动拉起守护。显式停服或紧急停服期间不触发重启。
public sealed class DfoServerWatchdogService(
    OpsControlOptions options,
    ServerProcessManager pm,
    OpsDatabase db) : BackgroundService
{
    private readonly Queue<DateTimeOffset> recentRestarts = new();
    private bool circuitBreakerLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        if (options.AutoStartDfoServer && CanSpawnServer())
        {
            var (ok, msg) = pm.Start();
            db.AppendAudit("watchdog", "auto-start", "DfoServer", msg, ok);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!options.AutoRestartOnCrash || !CanSpawnServer())
                continue;

            var now = DateTimeOffset.UtcNow;
            while (recentRestarts.Count > 0 && now - recentRestarts.Peek() > TimeSpan.FromMinutes(10))
                recentRestarts.Dequeue();

            if (recentRestarts.Count >= 5)
            {
                if (!circuitBreakerLogged)
                {
                    circuitBreakerLogged = true;
                    db.AppendAudit("watchdog", "circuit-breaker", "DfoServer",
                        "10分钟内已连续重启 5 次，触发熔断暂停自动拉起，请排查日志或手动启动。", false);
                }
                continue;
            }

            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!options.AutoRestartOnCrash || !CanSpawnServer())
                continue;

            var (restartOk, restartMsg) = pm.Start();
            recentRestarts.Enqueue(DateTimeOffset.UtcNow);
            circuitBreakerLogged = false;
            db.AppendAudit("watchdog", "crash-restart", "DfoServer", restartMsg, restartOk);
        }
    }

    private bool CanSpawnServer() =>
        !pm.IsIntentionalStop &&
        !pm.IsManagedRunning &&
        !pm.IsChannelPortListening() &&
        !string.IsNullOrWhiteSpace(options.DfoServerExecutable) &&
        File.Exists(options.DfoServerExecutable) &&
        !string.IsNullOrWhiteSpace(options.PvfPath) &&
        File.Exists(options.PvfPath);
}
