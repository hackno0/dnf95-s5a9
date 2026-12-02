using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PlayerLauncher;

public sealed class MainForm : Form
{
    private const int WM_HOTKEY = 0x0312;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int HK_DRAGON_BATTLE = 9501; // Alt+1
    private const int HK_DRAGON_RIDE = 9502;   // Alt+2
    private const int HK_DRAGON_DUNGEON = 9503;// Alt+3
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly LauncherConfig cfg;
    private readonly ClientSyncService sync = new();
    private readonly WebView2 webView = new();
    private readonly System.Windows.Forms.Timer hotkeyFocusTimer = new() { Interval = 250 };

    private CancellationTokenSource? updateCts;
    private string? loggedAccount;
    private string? loggedCredential;
    private string? loggedPlayerToken;
    private string currentGameIp = "114.66.24.121";
    private int currentChannelPort = 23100;
    private bool hotkeysRegistered;
    private long lastHotkeyTick;
    private string[] customBgFiles = [];

    private readonly byte[] embeddedHtmlBytes;
    private readonly byte[] embeddedHeroBytes;
    private readonly byte[] embeddedFruitHtmlBytes;
    private readonly FruitMachineOverlayController fruitOverlay;
    private readonly string? previewOutputDir;
    private readonly string? previewFruitDir;
    private readonly string? autoLoginAcct;
    private readonly string? autoLoginPwd;

    public MainForm(string? previewOutputDir = null, string? previewFruitDir = null, string? urlOverride = null, string? autoLoginAcct = null, string? autoLoginPwd = null)
    {
        this.previewOutputDir = previewOutputDir;
        this.previewFruitDir = previewFruitDir;
        this.autoLoginAcct = autoLoginAcct;
        this.autoLoginPwd = autoLoginPwd;
        cfg = LauncherConfig.Load();
        if (!string.IsNullOrWhiteSpace(urlOverride))
            cfg.ControlCenterUrl = urlOverride.Trim();
        embeddedHtmlBytes = LoadEmbeddedResource("PlayerLauncher.Assets.launcher.html");
        embeddedHeroBytes = LoadEmbeddedResource("PlayerLauncher.Assets.hero_bg.jpg");
        embeddedFruitHtmlBytes = LoadEmbeddedResource("PlayerLauncher.Assets.fruit_machine.html");
        fruitOverlay = new FruitMachineOverlayController(
            () => cfg.ControlCenterUrl,
            () => (loggedAccount, loggedPlayerToken),
            sync.Api,
            embeddedFruitHtmlBytes,
            FindWebView2LoaderDirectory);
        RefreshCustomBackgroundList();

        Text = "DNF · 95轮回 | 游戏启动器";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1220, 720);
        MinimumSize = new Size(1120, 660);
        BackColor = Color.FromArgb(8, 11, 17);
        DoubleBuffered = true;

        webView.Dock = DockStyle.Fill;
        webView.DefaultBackgroundColor = Color.FromArgb(8, 11, 17);
        Controls.Add(webView);

        hotkeyFocusTimer.Tick += (_, _) => SyncDragonHotkeysWithGameFocus();
        hotkeyFocusTimer.Start();

        HandleCreated += (_, _) => ApplyWindowRoundedCorners();
        Shown += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(previewFruitDir))
            {
                await RunFruitPreviewModeAsync(previewFruitDir);
                return;
            }
            await InitWebViewAsync();
        };
        FormClosing += (_, _) =>
        {
            hotkeyFocusTimer.Stop();
            SetDragonHotkeys(false);
            updateCts?.Cancel();
            fruitOverlay.Dispose();
        };
    }

    private async Task RunFruitPreviewModeAsync(string outDir)
    {
        try
        {
            Opacity = 0;
            ShowInTaskbar = false;
            if (!string.IsNullOrWhiteSpace(autoLoginAcct) && !string.IsNullOrWhiteSpace(autoLoginPwd))
                await ExecuteLoginCoreAsync(autoLoginAcct, autoLoginPwd, rememberPwd: false);
            fruitOverlay.OpenStandaloneForPreview(outDir);
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "login_error.txt"), ex.ToString());
            Close();
        }
    }

    private void ApplyWindowRoundedCorners()
    {
        try
        {
            int pref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    private static string? FindWebView2LoaderDirectory()
    {
        var candidates = new List<string>();
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string dirs)
        {
            foreach (string raw in dirs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                candidates.Add(raw.Trim());
        }
        candidates.Add(AppContext.BaseDirectory);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native"));
        foreach (string dir in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "WebView2Loader.dll")))
                    return dir;
            }
            catch { }
        }
        return null;
    }

    private static byte[] LoadEmbeddedResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("缺少内置资源: " + name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private async Task InitWebViewAsync()
    {
        string appLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DNF95Launcher");
        try
        {
            string? loaderDir = FindWebView2LoaderDirectory();
            if (!string.IsNullOrEmpty(loaderDir))
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderDir);

            string userData = Path.Combine(appLocal, "WebView2");
            string uiDir = Path.Combine(appLocal, "ui");
            Directory.CreateDirectory(userData);
            Directory.CreateDirectory(uiDir);
            File.WriteAllBytes(Path.Combine(uiDir, "index.html"), embeddedHtmlBytes);
            File.WriteAllBytes(Path.Combine(uiDir, "hero.jpg"), embeddedHeroBytes);

            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await webView.EnsureCoreWebView2Async(env);

            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            core.SetVirtualHostNameToFolderMapping("launcher.local", uiDir, CoreWebView2HostResourceAccessKind.Allow);
            ApplyCustomBgHostMapping();
            core.WebMessageReceived += OnWebMessageReceived;
            if (!string.IsNullOrWhiteSpace(previewOutputDir))
            {
                core.NavigationCompleted += async (_, _) => await RunAutoPreviewCaptureAsync(previewOutputDir);
            }

            core.Navigate("https://launcher.local/index.html");
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(previewOutputDir))
            {
                Close();
                return;
            }
            MessageBox.Show(
                "初始化界面引擎失败（需 Windows 内置 Microsoft Edge WebView2 运行时）：\n" + ex.Message,
                "启动器初始化失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private async Task RunAutoPreviewCaptureAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            await Task.Delay(1800); // wait for live server-info + CSS paint
            string[] pages = ["play", "cdk", "rank", "settings"];
            foreach (string page in pages)
            {
                await webView.CoreWebView2.ExecuteScriptAsync(
                    $"document.querySelector('.nav-item[data-page=\"{page}\"]')?.click();");
                await Task.Delay(700);
                using var fs = File.Create(Path.Combine(outDir, $"v50_{page}.png"));
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outDir, "preview_error.txt"), ex.ToString());
        }
        finally
        {
            BeginInvoke(Close);
        }
    }

    private void ApplyCustomBgHostMapping()
    {
        if (webView.CoreWebView2 is null) return;
        string dir = cfg.BackgroundDirectory.Trim();
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            webView.CoreWebView2.SetVirtualHostNameToFolderMapping("custombg.local", dir, CoreWebView2HostResourceAccessKind.Allow);
        else
            try { webView.CoreWebView2.ClearVirtualHostNameToFolderMapping("custombg.local"); } catch { }
    }

    private void RefreshCustomBackgroundList()
    {
        string dir = cfg.BackgroundDirectory.Trim();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            customBgFiles = [];
            return;
        }
        try
        {
            customBgFiles = Directory.EnumerateFiles(dir)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp")
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Take(40)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Cast<string>()
                .ToArray();
        }
        catch
        {
            customBgFiles = [];
        }
        ApplyCustomBgHostMapping();
    }

    private string[] BuildCustomBgUrls()
    {
        long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var urls = new string[customBgFiles.Length];
        for (int i = 0; i < customBgFiles.Length; i++)
            urls[i] = $"https://custombg.local/{Uri.EscapeDataString(customBgFiles[i])}?v={stamp}";
        return urls;
    }

    private object BuildConfigDto() => new
    {
        controlCenterUrl = cfg.ControlCenterUrl,
        clientDirectory = cfg.ClientDirectory,
        lastAccount = cfg.RememberAccount ? cfg.LastAccount : "",
        rememberAccount = cfg.RememberAccount,
        rememberPassword = cfg.RememberPassword,
        rememberedPassword = cfg.GetRememberedPassword(),
        popOnGameExit = cfg.PopOnGameExit,
        backgroundDirectory = cfg.BackgroundDirectory,
        backgroundPlayMode = cfg.BackgroundPlayMode,
        trueWidescreen = cfg.TrueWidescreen,
        swordmanModel = cfg.SwordmanModel,
        fighterModel = cfg.FighterModel,
        enableDisplayCompat = cfg.EnableDisplayCompat,
        enableMultiInstance = cfg.EnableMultiInstance,
        enableGameNative = cfg.EnableGameNative,
        enableAutoFire = cfg.EnableAutoFire,
        customBackgrounds = BuildCustomBgUrls()
    };

    private void PostToWeb(object payload)
    {
        if (IsDisposed || webView.CoreWebView2 is null) return;
        string json = JsonSerializer.Serialize(payload, LauncherConfig.Json);
        void Send()
        {
            if (!IsDisposed && webView.CoreWebView2 is not null)
                _ = webView.CoreWebView2.ExecuteScriptAsync($"window.__onHostMessage && window.__onHostMessage({json});");
        }
        if (InvokeRequired) BeginInvoke(Send);
        else Send();
    }

    private void PushProgress(bool active, int percent, string text) =>
        PostToWeb(new { @event = "progress", data = new { active, percent, text } });

    private void PushToast(string text, bool isError = false, string? status = null) =>
        PostToWeb(new { @event = "toast", data = new { text, isError, status } });

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw = e.TryGetWebMessageAsString();
        _ = HandleRpcMessageAsync(raw);
    }

    private async Task HandleRpcMessageAsync(string raw)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            string action = root.TryGetProperty("action", out var actEl) ? (actEl.GetString() ?? "") : "";
            JsonElement data = root.TryGetProperty("data", out var dEl) ? dEl : default;

            object? result = action switch
            {
                "init" => BuildConfigDto(),
                "dragWindow" => DoDragWindow(),
                "minimizeWindow" => DoMinimizeWindow(),
                "closeWindow" => DoCloseWindow(),
                "clearCredentials" => DoClearCredentials(),
                "refreshServerInfo" => await HandleRefreshServerInfoAsync(),
                "register" => await HandleRegisterAsync(data),
                "loginOnly" => await HandleLoginOnlyAsync(data),
                "launchGame" => await HandleLaunchGameAsync(data),
                "checkUpdates" => await HandleCheckUpdatesAsync(),
                "refreshCharacters" => await HandleRefreshCharactersAsync(),
                "redeemBatch" => await HandleRedeemBatchAsync(data),
                "claimRegisterBonus" => await HandleClaimWelfareAsync("/api/public/register-bonus/claim", data),
                "claimPrivilege" => await HandleClaimWelfareAsync("/api/public/privilege/claim", data),
                "loadAbyssRanking" => await HandleLoadAbyssRankingAsync(data),
                "saveSettings" => HandleSaveSettings(data),
                "browseClientDir" => HandleBrowseClientDir(),
                "browseBgDir" => HandleBrowseBgDir(),
                "resetAllSettings" => HandleResetAllSettings(),
                "healthCheck" => await HandleHealthCheckAsync(),
                "exportDiagnostics" => await HandleExportDiagnosticsAsync(),
                _ => throw new InvalidOperationException("未知操作: " + action)
            };

            if (!string.IsNullOrEmpty(id))
                PostToWeb(new { replyTo = id, data = result });
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrEmpty(id))
                PostToWeb(new { replyTo = id, error = ex.Message });
        }
    }

    private object DoDragWindow()
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        return new { ok = true };
    }

    private object DoMinimizeWindow()
    {
        WindowState = FormWindowState.Minimized;
        return new { ok = true };
    }

    private object DoCloseWindow()
    {
        Close();
        return new { ok = true };
    }

    private object DoClearCredentials()
    {
        cfg.LastAccount = "";
        cfg.RememberPassword = false;
        cfg.ProtectedPassword = "";
        cfg.Save();
        loggedAccount = null;
        loggedCredential = null;
        loggedPlayerToken = null;
        return new { ok = true };
    }

    private async Task<object> HandleRefreshServerInfoAsync()
    {
        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/server-info";
        Exception? lastErr = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var resp = await sync.Api.GetAsync(url);
                sw.Stop();
                string body = await resp.Content.ReadAsStringAsync();
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                if (r.TryGetProperty("gameIp", out var ipEl) && ipEl.GetString() is { Length: > 0 } gip)
                    currentGameIp = gip;
                if (r.TryGetProperty("channelPort", out var cpEl))
                    currentChannelPort = cpEl.GetInt32();
                if (r.TryGetProperty("fruitMachineEnabled", out var feEl) && feEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    fruitOverlay.SetFeatureEnabled(feEl.GetBoolean());

                var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
                dict["latencyMs"] = JsonSerializer.SerializeToElement((int)Math.Max(1, sw.ElapsedMilliseconds));
                return dict;
            }
            catch (Exception ex) when (attempt == 0)
            {
                lastErr = ex;
                await Task.Delay(350);
            }
        }
        throw lastErr ?? new InvalidOperationException("连接服务器失败");
    }

    private async Task<object> HandleRegisterAsync(JsonElement data)
    {
        string acc = GetStr(data, "account");
        string pwd = GetStr(data, "password");
        string inv = GetStr(data, "inviteCode");
        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/register";
        using var resp = await sync.Api.PostAsJsonAsync(url, new { account = acc, password = pwd, inviteCode = inv });
        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
        var root = doc?.RootElement ?? default;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            string err = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e) ? (e.GetString() ?? "注册失败") : "注册失败";
            throw new InvalidOperationException(err);
        }
        string msg = root.TryGetProperty("message", out var m) ? (m.GetString() ?? "注册成功！") : "注册成功！";
        return new { ok = true, message = msg };
    }

    private async Task<Dictionary<string, JsonElement>> ExecuteLoginCoreAsync(string acc, string pwd, bool rememberPwd)
    {
        if (string.IsNullOrWhiteSpace(previewFruitDir))
        {
            cfg.RememberAccount = true;
            cfg.LastAccount = acc;
            cfg.RememberPassword = rememberPwd;
            cfg.SetRememberedPassword(rememberPwd ? pwd : null);
            cfg.Save();
        }

        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/login";
        using var resp = await sync.Api.PostAsJsonAsync(url, new { account = acc, password = pwd });
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            string err = root.TryGetProperty("error", out var e) ? (e.GetString() ?? "登录失败") : "登录失败";
            throw new InvalidOperationException(err);
        }

        loggedAccount = root.GetProperty("account").GetString();
        loggedCredential = root.GetProperty("credential").GetString();
        loggedPlayerToken = root.TryGetProperty("playerToken", out var pt) ? pt.GetString() : null;
        if (root.TryGetProperty("gameIp", out var gip) && gip.GetString() is { Length: > 0 } ip) currentGameIp = ip;
        if (root.TryGetProperty("channelPort", out var cp)) currentChannelPort = cp.GetInt32();

        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private async Task<object> HandleLoginOnlyAsync(JsonElement data)
    {
        string acc = GetStr(data, "account");
        string pwd = GetStr(data, "password");
        bool rem = GetBool(data, "rememberPassword");
        return await ExecuteLoginCoreAsync(acc, pwd, rem);
    }

    private async Task<object> HandleCheckUpdatesAsync()
    {
        EnsureClientDirValid(interactive: true);
        updateCts?.Cancel();
        updateCts = new CancellationTokenSource();
        try
        {
            var (updated, skipped) = await sync.SyncPatchesAsync(
                cfg,
                status => PushProgress(true, 0, status),
                (pct, msg) => PushProgress(true, pct, msg),
                updateCts.Token);
            string doneMsg = $"补丁校验完成：更新 {updated} 项，已是最新 {skipped} 项";
            PushProgress(false, 100, doneMsg);
            return new { ok = true, updated, skipped, message = doneMsg };
        }
        catch
        {
            PushProgress(false, 0, "");
            throw;
        }
    }

    private async Task<object> HandleLaunchGameAsync(JsonElement data)
    {
        EnsureClientDirValid(interactive: true);
        string acc = GetStr(data, "account");
        string pwd = GetStr(data, "password");
        bool rem = GetBool(data, "rememberPassword");

        PushProgress(true, 10, "正在验证账号身份…");
        var loginDict = await ExecuteLoginCoreAsync(acc, pwd, rem);

        updateCts?.Cancel();
        updateCts = new CancellationTokenSource();
        try
        {
            await sync.SyncPatchesAsync(
                cfg,
                status => PushProgress(true, 20, status),
                (pct, msg) => PushProgress(true, pct, msg),
                updateCts.Token);
        }
        catch
        {
            PushProgress(false, 0, "");
            throw;
        }

        PushProgress(true, 98, "正在同步客户端画质配置并启动 ARAD.exe…");
        string profileId = ClientSyncService.ApplyClientSettings(cfg, currentGameIp, currentChannelPort);
        var proc = ClientSyncService.LaunchArad(cfg, currentGameIp, currentChannelPort, loggedAccount!, loggedCredential!, profileId);
        WatchGameProcessForPopOnExit(proc);

        string msg = $"已启动游戏（账号 {loggedAccount}）· 游戏画面边缘已挂载「水果机」图标 · 龙袍 Alt+1/2/3 生效中";
        PushProgress(false, 100, msg);
        return new { ok = true, message = msg, login = loginDict };
    }

    private void EnsureClientDirValid(bool interactive)
    {
        if (!string.IsNullOrWhiteSpace(cfg.ClientDirectory) &&
            File.Exists(Path.Combine(cfg.ClientDirectory, "ARAD.exe")))
            return;

        if (!interactive)
            throw new InvalidOperationException("请先在「设置 → 画质与客户端」中指定包含 ARAD.exe 的客户端目录");

        using var dlg = new FolderBrowserDialog
        {
            Description = "首次启动请选择包含 ARAD.exe 的 95JP 客户端根目录",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK && File.Exists(Path.Combine(dlg.SelectedPath, "ARAD.exe")))
        {
            cfg.ClientDirectory = dlg.SelectedPath;
            cfg.Save();
            return;
        }
        throw new InvalidOperationException("未找到 ARAD.exe，请在「设置 → 画质与客户端」指定正确的客户端目录");
    }

    private void WatchGameProcessForPopOnExit(Process proc)
    {
        try
        {
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) =>
            {
                try { proc.Dispose(); } catch { }
                if (!cfg.PopOnGameExit || IsDisposed) return;
                BeginInvoke(() =>
                {
                    if (WindowState == FormWindowState.Minimized)
                        WindowState = FormWindowState.Normal;
                    Activate();
                });
            };
        }
        catch { }
    }

    private async Task<object> HandleRefreshCharactersAsync()
    {
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken))
            throw new InvalidOperationException("请先在「开始游戏」页登录账号");
        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/characters";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { account = loggedAccount })
        };
        req.Headers.Add("X-Player-Token", loggedPlayerToken);
        using var resp = await sync.Api.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            string err = doc.RootElement.TryGetProperty("error", out var e) ? (e.GetString() ?? "刷新角色失败") : "刷新角色失败";
            throw new InvalidOperationException(err);
        }
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private async Task<object> HandleRedeemBatchAsync(JsonElement data)
    {
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken))
            throw new InvalidOperationException("请先在「开始游戏」页登录账号");
        string ch = GetStr(data, "characterName");
        string text = GetStr(data, "codesText");
        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/redeem-batch";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { account = loggedAccount, characterName = ch, codesText = text })
        };
        req.Headers.Add("X-Player-Token", loggedPlayerToken);
        using var resp = await sync.Api.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } err)
                throw new InvalidOperationException(err);
        }
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private async Task<object> HandleClaimWelfareAsync(string route, JsonElement data)
    {
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken))
            throw new InvalidOperationException("请先登录账号");
        string ch = GetStr(data, "characterName");
        string url = cfg.ControlCenterUrl.TrimEnd('/') + route;
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { account = loggedAccount, characterName = ch })
        };
        req.Headers.Add("X-Player-Token", loggedPlayerToken);
        using var resp = await sync.Api.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            string err = root.TryGetProperty("error", out var e) ? (e.GetString() ?? "领取失败") : "领取失败";
            throw new InvalidOperationException(err);
        }
        return new { ok = true, message = root.TryGetProperty("message", out var m) ? (m.GetString() ?? "领取成功！") : "领取成功！" };
    }

    private async Task<object> HandleLoadAbyssRankingAsync(JsonElement data)
    {
        string week = GetStr(data, "week");
        string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/abyss-ranking" +
                     (string.IsNullOrWhiteSpace(week) ? "" : "?week=" + Uri.EscapeDataString(week));
        string body = await sync.Api.GetStringAsync(url);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private object HandleSaveSettings(JsonElement data)
    {
        string url = GetStr(data, "controlCenterUrl");
        if (!string.IsNullOrWhiteSpace(url)) cfg.ControlCenterUrl = url;
        cfg.ClientDirectory = GetStr(data, "clientDirectory");
        cfg.PopOnGameExit = GetBool(data, "popOnGameExit", cfg.PopOnGameExit);
        cfg.BackgroundDirectory = GetStr(data, "backgroundDirectory");
        string mode = GetStr(data, "backgroundPlayMode");
        cfg.BackgroundPlayMode = mode == "random" ? "random" : "sequential";
        cfg.TrueWidescreen = GetBool(data, "trueWidescreen", cfg.TrueWidescreen);
        cfg.SwordmanModel = GetStr(data, "swordmanModel") == "modern" ? "modern" : "original";
        cfg.FighterModel = GetStr(data, "fighterModel") == "modern" ? "modern" : "original";
        cfg.EnableDisplayCompat = GetBool(data, "enableDisplayCompat", cfg.EnableDisplayCompat);
        cfg.EnableMultiInstance = GetBool(data, "enableMultiInstance", cfg.EnableMultiInstance);
        cfg.EnableGameNative = GetBool(data, "enableGameNative", cfg.EnableGameNative);
        cfg.EnableAutoFire = GetBool(data, "enableAutoFire", cfg.EnableAutoFire);
        cfg.Save();
        RefreshCustomBackgroundList();
        return new { ok = true, customBackgrounds = BuildCustomBgUrls() };
    }

    private object HandleBrowseClientDir()
    {
        using var dlg = new FolderBrowserDialog { Description = "选择包含 ARAD.exe 的 95JP 客户端根目录" };
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return new { selected = false };
        cfg.ClientDirectory = dlg.SelectedPath;
        cfg.Save();
        return new { selected = true, path = dlg.SelectedPath, hasArad = File.Exists(Path.Combine(dlg.SelectedPath, "ARAD.exe")) };
    }

    private object HandleBrowseBgDir()
    {
        using var dlg = new FolderBrowserDialog { Description = "选择包含背景图片（JPG/PNG/WEBP）的目录" };
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return new { selected = false };
        cfg.BackgroundDirectory = dlg.SelectedPath;
        cfg.Save();
        RefreshCustomBackgroundList();
        return new { selected = true, path = dlg.SelectedPath, customBackgrounds = BuildCustomBgUrls() };
    }

    private object HandleResetAllSettings()
    {
        cfg.ResetDefaults();
        loggedAccount = null;
        loggedCredential = null;
        loggedPlayerToken = null;
        RefreshCustomBackgroundList();
        return BuildConfigDto();
    }

    private async Task<object> HandleHealthCheckAsync()
    {
        bool httpOk = false;
        int httpMs = 0;
        string httpErr = "";
        string manifestSummary = "未获取";
        try
        {
            var sw = Stopwatch.StartNew();
            using var resp = await sync.Api.GetAsync(cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/update/manifest");
            sw.Stop();
            httpMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
            httpOk = resp.IsSuccessStatusCode;
            if (httpOk)
            {
                var manifest = await resp.Content.ReadFromJsonAsync<UpdateManifest>(LauncherConfig.Json);
                if (manifest is not null)
                    manifestSummary = $"{manifest.Version}（{manifest.Files.Length} 个受控补丁文件）";
            }
            else httpErr = $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex) { httpErr = ex.Message; }

        var (chOk, chMs) = await TcpProbeAsync(currentGameIp, currentChannelPort);
        var (gmOk, gmMs) = await TcpProbeAsync(currentGameIp, 23101);
        bool aradFound = !string.IsNullOrWhiteSpace(cfg.ClientDirectory) &&
                         File.Exists(Path.Combine(cfg.ClientDirectory, "ARAD.exe"));

        return new
        {
            httpOk,
            httpLatencyMs = httpMs,
            httpError = httpErr,
            gameIp = currentGameIp,
            channelPort = currentChannelPort,
            channelTcpOk = chOk,
            channelLatencyMs = chMs,
            gameTcpOk = gmOk,
            gameLatencyMs = gmMs,
            aradFound,
            manifestSummary,
            hotkeysArmed = !string.IsNullOrEmpty(loggedAccount) && !string.IsNullOrEmpty(loggedPlayerToken)
        };
    }

    private static async Task<(bool Ok, int Ms)> TcpProbeAsync(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            return (true, (int)Math.Max(1, sw.ElapsedMilliseconds));
        }
        catch
        {
            return (false, 0);
        }
    }

    private async Task<object> HandleExportDiagnosticsAsync()
    {
        var health = await HandleHealthCheckAsync();
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string fileName = $"DNF95_Diag_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
        string zipPath = Path.Combine(desktop, fileName);

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void AddText(string entryName, string content)
            {
                var entry = zip.CreateEntry(entryName);
                using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }

            AddText("net-health.json", JsonSerializer.Serialize(health, LauncherConfig.Json));
            AddText("launcher-redacted.json", JsonSerializer.Serialize(new
            {
                cfg.ControlCenterUrl,
                cfg.ClientDirectory,
                cfg.TrueWidescreen,
                cfg.SwordmanModel,
                cfg.FighterModel,
                cfg.EnableDisplayCompat,
                cfg.EnableMultiInstance,
                cfg.EnableGameNative,
                cfg.EnableAutoFire,
                cfg.PopOnGameExit,
                os = Environment.OSVersion.ToString(),
                utc = DateTimeOffset.UtcNow
            }, LauncherConfig.Json));

            if (!string.IsNullOrWhiteSpace(cfg.ClientDirectory) && Directory.Exists(cfg.ClientDirectory))
            {
                foreach (string name in new[] { "client.ini", "DisplayCompat.ini" })
                {
                    string p = Path.Combine(cfg.ClientDirectory, name);
                    if (File.Exists(p))
                        zip.CreateEntryFromFile(p, name);
                }
            }
        }

        try { Process.Start("explorer.exe", $"/select,\"{zipPath}\""); } catch { }
        return new { ok = true, fileName, path = zipPath };
    }

    private static string GetStr(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim()
            : "";

    private static bool GetBool(JsonElement el, string prop, bool fallback = false) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    // =========================================================================
    // 零注入神器龙袍热键（仅当 ARAD.exe 处于前台焦点时注册 Alt+1 / Alt+2 / Alt+3）
    // =========================================================================
    private void SyncDragonHotkeysWithGameFocus()
    {
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken) || !IsHandleCreated)
        {
            SetDragonHotkeys(false);
            return;
        }
        SetDragonHotkeys(IsAradForeground());
    }

    private static bool IsAradForeground()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName.Equals("ARAD", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void SetDragonHotkeys(bool enable)
    {
        if (enable == hotkeysRegistered || !IsHandleCreated) return;
        if (enable)
        {
            bool r1 = RegisterHotKey(Handle, HK_DRAGON_BATTLE, MOD_ALT | MOD_NOREPEAT, (uint)Keys.D1);
            bool r2 = RegisterHotKey(Handle, HK_DRAGON_RIDE, MOD_ALT | MOD_NOREPEAT, (uint)Keys.D2);
            bool r3 = RegisterHotKey(Handle, HK_DRAGON_DUNGEON, MOD_ALT | MOD_NOREPEAT, (uint)Keys.D3);
            hotkeysRegistered = r1 || r2 || r3;
        }
        else
        {
            UnregisterHotKey(Handle, HK_DRAGON_BATTLE);
            UnregisterHotKey(Handle, HK_DRAGON_RIDE);
            UnregisterHotKey(Handle, HK_DRAGON_DUNGEON);
            hotkeysRegistered = false;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            string? action = id switch
            {
                HK_DRAGON_BATTLE => "town_battle",
                HK_DRAGON_RIDE => "ride",
                HK_DRAGON_DUNGEON => "dungeon_battle",
                _ => null
            };
            if (action is not null)
                _ = TriggerDragonRobeActionAsync(action);
        }
        base.WndProc(ref m);
    }

    private async Task TriggerDragonRobeActionAsync(string action)
    {
        long now = Environment.TickCount64;
        if (now - lastHotkeyTick < 350) return;
        lastHotkeyTick = now;
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken)) return;
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/dragon-action";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new { account = loggedAccount, action })
            };
            req.Headers.Add("X-Player-Token", loggedPlayerToken);
            using var resp = await sync.Api.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            if (JsonDocument.Parse(body).RootElement.TryGetProperty("message", out var msgEl) &&
                msgEl.GetString() is { Length: > 0 } msg)
            {
                PushToast("[龙袍热键] " + msg, !resp.IsSuccessStatusCode, "[龙袍热键] " + msg);
            }
        }
        catch { }
    }
}
