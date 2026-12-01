using System.Diagnostics;
using System.Drawing;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace PlayerLauncher;

public sealed class MainForm : Form
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int HK_DRAGON_BATTLE = 9501; // Alt+1
    private const int HK_DRAGON_RIDE = 9502;   // Alt+2
    private const int HK_DRAGON_DUNGEON = 9503;// Alt+3

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private readonly LauncherConfig cfg;
    private readonly ClientSyncService sync = new();
    private CancellationTokenSource? updateCts;

    private string? loggedAccount;
    private string? loggedCredential;
    private string? loggedPlayerToken;
    private string currentGameIp = "114.66.24.121";
    private int currentChannelPort = 23100;
    private readonly System.Windows.Forms.Timer hotkeyFocusTimer = new() { Interval = 250 };
    private bool hotkeysRegistered;
    private long lastHotkeyTick;

    // UI Controls
    private readonly Label lblServerTitle = new();
    private readonly Label lblServerStatus = new();
    private readonly TextBox txtApiUrl = new();
    private readonly TextBox txtClientDir = new();

    private readonly TextBox txtAccount = new();
    private readonly TextBox txtPassword = new();
    private readonly CheckBox chkRemember = new();
    private readonly TextBox txtRegAcc = new();
    private readonly TextBox txtRegPwd = new();
    private readonly TextBox txtRegPwd2 = new();
    private readonly TextBox txtRegInvite = new();
    private readonly Label lblAuthHint = new();

    private readonly RadioButton rbNative = new();
    private readonly RadioButton rbWide = new();
    private readonly ComboBox cboSwordman = new();
    private readonly ComboBox cboFighter = new();
    private readonly CheckBox chkDisplayCompat = new();
    private readonly CheckBox chkMulti = new();
    private readonly CheckBox chkGameNative = new();
    private readonly CheckBox chkAutoFire = new();

    private readonly RichTextBox rtbNotices = new();
    private readonly ProgressBar prgUpdate = new();
    private readonly Label lblProgress = new();
    private readonly Button btnLaunch = new();
    private readonly Button btnUpdate = new();

    private readonly ToolTip tips = new();

    public MainForm()
    {
        cfg = LauncherConfig.Load();
        Text = "轮回 95 融合服 — 官方玩家登录器";
        AutoScaleMode = AutoScaleMode.Font;
        Size = new Size(960, 610);
        MinimumSize = new Size(920, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(14, 18, 26);
        ForeColor = Color.FromArgb(230, 237, 243);
        Font = new Font("Microsoft YaHei UI", 9.5f);

        BuildUi();
        LoadConfigToUi();
        hotkeyFocusTimer.Tick += (_, _) => SyncDragonHotkeysWithGameFocus();
        hotkeyFocusTimer.Start();
        FormClosing += (_, _) => { hotkeyFocusTimer.Stop(); SetDragonHotkeys(false); };
        Shown += async (_, _) => await RefreshServerInfoAsync();
    }

    private void BuildUi()
    {
        var bgPanel = Color.FromArgb(21, 28, 39);

        // Top Header
        var header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = bgPanel, Padding = new Padding(16, 10, 16, 10) };
        lblServerTitle.Text = "轮回 95 融合服";
        lblServerTitle.Font = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold);
        lblServerTitle.AutoSize = true;
        lblServerTitle.Location = new Point(16, 15);

        lblServerStatus.Text = "正在连接服务器…";
        lblServerStatus.ForeColor = Color.FromArgb(250, 204, 21);
        lblServerStatus.AutoSize = false;
        lblServerStatus.AutoEllipsis = true;
        lblServerStatus.Location = new Point(210, 21);
        lblServerStatus.Size = new Size(265, 24);

        var lblUrl = new Label { Text = "线路地址:", AutoSize = true, Location = new Point(492, 21), ForeColor = Color.FromArgb(148, 163, 184) };
        txtApiUrl.Location = new Point(564, 17);
        txtApiUrl.Width = 260;
        StyleInput(txtApiUrl);

        var btnPing = MakeBtn("刷新状态", 834, 15, 96, 29, Color.FromArgb(51, 65, 85));
        btnPing.Click += async (_, _) =>
        {
            cfg.ControlCenterUrl = txtApiUrl.Text.Trim();
            cfg.Save();
            await RefreshServerInfoAsync();
        };
        header.Controls.AddRange([lblServerTitle, lblServerStatus, lblUrl, txtApiUrl, btnPing]);
        Controls.Add(header);

        // Main Split Body
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
        Controls.Add(body);
        body.BringToFront();

        // LEFT: Clean Auth + In-Game Command Guide (no GM/welfare buttons here!)
        var leftCol = new Panel { Location = new Point(14, 10), Size = new Size(375, 420), BackColor = bgPanel };
        body.Controls.Add(leftCol);

        var tabs = new TabControl { Location = new Point(10, 10), Size = new Size(355, 225) };
        var tabLogin = new TabPage("账号登录") { BackColor = bgPanel, ForeColor = ForeColor, Padding = new Padding(10) };
        var tabReg = new TabPage("注册账号") { BackColor = bgPanel, ForeColor = ForeColor, Padding = new Padding(10) };
        tabs.TabPages.AddRange([tabLogin, tabReg]);
        leftCol.Controls.Add(tabs);

        // Login Tab
        tabLogin.Controls.Add(new Label { Text = "游戏账号", Location = new Point(12, 20), AutoSize = true });
        txtAccount.Location = new Point(92, 16); txtAccount.Width = 232; StyleInput(txtAccount);
        tabLogin.Controls.Add(txtAccount);

        tabLogin.Controls.Add(new Label { Text = "登录密码", Location = new Point(12, 60), AutoSize = true });
        txtPassword.Location = new Point(92, 56); txtPassword.Width = 232; txtPassword.UseSystemPasswordChar = true; StyleInput(txtPassword);
        tabLogin.Controls.Add(txtPassword);

        chkRemember.Text = "记住账号"; chkRemember.Location = new Point(92, 96); chkRemember.AutoSize = true;
        tabLogin.Controls.Add(chkRemember);

        lblAuthHint.Text = "输入账号密码后点击右下角「启动游戏」即可直连进入";
        lblAuthHint.ForeColor = Color.FromArgb(148, 163, 184);
        lblAuthHint.Font = new Font("Microsoft YaHei UI", 8.5f);
        lblAuthHint.Location = new Point(12, 134);
        lblAuthHint.Size = new Size(320, 42);
        tabLogin.Controls.Add(lblAuthHint);

        // Register Tab
        tabReg.Controls.Add(new Label { Text = "新账号", Location = new Point(12, 14), AutoSize = true });
        txtRegAcc.Location = new Point(84, 10); txtRegAcc.Width = 240; StyleInput(txtRegAcc);
        tabReg.Controls.Add(txtRegAcc);

        tabReg.Controls.Add(new Label { Text = "密码", Location = new Point(12, 50), AutoSize = true });
        txtRegPwd.Location = new Point(84, 46); txtRegPwd.Width = 114; txtRegPwd.UseSystemPasswordChar = true; StyleInput(txtRegPwd);
        txtRegPwd2.Location = new Point(206, 46); txtRegPwd2.Width = 118; txtRegPwd2.UseSystemPasswordChar = true; txtRegPwd2.PlaceholderText = "确认密码"; StyleInput(txtRegPwd2);
        tabReg.Controls.AddRange([txtRegPwd, txtRegPwd2]);

        tabReg.Controls.Add(new Label { Text = "邀请码", Location = new Point(12, 86), AutoSize = true });
        txtRegInvite.Location = new Point(84, 82); txtRegInvite.Width = 240; txtRegInvite.PlaceholderText = "开放注册时可留空"; StyleInput(txtRegInvite);
        tabReg.Controls.Add(txtRegInvite);

        var btnDoReg = MakeBtn("立即注册账号", 84, 126, 240, 36, Color.FromArgb(22, 163, 74));
        btnDoReg.Click += async (_, _) => await PerformRegisterAsync(tabs);
        tabReg.Controls.Add(btnDoReg);

        // Clean In-Game Command & Dragon Robe Hotkey Tip Card (all rules/welfare configured strictly in GM Backend)
        var grpTips = new GroupBox
        {
            Text = "龙袍热键（保持登录器开启）与游戏内指令",
            Location = new Point(10, 246),
            Size = new Size(355, 162),
            ForeColor = Color.FromArgb(147, 197, 253)
        };
        leftCol.Controls.Add(grpTips);

        var lblTips = new Label
        {
            Location = new Point(12, 24),
            Size = new Size(332, 130),
            ForeColor = Color.FromArgb(203, 213, 225),
            Font = new Font("Microsoft YaHei UI", 8.6f),
            Text =
                "•  Alt+2 或 /骑乘  — 龙袍 1~4 期城镇神兽骑乘/变形\n" +
                "•  Alt+1 或 /变身  — 切换龙袍(战斗)全套外观形态\n" +
                "•  Alt+3 或 /副本变身 — 进图自动战斗形态开关\n" +
                "•  /龙袍            — 查看当前穿戴龙袍与特效状态\n" +
                "•  /cdk 码 / /特权 / /新手礼 — 兑换礼包与每日福利\n" +
                "•  /深渊榜 / /战力榜 / #战力 — 查看榜单与战力"
        };
        grpTips.Controls.Add(lblTips);

        // RIGHT: Announcements + Client Display & Built-in Module Settings
        var rightCol = new Panel { Location = new Point(402, 10), Size = new Size(526, 420), BackColor = bgPanel };
        body.Controls.Add(rightCol);

        rightCol.Controls.Add(new Label { Text = "服务器最新公告", Location = new Point(12, 10), AutoSize = true, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold) });
        rtbNotices.Location = new Point(12, 36); rtbNotices.Size = new Size(502, 164);
        rtbNotices.ReadOnly = true; rtbNotices.BorderStyle = BorderStyle.FixedSingle;
        rtbNotices.BackColor = Color.FromArgb(11, 15, 20); rtbNotices.ForeColor = ForeColor;
        rightCol.Controls.Add(rtbNotices);

        var grpCfg = new GroupBox { Text = "95JP 客户端显示与内置插件配置（启动前自动同步）", Location = new Point(12, 210), Size = new Size(502, 198), ForeColor = Color.FromArgb(147, 197, 253) };
        rightCol.Controls.Add(grpCfg);

        grpCfg.Controls.Add(new Label { Text = "客户端目录", Location = new Point(10, 30), AutoSize = true, ForeColor = ForeColor });
        txtClientDir.Location = new Point(92, 26); txtClientDir.Width = 314; StyleInput(txtClientDir);
        var btnBrowse = MakeBtn("选择…", 414, 25, 76, 28, Color.FromArgb(51, 65, 85));
        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择包含 ARAD.exe 的 95JP 客户端根目录" };
            if (dlg.ShowDialog() == DialogResult.OK) { txtClientDir.Text = dlg.SelectedPath; SaveUiToConfig(); }
        };
        grpCfg.Controls.AddRange([txtClientDir, btnBrowse]);

        grpCfg.Controls.Add(new Label { Text = "显示比例", Location = new Point(10, 68), AutoSize = true, ForeColor = ForeColor });
        rbNative.Text = "经典原生 4:3 (native)"; rbNative.Location = new Point(92, 66); rbNative.AutoSize = true; rbNative.ForeColor = ForeColor;
        rbWide.Text = "真宽屏 16:9 (wide)"; rbWide.Location = new Point(280, 66); rbWide.AutoSize = true; rbWide.ForeColor = ForeColor;
        grpCfg.Controls.AddRange([rbNative, rbWide]);

        grpCfg.Controls.Add(new Label { Text = "男鬼剑模型", Location = new Point(10, 104), AutoSize = true, ForeColor = ForeColor });
        cboSwordman.Location = new Point(92, 100); cboSwordman.Width = 140; cboSwordman.DropDownStyle = ComboBoxStyle.DropDownList; StyleCombo(cboSwordman);
        cboSwordman.Items.AddRange(["original (原版)", "modern (新模型)"]);

        grpCfg.Controls.Add(new Label { Text = "女格斗模型", Location = new Point(252, 104), AutoSize = true, ForeColor = ForeColor });
        cboFighter.Location = new Point(336, 100); cboFighter.Width = 154; cboFighter.DropDownStyle = ComboBoxStyle.DropDownList; StyleCombo(cboFighter);
        cboFighter.Items.AddRange(["original (原版)", "modern (新模型)"]);
        grpCfg.Controls.AddRange([cboSwordman, cboFighter]);

        chkDisplayCompat.Text = "DisplayCompat(宽屏/模型)"; chkDisplayCompat.Location = new Point(12, 138); chkDisplayCompat.AutoSize = true; chkDisplayCompat.ForeColor = ForeColor;
        chkMulti.Text = "MultiInstance(多开)"; chkMulti.Location = new Point(252, 138); chkMulti.AutoSize = true; chkMulti.ForeColor = ForeColor;
        chkGameNative.Text = "GameNative(95内置助手)"; chkGameNative.Location = new Point(12, 166); chkGameNative.AutoSize = true; chkGameNative.ForeColor = ForeColor;
        chkAutoFire.Text = "AutoFire(原生连发)"; chkAutoFire.Location = new Point(252, 166); chkAutoFire.AutoSize = true; chkAutoFire.ForeColor = ForeColor;
        grpCfg.Controls.AddRange([chkDisplayCompat, chkMulti, chkGameNative, chkAutoFire]);

        // BOTTOM BAR: 6-Way Updater + Launch Button
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 80, BackColor = bgPanel, Padding = new Padding(16, 10, 16, 10) };
        lblProgress.Text = "就绪（支持 6 路并发增量更新 Script.pvf 与 NPK 补丁）";
        lblProgress.Location = new Point(16, 12); lblProgress.Size = new Size(595, 20); lblProgress.ForeColor = Color.FromArgb(148, 163, 184);
        prgUpdate.Location = new Point(16, 38); prgUpdate.Size = new Size(595, 24);

        btnUpdate.Text = "6路检查更新"; btnUpdate.Location = new Point(626, 16); btnUpdate.Size = new Size(132, 46);
        StyleBtn(btnUpdate, Color.FromArgb(51, 65, 85));
        btnUpdate.Click += async (_, _) => await RunPatchUpdateAsync();

        btnLaunch.Text = "启动游戏"; btnLaunch.Location = new Point(770, 16); btnLaunch.Size = new Size(158, 46);
        btnLaunch.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
        StyleBtn(btnLaunch, Color.FromArgb(37, 99, 235));
        btnLaunch.Click += async (_, _) => await LaunchGameFlowAsync();

        footer.Controls.AddRange([lblProgress, prgUpdate, btnUpdate, btnLaunch]);
        Controls.Add(footer);
    }

    private void StyleInput(TextBox tb)
    {
        tb.BackColor = Color.FromArgb(11, 15, 20);
        tb.ForeColor = ForeColor;
        tb.BorderStyle = BorderStyle.FixedSingle;
    }

    private void StyleCombo(ComboBox cb)
    {
        cb.BackColor = Color.FromArgb(11, 15, 20);
        cb.ForeColor = ForeColor;
        cb.FlatStyle = FlatStyle.Flat;
    }

    private static Button MakeBtn(string text, int x, int y, int w, int h, Color bg)
    {
        var b = new Button { Text = text, Location = new Point(x, y), Size = new Size(w, h) };
        StyleBtn(b, bg);
        return b;
    }

    private static void StyleBtn(Button b, Color bg)
    {
        b.BackColor = bg;
        b.ForeColor = Color.White;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.Cursor = Cursors.Hand;
    }

    private void LoadConfigToUi()
    {
        txtApiUrl.Text = cfg.ControlCenterUrl;
        txtClientDir.Text = cfg.ClientDirectory;
        chkRemember.Checked = cfg.RememberAccount;
        if (cfg.RememberAccount) txtAccount.Text = cfg.LastAccount;
        rbWide.Checked = cfg.TrueWidescreen;
        rbNative.Checked = !cfg.TrueWidescreen;
        cboSwordman.SelectedIndex = cfg.SwordmanModel is "modern" or "new" ? 1 : 0;
        cboFighter.SelectedIndex = cfg.FighterModel is "modern" or "new" ? 1 : 0;
        chkDisplayCompat.Checked = cfg.EnableDisplayCompat;
        chkMulti.Checked = cfg.EnableMultiInstance;
        chkGameNative.Checked = cfg.EnableGameNative;
        chkAutoFire.Checked = cfg.EnableAutoFire;
    }

    private void SaveUiToConfig()
    {
        cfg.ControlCenterUrl = txtApiUrl.Text.Trim();
        cfg.ClientDirectory = txtClientDir.Text.Trim();
        cfg.RememberAccount = chkRemember.Checked;
        cfg.LastAccount = cfg.RememberAccount ? txtAccount.Text.Trim() : "";
        cfg.TrueWidescreen = rbWide.Checked;
        cfg.SwordmanModel = cboSwordman.SelectedIndex == 1 ? "modern" : "original";
        cfg.FighterModel = cboFighter.SelectedIndex == 1 ? "modern" : "original";
        cfg.EnableDisplayCompat = chkDisplayCompat.Checked;
        cfg.EnableMultiInstance = chkMulti.Checked;
        cfg.EnableGameNative = chkGameNative.Checked;
        cfg.EnableAutoFire = chkAutoFire.Checked;
        cfg.Save();
    }

    private async Task RefreshServerInfoAsync()
    {
        try
        {
            string url = txtApiUrl.Text.Trim().TrimEnd('/') + "/api/public/server-info";
            using var doc = await sync.Api.GetFromJsonAsync<JsonDocument>(url);
            if (doc is null) return;
            var r = doc.RootElement;
            lblServerTitle.Text = r.GetProperty("serverName").GetString() ?? "轮回 95融合服";
            bool online = r.GetProperty("online").GetBoolean();
            int count = r.GetProperty("onlinePlayers").GetInt32();
            currentGameIp = r.GetProperty("gameIp").GetString() ?? "114.66.24.121";
            currentChannelPort = r.GetProperty("channelPort").GetInt32();
            lblServerStatus.Text = online ? $"● 服务器在线（当前 {count} 人）" : "● 服务器维护中";
            lblServerStatus.ForeColor = online ? Color.FromArgb(74, 222, 128) : Color.FromArgb(248, 113, 113);

            rtbNotices.Clear();
            if (r.TryGetProperty("notices", out var notices) && notices.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in notices.EnumerateArray())
                {
                    string title = n.GetProperty("title").GetString() ?? "";
                    string content = n.GetProperty("content").GetString() ?? "";
                    rtbNotices.AppendText($"【{title}】\n{content}\n\n");
                }
            }
        }
        catch (Exception ex)
        {
            lblServerStatus.Text = "● 无法连接服务器（请检查线路地址）";
            lblServerStatus.ForeColor = Color.FromArgb(248, 113, 113);
            tips.SetToolTip(lblServerStatus, ex.Message);
            lblProgress.Text = "连接服务器失败: " + ex.Message;
        }
    }

    private async Task PerformRegisterAsync(TabControl tabs)
    {
        if (txtRegPwd.Text != txtRegPwd2.Text)
        {
            MessageBox.Show("两次输入的密码不一致。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        SaveUiToConfig();
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/register";
            using var resp = await sync.Api.PostAsJsonAsync(url, new
            {
                account = txtRegAcc.Text.Trim(),
                password = txtRegPwd.Text,
                inviteCode = txtRegInvite.Text.Trim()
            });
            var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
            bool ok = doc?.RootElement.TryGetProperty("ok", out var p) == true && p.GetBoolean();
            if (!ok)
            {
                string err = doc?.RootElement.TryGetProperty("error", out var e) == true ? (e.GetString() ?? "注册失败") : "注册失败";
                MessageBox.Show(err, "注册失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            string msg = doc!.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? "注册成功！") : "注册成功！";
            MessageBox.Show(msg + "\n\n进游戏创建角色后，在聊天框输入 /新手礼 即可领取注册福利！", "注册成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            txtAccount.Text = txtRegAcc.Text.Trim();
            txtPassword.Text = txtRegPwd.Text;
            tabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("请求失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task<bool> PerformLoginAsync()
    {
        SaveUiToConfig();
        string acc = txtAccount.Text.Trim();
        string pwd = txtPassword.Text;
        if (string.IsNullOrEmpty(acc) || string.IsNullOrEmpty(pwd))
        {
            MessageBox.Show("请输入账号和密码。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/login";
            using var resp = await sync.Api.PostAsJsonAsync(url, new { account = acc, password = pwd });
            var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
            bool ok = doc?.RootElement.TryGetProperty("ok", out var p) == true && p.GetBoolean();
            if (!ok)
            {
                string err = doc?.RootElement.TryGetProperty("error", out var e) == true ? (e.GetString() ?? "登录失败") : "登录失败";
                MessageBox.Show(err, "登录失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            var root = doc!.RootElement;
            loggedAccount = root.GetProperty("account").GetString();
            loggedCredential = root.GetProperty("credential").GetString();
            loggedPlayerToken = root.TryGetProperty("playerToken", out var pt) ? pt.GetString() : null;
            currentGameIp = root.GetProperty("gameIp").GetString() ?? currentGameIp;
            currentChannelPort = root.GetProperty("channelPort").GetInt32();
            lblAuthHint.Text = $"已验证账号：{loggedAccount}（龙袍热键 Alt+1/2/3 已就绪）";
            lblAuthHint.ForeColor = Color.FromArgb(74, 222, 128);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("连接服务器失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private async Task<bool> RunPatchUpdateAsync()
    {
        SaveUiToConfig();
        if (string.IsNullOrWhiteSpace(cfg.ClientDirectory) || !Directory.Exists(cfg.ClientDirectory))
        {
            MessageBox.Show("请先选择有效的 95JP 客户端目录。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        btnUpdate.Enabled = false;
        btnLaunch.Enabled = false;
        updateCts?.Cancel();
        updateCts = new CancellationTokenSource();
        try
        {
            var (updated, skipped) = await sync.SyncPatchesAsync(
                cfg,
                status => BeginInvoke(() => lblProgress.Text = status),
                (pct, msg) => BeginInvoke(() =>
                {
                    prgUpdate.Value = Math.Clamp(pct, 0, 100);
                    lblProgress.Text = msg;
                }),
                updateCts.Token);
            lblProgress.Text = $"补丁检查完成：更新 {updated} 项，已是最新 {skipped} 项。";
            prgUpdate.Value = 100;
            return true;
        }
        catch (Exception ex)
        {
            lblProgress.Text = "更新失败: " + ex.Message;
            MessageBox.Show("客户端补丁更新失败: " + ex.Message, "更新失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            btnUpdate.Enabled = true;
            btnLaunch.Enabled = true;
        }
    }

    private async Task LaunchGameFlowAsync()
    {
        SaveUiToConfig();
        if (string.IsNullOrWhiteSpace(cfg.ClientDirectory) || !File.Exists(Path.Combine(cfg.ClientDirectory, "ARAD.exe")))
        {
            MessageBox.Show("客户端目录无效，未找到 ARAD.exe！请点击「选择…」指定 95JP 客户端目录。", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (!await PerformLoginAsync()) return;
        if (!await RunPatchUpdateAsync()) return;

        try
        {
            string profileId = ClientSyncService.ApplyClientSettings(cfg, currentGameIp, currentChannelPort);
            ClientSyncService.LaunchArad(cfg, currentGameIp, currentChannelPort, loggedAccount!, loggedCredential!, profileId);
            lblProgress.Text = $"已拉起 ARAD.exe（账号 {loggedAccount}；保持登录器在后台可使用 Alt+1/2/3 龙袍热键）";
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动 ARAD.exe 失败: " + ex.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SyncDragonHotkeysWithGameFocus()
    {
        if (string.IsNullOrEmpty(loggedAccount) || string.IsNullOrEmpty(loggedPlayerToken) || !IsHandleCreated)
        {
            SetDragonHotkeys(false);
            return;
        }
        bool aradFocused = IsAradForeground();
        SetDragonHotkeys(aradFocused);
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
                BeginInvoke(() => lblProgress.Text = "[龙袍热键] " + msg);
            }
        }
        catch { }
    }
}
