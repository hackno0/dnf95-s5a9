using System.Security.Cryptography;

namespace OpsControlCenter.Services;

public sealed record ClientUpdateFileEntry(string RelativePath, long Bytes, string Sha256, string DownloadUrl);
public sealed record ClientUpdateManifest(string Version, DateTimeOffset GeneratedUtc, ClientUpdateFileEntry[] Files);

// 客户端增量更新清单服务（支持 Range 206 + ETag，直接驱动 6 路并发登录器更新模块）。
public sealed class UpdateManifestService
{
    private readonly OpsControlOptions options;
    private readonly object gate = new();
    private ClientUpdateManifest cached;

    public UpdateManifestService(OpsControlOptions options)
    {
        this.options = options;
        cached = new ClientUpdateManifest(options.ClientVersion, DateTimeOffset.UtcNow, []);
        Refresh();
    }

    public ClientUpdateManifest Current
    {
        get { lock (gate) return cached; }
    }

    public ClientUpdateManifest Refresh()
    {
        var list = new List<ClientUpdateFileEntry>();
        string dir = options.ClientUpdateDir;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            string fullRoot = Path.GetFullPath(dir);
            foreach (string file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                if (rel.StartsWith('.') || rel.StartsWith("packages/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("launcher_base/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("launcher_out/", StringComparison.OrdinalIgnoreCase) ||
                    rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                using var fs = File.OpenRead(file);
                string sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                long len = fs.Length;
                list.Add(new(rel, len, sha, "/api/public/update/files/" + Uri.EscapeDataString(rel).Replace("%2F", "/")));
            }
        }
        var manifest = new ClientUpdateManifest(options.ClientVersion, DateTimeOffset.UtcNow, list.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray());
        lock (gate) cached = manifest;
        return manifest;
    }

    public string? ResolveSafeFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(options.ClientUpdateDir) || !Directory.Exists(options.ClientUpdateDir)) return null;
        string root = Path.GetFullPath(options.ClientUpdateDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate)) return null;
        return candidate;
    }
}
