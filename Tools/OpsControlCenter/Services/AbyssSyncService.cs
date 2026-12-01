using System.Text.Json;

namespace OpsControlCenter.Services;

// 后台每 5 秒从 DfoServer /api/abyss-events 增量同步史诗掉落，实时维护深渊排行榜。
public sealed class AbyssSyncService : BackgroundService
{
    private readonly DfoGmProxy proxy;
    private readonly OpsDatabase db;

    public AbyssSyncService(DfoGmProxy proxy, OpsDatabase db)
    {
        this.proxy = proxy;
        this.db = db;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                long cursor = db.GetAbyssCursor();
                using var doc = await proxy.GetJsonAsync($"/api/abyss-events?after={cursor}&limit=500", stoppingToken);
                if (doc is not null && doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var batch = new List<(string Week, int CharId, string CharName, string Account, int Cera, string ItemName)>();
                    long maxSeq = cursor;
                    foreach (var el in arr.EnumerateArray())
                    {
                        long seq = el.GetProperty("sequence").GetInt64();
                        if (seq > maxSeq) maxSeq = seq;
                        batch.Add((
                            el.GetProperty("weekKey").GetString() ?? OpsDatabase.CurrentIsoWeekUtc8(),
                            el.GetProperty("characterId").GetInt32(),
                            el.GetProperty("characterName").GetString() ?? "",
                            el.GetProperty("account").GetString() ?? "",
                            el.GetProperty("ceraRewarded").GetInt32(),
                            el.GetProperty("itemName").GetString() ?? ""
                        ));
                    }
                    if (batch.Count > 0)
                        db.RecordAbyssBatch(maxSeq, batch);
                }
            }
            catch { }

            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
