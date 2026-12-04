using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace OpsControlCenter.Services;

// 管理 DfoServer 进程生命周期：启动、优雅停服（stop.request）、重启、日志缓冲与速通异常抓取。
public sealed class ServerProcessManager : IAsyncDisposable
{
    private readonly OpsControlOptions options;
    private readonly object gate = new();
    private readonly Queue<string> logLines = new();
    private const int MaxLogLines = 2000;
    private Process? managedProcess;
    private DateTimeOffset? startedAt;
    private bool intentionalStop;

    public ServerProcessManager(OpsControlOptions options)
    {
        this.options = options;
    }

    public bool IsIntentionalStop
    {
        get { lock (gate) return intentionalStop; }
    }

    public bool IsChannelPortListening()
    {
        if (options.ChannelPort is <= 0 or > 65535) return false;
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync(System.Net.IPAddress.Loopback, options.ChannelPort).Wait(300) && tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    public bool IsManagedRunning
    {
        get { lock (gate) return managedProcess is { HasExited: false }; }
    }

    public object GetProcessSummary()
    {
        lock (gate)
        {
            bool running = managedProcess is { HasExited: false };
            long? mem = null;
            int? pid = null;
            if (running && managedProcess is not null)
            {
                try { pid = managedProcess.Id; mem = managedProcess.WorkingSet64; }
                catch { }
            }
            return new
            {
                managedRunning = running,
                pid,
                startedAt,
                memoryBytes = mem,
                executable = options.DfoServerExecutable,
                pvfPath = options.PvfPath,
                gameDataDir = options.GameDataDir,
                channelPort = options.ChannelPort,
                gamePort = options.GamePort,
                gmPort = options.GmPort,
                gmWebPort = options.GmWebPort,
                maxGameConnections = options.MaxGameConnections,
                minClearMs = options.MinClearMs,
                fastClearAction = options.FastClearAction
            };
        }
    }

    public (bool Ok, string Message) Start()
    {
        lock (gate)
        {
            intentionalStop = false;
            if (managedProcess is { HasExited: false })
                return (false, $"游戏服务端已在运行（PID={managedProcess.Id}）");
            if (string.IsNullOrWhiteSpace(options.DfoServerExecutable) || !File.Exists(options.DfoServerExecutable))
                return (false, "未找到 DfoServer 可执行文件，请在配置中设置 dfoServerExecutable");
            if (string.IsNullOrWhiteSpace(options.PvfPath) || !File.Exists(options.PvfPath))
                return (false, "未找到 Script.pvf，请在配置中设置 pvfPath");

            string workDir = string.IsNullOrWhiteSpace(options.DfoServerWorkDir)
                ? Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!
                : Path.GetFullPath(options.DfoServerWorkDir);
            string dataDir = string.IsNullOrWhiteSpace(options.GameDataDir)
                ? Path.Combine(workDir, "Data")
                : Path.GetFullPath(options.GameDataDir);
            Directory.CreateDirectory(dataDir);

            // 清理残留停止标记（DfoServer 监听可执行目录 Logs/stop.request，同时兼顾工作目录与数据目录）
            string exeDir = Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!;
            foreach (string stopMarker in new[] { Path.Combine(exeDir, "Logs", "stop.request"), Path.Combine(workDir, "Logs", "stop.request"), Path.Combine(dataDir, "stop.request") })
                try { if (File.Exists(stopMarker)) File.Delete(stopMarker); } catch { }

            var psi = new ProcessStartInfo(options.DfoServerExecutable)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            string listenIp = string.IsNullOrWhiteSpace(options.PublicGameIp) ? "0.0.0.0" : options.PublicGameIp;
            psi.ArgumentList.Add("--server-ip"); psi.ArgumentList.Add(listenIp);
            psi.ArgumentList.Add("--channel-port"); psi.ArgumentList.Add(options.ChannelPort.ToString());
            psi.ArgumentList.Add("--game-port"); psi.ArgumentList.Add(options.GamePort.ToString());
            if (options.NativePort > 0)
            {
                psi.ArgumentList.Add("--native-port"); psi.ArgumentList.Add(options.NativePort.ToString());
            }
            psi.ArgumentList.Add("--channel-entry-port-base"); psi.ArgumentList.Add(options.ChannelEntryPortBase.ToString());
            psi.ArgumentList.Add("--gm-port"); psi.ArgumentList.Add(options.GmPort.ToString());
            psi.ArgumentList.Add("--gm-web-port"); psi.ArgumentList.Add(options.GmWebPort.ToString());
            psi.ArgumentList.Add("--pvf-path"); psi.ArgumentList.Add(Path.GetFullPath(options.PvfPath));
            psi.ArgumentList.Add("--data-dir"); psi.ArgumentList.Add(dataDir);
            string bundledWorld = Path.Combine(exeDir, "Data", "DisplayCompat.world.json");
            if (File.Exists(bundledWorld) && !File.Exists(Path.Combine(dataDir, "DisplayCompat.world.json")))
            {
                psi.ArgumentList.Add("--display-world-path"); psi.ArgumentList.Add(bundledWorld);
            }
            psi.ArgumentList.Add("--allow-free-recharge"); psi.ArgumentList.Add("Off");
            psi.ArgumentList.Add("--auto-register"); psi.ArgumentList.Add("Off");
            psi.ArgumentList.Add("--max-game-connections"); psi.ArgumentList.Add(Math.Clamp(options.MaxGameConnections, 16, 2048).ToString());
            psi.ArgumentList.Add("--min-clear-ms"); psi.ArgumentList.Add(Math.Clamp(options.MinClearMs, 0, 600000).ToString());
            psi.ArgumentList.Add("--fast-clear-action"); psi.ArgumentList.Add(options.FastClearAction is "Reject" ? "Reject" : "Audit");
            int opsPort = 28080;
            if (Uri.TryCreate(options.ListenUrl.Replace("0.0.0.0", "127.0.0.1").Replace("*", "127.0.0.1"), UriKind.Absolute, out var listenUri) && listenUri.Port > 0)
                opsPort = listenUri.Port;
            psi.ArgumentList.Add("--ops-callback-url"); psi.ArgumentList.Add($"http://127.0.0.1:{opsPort}");

            var proc = Process.Start(psi);
            if (proc is null) return (false, "拉起 DfoServer 进程失败");
            managedProcess = proc;
            startedAt = DateTimeOffset.Now;
            AppendLog($"[CONTROL] 已启动 DfoServer PID={proc.Id}");

            _ = Task.Run(() => PumpStreamAsync(proc.StandardOutput, "[OUT]"));
            _ = Task.Run(() => PumpStreamAsync(proc.StandardError, "[ERR]"));
            return (true, $"已启动 DfoServer（PID={proc.Id}），等待资源加载就绪…");
        }
    }

    public async Task<(bool Ok, string Message)> StopGracefulAsync()
    {
        Process? proc;
        lock (gate)
        {
            intentionalStop = true;
            proc = managedProcess;
        }
        if (proc is null || proc.HasExited)
            return (false, "当前无受控运行中的 DfoServer 进程");

        string exeDir = Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!;
        string workDir = string.IsNullOrWhiteSpace(options.DfoServerWorkDir)
            ? exeDir
            : Path.GetFullPath(options.DfoServerWorkDir);
        var stopFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(exeDir, "Logs", "stop.request"),
            Path.Combine(workDir, "Logs", "stop.request")
        };
        if (!string.IsNullOrWhiteSpace(options.GameDataDir))
            stopFiles.Add(Path.Combine(options.GameDataDir, "stop.request"));

        foreach (string sf in stopFiles)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(sf)!);
                await File.WriteAllTextAsync(sf, "stop");
            }
            catch { }
        }
        AppendLog($"[CONTROL] 已写入 stop.request，等待 PID={proc.Id} 安全落盘退出…");

        try
        {
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            AppendLog($"[CONTROL] DfoServer 已正常退出（ExitCode={proc.ExitCode}）");
            return (true, $"服务端已安全停止（退出码 {proc.ExitCode}）");
        }
        catch (TimeoutException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            AppendLog("[CONTROL] 优雅停服超时 20s，已强制结束进程");
            return (true, "停服等待超时，已强制结束进程");
        }
        finally
        {
            foreach (string sf in stopFiles)
                try { if (File.Exists(sf)) File.Delete(sf); } catch { }
        }
    }

    public async Task<(bool Ok, string Message)> RestartAsync()
    {
        if (IsManagedRunning) await StopGracefulAsync();
        await Task.Delay(500);
        return Start();
    }

    // 紧急停服：强制结束当前实例下所有 DfoServer 进程（绝不触碰 OpsControlCenter 自身）。
    public (bool Ok, string Message, int KilledCount) ForceKillAllGameProcesses()
    {
        int killed = 0;
        lock (gate)
        {
            intentionalStop = true;
            if (managedProcess is { HasExited: false })
            {
                try { managedProcess.Kill(entireProcessTree: true); killed++; } catch { }
            }
            managedProcess = null;
        }
        try
        {
            string targetExe = string.IsNullOrWhiteSpace(options.DfoServerExecutable)
                ? ""
                : Path.GetFullPath(options.DfoServerExecutable);
            int selfPid = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("DfoServer"))
            {
                if (p.Id == selfPid) continue;
                try
                {
                    string? pPath = null;
                    try { pPath = p.MainModule?.FileName; } catch { }
                    if (string.IsNullOrEmpty(targetExe) || string.IsNullOrEmpty(pPath) ||
                        string.Equals(Path.GetFullPath(pPath), targetExe, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        killed++;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        AppendLog($"[CONTROL] 紧急停服已执行，强制结束 {killed} 个游戏服务端进程。");
        return (true, killed > 0 ? $"已强制关闭 {killed} 个游戏服务端进程。" : "当前无运行中的游戏服务端进程。", killed);
    }

    public string[] GetRecentLogs(int limit = 200, string? keyword = null)
    {
        lock (gate)
        {
            IEnumerable<string> seq = logLines;
            if (!string.IsNullOrWhiteSpace(keyword))
                seq = seq.Where(l => l.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            var arr = seq.ToArray();
            return arr.Length <= limit ? arr : arr[^limit..];
        }
    }

    public string[] TailServerJsonl(int limit = 200, string? keyword = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.DfoServerExecutable))
            candidates.Add(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable))!, "Logs", "server.jsonl"));
        if (!string.IsNullOrWhiteSpace(options.DfoServerWorkDir))
            candidates.Add(Path.Combine(Path.GetFullPath(options.DfoServerWorkDir), "Logs", "server.jsonl"));
        string? jsonl = candidates.FirstOrDefault(File.Exists);
        if (jsonl is null) return GetRecentLogs(limit, keyword);

        try
        {
            var lines = new Queue<string>(limit + 1);
            using var fs = new FileStream(jsonl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            // Only read tail up to 512KB for speed
            if (fs.Length > 512 * 1024) fs.Seek(-512 * 1024, SeekOrigin.End);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(keyword) && !line.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    continue;
                lines.Enqueue(line);
                if (lines.Count > limit) lines.Dequeue();
            }
            return lines.ToArray();
        }
        catch { return GetRecentLogs(limit, keyword); }
    }

    public string[] ReadFastClearAnomalies(int limit = 200)
    {
        return TailServerJsonl(limit * 4, "fast_clear")
            .Concat(TailServerJsonl(limit * 4, "anomaly"))
            .Distinct()
            .TakeLast(limit)
            .ToArray();
    }

    public string GetCurrentDisplayMode()
    {
        string dataDir = string.IsNullOrWhiteSpace(options.GameDataDir) ? "" : Path.GetFullPath(options.GameDataDir);
        string world = Path.Combine(dataDir, "DisplayCompat.world.json");
        if (!File.Exists(world)) return "unknown";
        long len = new FileInfo(world).Length;
        return len > 16_000_000 ? "wide" : "native";
    }

    public (bool Ok, string Message) SwitchDisplayMode(string mode)
    {
        if (mode is not ("wide" or "native")) return (false, "显示模式仅支持 wide 或 native");
        string dataDir = string.IsNullOrWhiteSpace(options.GameDataDir) ? "" : Path.GetFullPath(options.GameDataDir);
        if (string.IsNullOrWhiteSpace(dataDir)) return (false, "未配置 GameDataDir");
        string? exeDir = string.IsNullOrWhiteSpace(options.DfoServerExecutable) ? null : Path.GetDirectoryName(Path.GetFullPath(options.DfoServerExecutable));
        string[] candidates = [
            Path.Combine(dataDir, "DisplayProfiles", mode, "DisplayCompat.world.json"),
            exeDir is not null ? Path.Combine(exeDir, "DisplayProfiles", mode, "DisplayCompat.world.json") : "",
            Path.Combine(Path.GetDirectoryName(dataDir) ?? dataDir, "DisplayProfiles", mode, "DisplayCompat.world.json")
        ];
        string? src = candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
        if (src is null) return (false, $"未在服务端找到 {mode} 对应的 DisplayCompat.world.json 模板");
        string dst = Path.Combine(dataDir, "DisplayCompat.world.json");
        File.Copy(src, dst, overwrite: true);
        AppendLog($"[CONTROL] 已切换服务端 DisplayCompat.world.json -> {mode}（重启服务端生效）");
        return (true, $"已切换为 {mode} 模式，请重启游戏服务端使客户端同步生效。");
    }

    private async Task PumpStreamAsync(StreamReader reader, string prefix)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
                AppendLog($"{prefix} {line}");
        }
        catch { }
    }

    private void AppendLog(string line)
    {
        lock (gate)
        {
            logLines.Enqueue(line.Length > 1000 ? line[..1000] + "…" : line);
            while (logLines.Count > MaxLogLines) logLines.Dequeue();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsManagedRunning) await StopGracefulAsync();
    }
}
