using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PlayerLauncher;

/// <summary>
/// 零注入游戏内悬浮入口图标 + 居中贴合 ARAD.exe 的《幸运水果机》浮层管理器。
/// </summary>
public sealed class FruitMachineOverlayController : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly Func<string> getControlCenterUrl;
    private readonly Func<(string? Account, string? Token)> getAuth;
    private readonly HttpClient api;
    private readonly byte[] embeddedFruitHtml;
    private readonly Func<string?> findWebViewLoader;
    private readonly System.Windows.Forms.Timer trackTimer = new() { Interval = 140 };

    private FruitDockForm? dockForm;
    private FruitOverlayForm? overlayForm;
    private IntPtr trackedAradHwnd = IntPtr.Zero;
    private bool featureEnabled = true;
    private bool disposed;

    public FruitMachineOverlayController(
        Func<string> getControlCenterUrl,
        Func<(string? Account, string? Token)> getAuth,
        HttpClient api,
        byte[] embeddedFruitHtml,
        Func<string?> findWebViewLoader)
    {
        this.getControlCenterUrl = getControlCenterUrl;
        this.getAuth = getAuth;
        this.api = api;
        this.embeddedFruitHtml = embeddedFruitHtml;
        this.findWebViewLoader = findWebViewLoader;

        trackTimer.Tick += (_, _) => TickTrackGameWindow();
        trackTimer.Start();
    }

    public void SetFeatureEnabled(bool enabled)
    {
        featureEnabled = enabled;
        if (!enabled)
        {
            HideAll();
        }
    }

    public void ToggleOverlay()
    {
        if (disposed) return;
        var (acct, tok) = getAuth();
        if (string.IsNullOrEmpty(acct) || string.IsNullOrEmpty(tok))
            return;

        EnsureOverlayForm();
        if (overlayForm!.Visible)
        {
            overlayForm.Hide();
            ReturnFocusToGame();
        }
        else
        {
            PositionOverlayOverGame();
            overlayForm.Show();
            overlayForm.Activate();
            overlayForm.TriggerRefresh();
        }
    }

    public void OpenStandaloneForPreview(string previewOutDir)
    {
        EnsureOverlayForm();
        overlayForm!.StartPreviewCapture(previewOutDir);
        overlayForm.StartPosition = FormStartPosition.CenterScreen;
        overlayForm.Show();
        overlayForm.Activate();
    }

    private void EnsureDockForm()
    {
        if (dockForm is not null && !dockForm.IsDisposed) return;
        dockForm = new FruitDockForm(ToggleOverlay);
    }

    private void EnsureOverlayForm()
    {
        if (overlayForm is not null && !overlayForm.IsDisposed) return;
        overlayForm = new FruitOverlayForm(
            getControlCenterUrl, getAuth, api, embeddedFruitHtml, findWebViewLoader,
            onClosedByUser: () =>
            {
                overlayForm?.Hide();
                ReturnFocusToGame();
            });
    }

    private void HideAll()
    {
        if (dockForm is not null && !dockForm.IsDisposed && dockForm.Visible) dockForm.Hide();
        if (overlayForm is not null && !overlayForm.IsDisposed && overlayForm.Visible) overlayForm.Hide();
    }

    private void ReturnFocusToGame()
    {
        if (trackedAradHwnd != IntPtr.Zero && IsWindow(trackedAradHwnd) && !IsIconic(trackedAradHwnd))
        {
            try { _ = SetForegroundWindow(trackedAradHwnd); } catch { }
        }
    }

    private void TickTrackGameWindow()
    {
        if (disposed) return;
        if (!featureEnabled) { HideAll(); return; }

        var (acct, tok) = getAuth();
        if (string.IsNullOrEmpty(acct) || string.IsNullOrEmpty(tok))
        {
            HideAll();
            return;
        }

        // 若处于独立截图预览模式，不干预显隐
        if (overlayForm is not null && overlayForm.IsPreviewMode) return;

        IntPtr aradHwnd = FindVisibleAradWindow();
        trackedAradHwnd = aradHwnd;
        if (aradHwnd == IntPtr.Zero || IsIconic(aradHwnd))
        {
            HideAll();
            return;
        }

        IntPtr fg = GetForegroundWindow();
        bool isOurFocus = fg == aradHwnd ||
                          (dockForm is not null && dockForm.IsHandleCreated && fg == dockForm.Handle) ||
                          (overlayForm is not null && overlayForm.IsHandleCreated && (fg == overlayForm.Handle || IsChildProcessWindow(fg)));

        if (!isOurFocus)
        {
            HideAll();
            return;
        }

        if (!GetWindowRect(aradHwnd, out RECT r) || r.Right - r.Left < 320 || r.Bottom - r.Top < 240)
            return;

        EnsureDockForm();
        dockForm!.SyncToHostRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (!dockForm.Visible) dockForm.ShowInactive();

        if (overlayForm is not null && overlayForm.Visible && !overlayForm.UserMoved)
        {
            PositionOverlayOverRect(r);
        }
    }

    private void PositionOverlayOverGame()
    {
        if (overlayForm is null) return;
        if (trackedAradHwnd != IntPtr.Zero && GetWindowRect(trackedAradHwnd, out RECT r) && r.Right - r.Left >= 320)
        {
            overlayForm.UserMoved = false;
            PositionOverlayOverRect(r);
        }
        else
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            overlayForm.Location = new Point(
                wa.Left + Math.Max(0, (wa.Width - overlayForm.Width) / 2),
                wa.Top + Math.Max(0, (wa.Height - overlayForm.Height) / 2));
        }
    }

    private void PositionOverlayOverRect(RECT r)
    {
        if (overlayForm is null) return;
        int cx = r.Left + ((r.Right - r.Left) - overlayForm.Width) / 2;
        int cy = r.Top + ((r.Bottom - r.Top) - overlayForm.Height) / 2;
        var wa = Screen.FromPoint(new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2)).WorkingArea;
        cx = Math.Clamp(cx, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - overlayForm.Width - 4));
        cy = Math.Clamp(cy, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - overlayForm.Height - 4));
        if (Math.Abs(overlayForm.Left - cx) > 2 || Math.Abs(overlayForm.Top - cy) > 2)
            overlayForm.Location = new Point(cx, cy);
    }

    private static bool IsChildProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static IntPtr FindVisibleAradWindow()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                _ = GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid > 0)
                {
                    using var p = Process.GetProcessById((int)fgPid);
                    if (p.ProcessName.Equals("ARAD", StringComparison.OrdinalIgnoreCase) && IsWindowVisible(fg))
                        return fg;
                }
            }
            foreach (var proc in Process.GetProcessesByName("ARAD"))
            {
                try
                {
                    IntPtr h = proc.MainWindowHandle;
                    if (h != IntPtr.Zero && IsWindowVisible(h)) return h;
                }
                finally { proc.Dispose(); }
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        trackTimer.Stop();
        trackTimer.Dispose();
        try { dockForm?.Close(); dockForm?.Dispose(); } catch { }
        try { overlayForm?.Close(); overlayForm?.Dispose(); } catch { }
    }
}

/// <summary>
/// 贴附于 ARAD.exe 画面边缘的迷你悬浮「水果机」入口按钮（不抢游戏键盘焦点，支持自由拖动调整位置）。
/// </summary>
internal sealed class FruitDockForm : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private readonly Action onClick;
    private bool hovered;
    private bool dragging;
    private bool dragMoved;
    private Point dragStartScreen;
    private Point dockStartLoc;
    private double relOffsetY = 0.38; // 相对于游戏窗口高度的默认停靠比例（右侧中部偏上，避开技能栏与小地图）
    private bool dockRight = true;
    private Rectangle lastHostRect;

    public FruitDockForm(Action onClick)
    {
        this.onClick = onClick;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(58, 58);
        BackColor = Color.FromArgb(1, 2, 3);
        TransparencyKey = Color.FromArgb(1, 2, 3);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;

        MouseEnter += (_, _) => { hovered = true; Invalidate(); };
        MouseLeave += (_, _) => { hovered = false; Invalidate(); };
        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragMoved = false;
            dragStartScreen = Cursor.Position;
            dockStartLoc = Location;
        };
        MouseMove += (_, _) =>
        {
            if (!dragging) return;
            Point cur = Cursor.Position;
            int dx = cur.X - dragStartScreen.X;
            int dy = cur.Y - dragStartScreen.Y;
            if (Math.Abs(dx) > 5 || Math.Abs(dy) > 5) dragMoved = true;
            if (dragMoved)
                Location = new Point(dockStartLoc.X + dx, dockStartLoc.Y + dy);
        };
        MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            if (dragMoved && lastHostRect.Height > 120)
            {
                int centerX = Left + Width / 2;
                dockRight = centerX >= lastHostRect.Left + lastHostRect.Width / 2;
                relOffsetY = Math.Clamp((double)(Top - lastHostRect.Top) / lastHostRect.Height, 0.12, 0.78);
                SyncToHostRect(lastHostRect.Left, lastHostRect.Top, lastHostRect.Width, lastHostRect.Height);
            }
            else if (!dragMoved)
            {
                this.onClick();
            }
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void ShowInactive()
    {
        if (!IsHandleCreated) CreateHandle();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
    }

    public void SyncToHostRect(int left, int top, int width, int height)
    {
        lastHostRect = new Rectangle(left, top, width, height);
        if (dragging) return;
        int x = dockRight ? left + width - Width - 14 : left + 14;
        int y = top + (int)(height * relOffsetY);
        y = Math.Clamp(y, top + 44, Math.Max(top + 44, top + height - Height - 80));
        if (Math.Abs(Left - x) > 2 || Math.Abs(Top - y) > 2)
            Location = new Point(x, y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var outer = new Rectangle(2, 2, Width - 5, Height - 5);
        using var path = RoundedRect(outer, 14);
        using var bg = new LinearGradientBrush(outer,
            hovered ? Color.FromArgb(46, 74, 112) : Color.FromArgb(24, 41, 64),
            hovered ? Color.FromArgb(22, 37, 58) : Color.FromArgb(12, 21, 34),
            LinearGradientMode.Vertical);
        g.FillPath(bg, path);

        using var borderPen = new Pen(hovered ? Color.FromArgb(252, 211, 77) : Color.FromArgb(217, 160, 59), 2f);
        g.DrawPath(borderPen, path);

        // 迷你红樱桃 + 77 徽章矢量图标
        using var stemPen = new Pen(Color.FromArgb(74, 222, 128), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawBezier(stemPen, 22, 26, 23, 14, 30, 12, 34, 11);
        g.DrawBezier(stemPen, 35, 27, 36, 17, 35, 13, 34, 11);
        using var c1 = new SolidBrush(Color.FromArgb(239, 68, 68));
        using var c2 = new SolidBrush(Color.FromArgb(220, 38, 38));
        using var shine = new SolidBrush(Color.FromArgb(210, 255, 255, 255));
        g.FillEllipse(c1, 14, 22, 14, 14);
        g.FillEllipse(c2, 28, 23, 14, 14);
        g.FillEllipse(shine, 17, 25, 4, 4);
        g.FillEllipse(shine, 31, 26, 4, 4);

        using var font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        using var textBrush = new SolidBrush(Color.FromArgb(255, 236, 168));
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("水果机", font, textBrush, new RectangleF(2, 37, Width - 4, 16), sf);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>
/// 贴合游戏画面中央弹出的《幸运水果机》无边框 WebView2 浮层窗口。
/// </summary>
internal sealed class FruitOverlayForm : Form
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private readonly Func<string> getControlCenterUrl;
    private readonly Func<(string? Account, string? Token)> getAuth;
    private readonly HttpClient api;
    private readonly byte[] embeddedHtml;
    private readonly Func<string?> findWebViewLoader;
    private readonly Action onClosedByUser;
    private readonly WebView2 webView = new();

    private bool initialized;
    private string? previewOutDir;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool UserMoved { get; set; }
    internal bool IsPreviewMode => !string.IsNullOrWhiteSpace(previewOutDir);

    public FruitOverlayForm(
        Func<string> getControlCenterUrl,
        Func<(string? Account, string? Token)> getAuth,
        HttpClient api,
        byte[] embeddedHtml,
        Func<string?> findWebViewLoader,
        Action onClosedByUser)
    {
        this.getControlCenterUrl = getControlCenterUrl;
        this.getAuth = getAuth;
        this.api = api;
        this.embeddedHtml = embeddedHtml;
        this.findWebViewLoader = findWebViewLoader;
        this.onClosedByUser = onClosedByUser;

        Text = "幸运水果机";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(880, 610);
        BackColor = Color.FromArgb(12, 20, 32);

        webView.Dock = DockStyle.Fill;
        webView.DefaultBackgroundColor = Color.FromArgb(12, 20, 32);
        Controls.Add(webView);

        Shown += async (_, _) => await EnsureInitializedAsync();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (!IsPreviewMode) cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void StartPreviewCapture(string outDir)
    {
        previewOutDir = outDir;
    }

    public void TriggerRefresh()
    {
        if (initialized && webView.CoreWebView2 is not null)
        {
            try { webView.CoreWebView2.PostWebMessageAsJson("{\"type\":\"refresh\"}"); } catch { }
        }
    }

    private async Task EnsureInitializedAsync()
    {
        if (initialized) return;
        initialized = true;
        try
        {
            string? loaderDir = findWebViewLoader();
            if (!string.IsNullOrEmpty(loaderDir))
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderDir);

            string appLocal = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DNF95Launcher");
            string userData = Path.Combine(appLocal, "WebView2");
            string uiDir = Path.Combine(appLocal, "fruit_ui");
            Directory.CreateDirectory(userData);
            Directory.CreateDirectory(uiDir);
            File.WriteAllBytes(Path.Combine(uiDir, "fruit_machine.html"), embeddedHtml);

            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await webView.EnsureCoreWebView2Async(env);
            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            core.SetVirtualHostNameToFolderMapping("fruit.local", uiDir, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;

            if (IsPreviewMode)
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    "window.__fruitErrs=[];window.addEventListener('error',e=>window.__fruitErrs.push(e.message));window.addEventListener('unhandledrejection',e=>window.__fruitErrs.push(String(e.reason)));");
                bool done = false;
                core.NavigationCompleted += async (_, _) =>
                {
                    if (done) return;
                    done = true;
                    await CaptureFruitPreviewAsync(previewOutDir!);
                };
            }

            core.Navigate("https://fruit.local/fruit_machine.html");
        }
        catch (Exception ex)
        {
            if (IsPreviewMode)
            {
                Directory.CreateDirectory(previewOutDir!);
                File.WriteAllText(Path.Combine(previewOutDir!, "init_error.txt"), ex.ToString());
                Close();
            }
        }
    }

    private async Task CaptureFruitPreviewAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            await Task.Delay(1800);
            using (var f1 = File.Create(Path.Combine(outDir, "fruit_01_idle.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f1);

            await webView.CoreWebView2.ExecuteScriptAsync("window.__fruitTest?.setSkip(true); window.__fruitTest?.betSample();");
            await Task.Delay(500);
            using (var f2 = File.Create(Path.Combine(outDir, "fruit_02_bet.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f2);

            await webView.CoreWebView2.ExecuteScriptAsync("window.__fruitTest?.spinNow();");
            await Task.Delay(1600);
            await webView.CoreWebView2.ExecuteScriptAsync("window.__fruitTest?.openSettle();");
            await Task.Delay(500);
            using (var f3 = File.Create(Path.Combine(outDir, "fruit_03_settled.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f3);

            await webView.CoreWebView2.ExecuteScriptAsync("window.__fruitTest?.openRank();");
            await Task.Delay(900);
            using (var f4 = File.Create(Path.Combine(outDir, "fruit_04_rank.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f4);

            string errs = await webView.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__fruitErrs || [])");
            File.WriteAllText(Path.Combine(outDir, "console_errors.json"), errs);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outDir, "preview_error.txt"), ex.ToString());
        }
        finally
        {
            BeginInvoke(() => Application.Exit());
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            string action = root.TryGetProperty("action", out var actEl) ? (actEl.GetString() ?? "") : "";
            JsonElement data = root.TryGetProperty("data", out var dEl) ? dEl : default;

            object result = action switch
            {
                "drag_overlay" => HandleDrag(),
                "close_overlay" => HandleClose(),
                "fruit_state" => await ProxyPostPlayerAsync("/api/public/fruit/state", data),
                "fruit_spin" => await ProxyPostPlayerAsync("/api/public/fruit/spin", data),
                "fruit_leaderboard" => await ProxyGetLeaderboardAsync(data),
                _ => throw new InvalidOperationException("未知水果机指令: " + action)
            };
            SendResponse(id, true, result, null);
        }
        catch (Exception ex)
        {
            SendResponse(id, false, null, ex.Message);
        }
    }

    private object HandleDrag()
    {
        UserMoved = true;
        ReleaseCapture();
        _ = SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        return new { ok = true };
    }

    private object HandleClose()
    {
        onClosedByUser();
        return new { ok = true };
    }

    private async Task<object> ProxyPostPlayerAsync(string route, JsonElement data)
    {
        var (acct, tok) = getAuth();
        if (string.IsNullOrEmpty(acct) || string.IsNullOrEmpty(tok))
            throw new InvalidOperationException("请先在登录器中登录账号");

        var payload = new Dictionary<string, object?> { ["account"] = acct };
        if (data.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in data.EnumerateObject())
                payload[prop.Name] = JsonSerializer.Deserialize<object>(prop.Value.GetRawText());
        }

        string url = getControlCenterUrl().TrimEnd('/') + route;
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        req.Headers.Add("X-Player-Token", tok);
        using var resp = await api.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private async Task<object> ProxyGetLeaderboardAsync(JsonElement data)
    {
        string period = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("period", out var p) ? (p.GetString() ?? "today") : "today";
        string mode = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("mode", out var m) ? (m.GetString() ?? "win") : "win";
        int limit = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("limit", out var l) && l.TryGetInt32(out int lv) ? lv : 20;
        string url = $"{getControlCenterUrl().TrimEnd('/')}/api/public/fruit/leaderboard?period={Uri.EscapeDataString(period)}&mode={Uri.EscapeDataString(mode)}&limit={limit}";
        string body = await api.GetStringAsync(url);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body) ?? [];
    }

    private void SendResponse(string id, bool ok, object? data, string? error)
    {
        if (string.IsNullOrEmpty(id) || webView.CoreWebView2 is null) return;
        try
        {
            string json = JsonSerializer.Serialize(new { type = "response", id, ok, data, error }, LauncherConfig.Json);
            webView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }
}
