using System.Collections.Concurrent;

namespace OpsControlCenter.Services;

// 轻量线程安全滑动窗口限流器，用于登录防爆破与公开注册限流。
public sealed class PublicRateLimiter
{
    private sealed class Bucket
    {
        public readonly Queue<long> Hits = new();
        public long LastSeenMs;
    }

    private readonly ConcurrentDictionary<string, Bucket> buckets = new(StringComparer.Ordinal);
    private long nextSweepMs;

    public bool IsRateLimited(string key, int maxHits, TimeSpan window)
    {
        long nowMs = Environment.TickCount64;
        long cutoffMs = nowMs - (long)window.TotalMilliseconds;
        MaybeSweep(nowMs, (long)window.TotalMilliseconds);

        if (!buckets.TryGetValue(key, out var bucket))
            return false;

        lock (bucket)
        {
            PruneLocked(bucket, cutoffMs);
            return bucket.Hits.Count >= maxHits;
        }
    }

    public bool TryConsume(string key, int maxHits, TimeSpan window)
    {
        long nowMs = Environment.TickCount64;
        long cutoffMs = nowMs - (long)window.TotalMilliseconds;
        MaybeSweep(nowMs, (long)window.TotalMilliseconds);

        var bucket = buckets.GetOrAdd(key, _ => new Bucket());
        lock (bucket)
        {
            PruneLocked(bucket, cutoffMs);
            bucket.LastSeenMs = nowMs;
            if (bucket.Hits.Count >= maxHits)
                return false;
            bucket.Hits.Enqueue(nowMs);
            return true;
        }
    }

    public void RecordHit(string key, TimeSpan window)
    {
        long nowMs = Environment.TickCount64;
        long cutoffMs = nowMs - (long)window.TotalMilliseconds;
        MaybeSweep(nowMs, (long)window.TotalMilliseconds);

        var bucket = buckets.GetOrAdd(key, _ => new Bucket());
        lock (bucket)
        {
            PruneLocked(bucket, cutoffMs);
            bucket.LastSeenMs = nowMs;
            bucket.Hits.Enqueue(nowMs);
        }
    }

    public void Clear(string key) => buckets.TryRemove(key, out _);

    private static void PruneLocked(Bucket bucket, long cutoffMs)
    {
        while (bucket.Hits.Count > 0 && bucket.Hits.Peek() < cutoffMs)
            bucket.Hits.Dequeue();
    }

    private void MaybeSweep(long nowMs, long windowMs)
    {
        long scheduled = Volatile.Read(ref nextSweepMs);
        if (buckets.Count < 1024 && nowMs < scheduled)
            return;
        if (Interlocked.CompareExchange(ref nextSweepMs, nowMs + 60_000, scheduled) != scheduled)
            return;

        long staleCutoff = nowMs - Math.Max(windowMs, 600_000);
        foreach (var kv in buckets)
        {
            lock (kv.Value)
            {
                if (kv.Value.LastSeenMs < staleCutoff || kv.Value.Hits.Count == 0 && buckets.Count > 4096)
                    buckets.TryRemove(kv.Key, out _);
            }
        }
    }
}
