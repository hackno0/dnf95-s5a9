using System.Drawing;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Forms;

namespace PlayerLauncher;

public sealed class MainForm : Form
{
    private readonly LauncherConfig cfg;
    private readonly ClientSyncService sync = new();
    private CancellationTokenSource? updateCts;

    private string? loggedAccount;
    private string? loggedCredential;
    private string? loggedPlayerToken;
    private string currentGameIp = "127.0.0.1";
    private int currentChannelPort = 23100;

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

    private readonly ComboBox cboCharacter = new();
    private readonly TextBox txtCdkCode = new();
    private readonly Button btnRedeemCdk = new();
    private readonly Button btnClaimPriv = new();
    private readonly Button btnClaimRegBonus = new();
    private readonly Button btnAbyssRank = new();
    private readonly Label lblWelfareStatus = new();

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

    public MainForm()
    {
        cfg = LauncherConfig.Load();
        Text = "DNF 95 融合服 — 官方玩家登录器";
        Size = new Size(920, 620);
        MinimumSize = new Size(880, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(16, 20, 27);
        ForeColor = Color.FromArgb(230, 237, 243);
        Font = new Font("Microsoft YaHei UI", 9.5f);

        BuildUi();
        LoadConfigToUi();
        Shown += async (_, _) => await RefreshServerInfoAsync();
    }

    private void BuildUi()
    {
        var bgPanel = Color.FromArgb(24, 30, 40);
        var borderCol = Color.FromArgb(46, 56, 74);

        // Top Header
        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = bgPanel, Padding = new Padding(16, 10, 16, 10) };
        lblServerTitle.Text = "轮回 95 融合服";
        lblServerTitle.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
        lblServerTitle.AutoSize = true;
        lblServerTitle.Location = new Point(16, 14);

        lblServerStatus.Text = "正在连接服务器…";
        lblServerStatus.ForeColor = Color.FromArgb(250, 204, 21);
        lblServerStatus.AutoSize = true;
        lblServerStatus.Location = new Point(220, 22);

        var lblUrl = new Label { Text = "管理中心:", AutoSize = true, Location = new Point(470, 22), ForeColor = Color.FromArgb(148, 163, 184) };
        txtApiUrl.Location = new Point(540, 18);
        txtApiUrl.Width = 240;
        StyleInput(txtApiUrl);

        var btnPing = MakeBtn("刷新状态", 790, 16, 95, 29, Color.FromArgb(51, 65, 85));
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

        // LEFT: Auth + Welfare
        var leftCol = new Panel { Location = new Point(14, 10), Size = new Size(360, 420), BackColor = bgPanel };
        body.Controls.Add(leftCol);

        var tabs = new TabControl { Location = new Point(10, 10), Size = new Size(340, 200) };
        var tabLogin = new TabPage("账号登录") { BackColor = bgPanel, ForeColor = ForeColor, Padding = new Padding(10) };
        var tabReg = new TabPage("注册账号") { BackColor = bgPanel, ForeColor = ForeColor, Padding = new Padding(10) };
        tabs.TabPages.AddRange([tabLogin, tabReg]);
        leftCol.Controls.Add(tabs);

        // Login Tab
        tabLogin.Controls.Add(new Label { Text = "游戏账号", Location = new Point(12, 16), AutoSize = true });
        txtAccount.Location = new Point(88, 12); txtAccount.Width = 220; StyleInput(txtAccount);
        tabLogin.Controls.Add(txtAccount);

        tabLogin.Controls.Add(new Label { Text = "登录密码", Location = new Point(12, 54), AutoSize = true });
        txtPassword.Location = new Point(88, 50); txtPassword.Width = 220; txtPassword.UseSystemPasswordChar = true; StyleInput(txtPassword);
        tabLogin.Controls.Add(txtPassword);

        chkRemember.Text = "记住账号"; chkRemember.Location = new Point(88, 86); chkRemember.AutoSize = true;
        tabLogin.Controls.Add(chkRemember);

        var btnLoginOnly = MakeBtn("验证账号（同步福利/角色）", 88, 118, 220, 32, Color.FromArgb(37, 99, 235));
        btnLoginOnly.Click += async (_, _) => await PerformLoginAsync(launchAfter: false);
        tabLogin.Controls.Add(btnLoginOnly);

        // Register Tab
        tabReg.Controls.Add(new Label { Text = "新账号", Location = new Point(12, 12), AutoSize = true });
        txtRegAcc.Location = new Point(82, 8); txtRegAcc.Width = 228; StyleInput(txtRegAcc);
        tabReg.Controls.Add(txtRegAcc);

        tabReg.Controls.Add(new Label { Text = "密码", Location = new Point(12, 42), AutoSize = true });
        txtRegPwd.Location = new Point(82, 38); txtRegPwd.Width = 108; txtRegPwd.UseSystemPasswordChar = true; StyleInput(txtRegPwd);
        txtRegPwd2.Location = new Point(198, 38); txtRegPwd2.Width = 112; txtRegPwd2.UseSystemPasswordChar = true; txtRegPwd2.PlaceholderText = "确认密码"; StyleInput(txtRegPwd2);
        tabReg.Controls.AddRange([txtRegPwd, txtRegPwd2]);

        tabReg.Controls.Add(new Label { Text = "邀请码", Location = new Point(12, 74), AutoSize = true });
        txtRegInvite.Location = new Point(82, 70); txtRegInvite.Width = 228; txtRegInvite.PlaceholderText = "开放注册时可留空"; StyleInput(txtRegInvite);
        tabReg.Controls.Add(txtRegInvite);

        var btnDoReg = MakeBtn("立即注册（送1000点券新手礼）", 82, 108, 228, 34, Color.FromArgb(22, 163, 74));
        btnDoReg.Click += async (_, _) => await PerformRegisterAsync(tabs);
        tabReg.Controls.Add(btnDoReg);

        // Welfare Panel (CDK / Privilege / Register Bonus / Abyss)
        var grpWel = new GroupBox { Text = "玩家福利 · CDK / 口令码 / 特权 / 榜单", Location = new Point(10, 218), Size = new Size(340, 192), ForeColor = Color.FromArgb(147, 197, 253) };
        leftCol.Controls.Add(grpWel);

        grpWel.Controls.Add(new Label { Text = "领取角色", Location = new Point(10, 28), AutoSize = true, ForeColor = ForeColor });
        cboCharacter.Location = new Point(78, 24); cboCharacter.Width = 246; cboCharacter.DropDownStyle = ComboBoxStyle.DropDownList;
        grpWel.Controls.Add(cboCharacter);

        txtCdkCode.Location = new Point(10, 58); txtCdkCode.Width = 210; txtCdkCode.PlaceholderText = "输入 CDK 或全服口令码"; StyleInput(txtCdkCode);
        btnRedeemCdk.Text = "兑换"; btnRedeemCdk.Location = new Point(226, 56); btnRedeemCdk.Size = new Size(98, 28); StyleBtn(btnRedeemCdk, Color.FromArgb(217, 119, 6));
        btnRedeemCdk.Click += async (_, _) => await RedeemCdkAsync();
        grpWel.Controls.AddRange([txtCdkCode, btnRedeemCdk]);

        btnClaimPriv.Text = "领特权每日福利"; btnClaimPriv.Location = new Point(10, 94); btnClaimPriv.Size = new Size(152, 30); StyleBtn(btnClaimPriv, Color.FromArgb(147, 51, 234));
        btnClaimPriv.Click += async (_, _) => await ClaimEndpointAsync("/api/public/privilege/claim");

        btnClaimRegBonus.Text = "领注册1000点券"; btnClaimRegBonus.Location = new Point(170, 94); btnClaimRegBonus.Size = new Size(154, 30); StyleBtn(btnClaimRegBonus, Color.FromArgb(22, 163, 74));
        btnClaimRegBonus.Click += async (_, _) => await ClaimEndpointAsync("/api/public/register-bonus/claim");

        btnAbyssRank.Text = "查看本周深渊史诗排行榜"; btnAbyssRank.Location = new Point(10, 130); btnAbyssRank.Size = new Size(314, 28); StyleBtn(btnAbyssRank, Color.FromArgb(51, 65, 85));
        btnAbyssRank.Click += async (_, _) => await ShowAbyssRankingAsync();

        lblWelfareStatus.Location = new Point(10, 164); lblWelfareStatus.Size = new Size(316, 22); lblWelfareStatus.ForeColor = Color.FromArgb(148, 163, 184);
        lblWelfareStatus.Text = "请先登录账号加载角色列表";
        grpWel.Controls.AddRange([btnClaimPriv, btnClaimRegBonus, btnAbyssRank, lblWelfareStatus]);

        // RIGHT: Announcements + Client Settings
        var rightCol = new Panel { Location = new Point(386, 10), Size = new Size(494, 420), BackColor = bgPanel };
        body.Controls.Add(rightCol);

        rightCol.Controls.Add(new Label { Text = "服务器最新公告", Location = new Point(12, 10), AutoSize = true, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold) });
        rtbNotices.Location = new Point(12, 36); rtbNotices.Size = new Size(470, 165);
        rtbNotices.ReadOnly = true; rtbNotices.BorderStyle = BorderStyle.FixedSingle;
        rtbNotices.BackColor = Color.FromArgb(11, 15, 20); rtbNotices.ForeColor = ForeColor;
        rightCol.Controls.Add(rtbNotices);

        var grpCfg = new GroupBox { Text = "95JP 客户端显示与内置插件配置（启动前自动同步 INI）", Location = new Point(12, 210), Size = new Size(470, 198), ForeColor = Color.FromArgb(147, 197, 253) };
        rightCol.Controls.Add(grpCfg);

        grpCfg.Controls.Add(new Label { Text = "客户端目录", Location = new Point(10, 28), AutoSize = true, ForeColor = ForeColor });
        txtClientDir.Location = new Point(88, 24); txtClientDir.Width = 290; StyleInput(txtClientDir);
        var btnBrowse = MakeBtn("选择…", 384, 23, 74, 27, Color.FromArgb(51, 65, 85));
        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择包含 ARAD.exe 的 95JP 客户端根目录" };
            if (dlg.ShowDialog() == DialogResult.OK) { txtClientDir.Text = dlg.SelectedPath; SaveUiToConfig(); }
        };
        grpCfg.Controls.AddRange([txtClientDir, btnBrowse]);

        grpCfg.Controls.Add(new Label { Text = "显示比例", Location = new Point(10, 66), AutoSize = true, ForeColor = ForeColor });
        rbNative.Text = "经典原生 4:3 (native)"; rbNative.Location = new Point(88, 64); rbNative.AutoSize = true; rbNative.ForeColor = ForeColor;
        rbWide.Text = "真宽屏 16:9 (wide)"; rbWide.Location = new Point(260, 64); rbWide.AutoSize = true; rbWide.ForeColor = ForeColor;
        grpCfg.Controls.AddRange([rbNative, rbWide]);

        grpCfg.Controls.Add(new Label { Text = "男鬼剑模型", Location = new Point(10, 100), AutoSize = true, ForeColor = ForeColor });
        cboSwordman.Location = new Point(88, 96); cboSwordman.Width = 120; cboSwordman.DropDownStyle = ComboBoxStyle.DropDownList;
        cboSwordman.Items.AddRange(["original (原版)", "new (新模型)"]);

        grpCfg.Controls.Add(new Label { Text = "女格斗模型", Location = new Point(230, 100), AutoSize = true, ForeColor = ForeColor });
        cboFighter.Location = new Point(310, 96); cboFighter.Width = 148; cboFighter.DropDownStyle = ComboBoxStyle.DropDownList;
        cboFighter.Items.AddRange(["original (原版)", "new (新模型)"]);
        grpCfg.Controls.AddRange([cboSwordman, cboFighter]);

        chkDisplayCompat.Text = "DisplayCompat(宽屏/模型)"; chkDisplayCompat.Location = new Point(12, 134); chkDisplayCompat.AutoSize = true; chkDisplayCompat.ForeColor = ForeColor;
        chkMulti.Text = "MultiInstance(多开)"; chkMulti.Location = new Point(215, 134); chkMulti.AutoSize = true; chkMulti.ForeColor = ForeColor;
        chkGameNative.Text = "GameNative(95内置助手)"; chkGameNative.Location = new Point(12, 164); chkGameNative.AutoSize = true; chkGameNative.ForeColor = ForeColor;
        chkAutoFire.Text = "AutoFire(原生连发)"; chkAutoFire.Location = new Point(215, 164); chkAutoFire.AutoSize = true; chkAutoFire.ForeColor = ForeColor;
        grpCfg.Controls.AddRange([chkDisplayCompat, chkMulti, chkGameNative, chkAutoFire]);

        // BOTTOM BAR: 6-Way Updater + Launch Button
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 82, BackColor = bgPanel, Padding = new Padding(16, 10, 16, 10) };
        lblProgress.Text = "就绪（支持 6 路并发增量更新 Script.pvf 与 NPK 补丁）";
        lblProgress.Location = new Point(16, 12); lblProgress.Size = new Size(560, 20); lblProgress.ForeColor = Color.FromArgb(148, 163, 184);
        prgUpdate.Location = new Point(16, 38); prgUpdate.Size = new Size(560, 26);

        btnUpdate.Text = "6路检查更新"; btnUpdate.Location = new Point(592, 18); btnUpdate.Size = new Size(120, 46);
        StyleBtn(btnUpdate, Color.FromArgb(51, 65, 85));
        btnUpdate.Click += async (_, _) => await RunPatchUpdateAsync();

        btnLaunch.Text = "启动游戏"; btnLaunch.Location = new Point(724, 18); btnLaunch.Size = new Size(160, 46);
        btnLaunch.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
        StyleBtn(btnLaunch, Color.FromArgb(37, 99, 235));
        btnLaunch.Click += async (_, _) => await LaunchGameFlowAsync();

        footer.Controls.AddRange([lblProgress, prgUpdate, btnUpdate, btnLaunch]);
        Controls.Add(footer);
        _ = borderCol;
    }

    private void StyleInput(TextBox tb)
    {
        tb.BackColor = Color.FromArgb(11, 15, 20);
        tb.ForeColor = ForeColor;
        tb.BorderStyle = BorderStyle.FixedSingle;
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
        cboSwordman.SelectedIndex = cfg.SwordmanModel == "new" ? 1 : 0;
        cboFighter.SelectedIndex = cfg.FighterModel == "new" ? 1 : 0;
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
        cfg.SwordmanModel = cboSwordman.SelectedIndex == 1 ? "new" : "original";
        cfg.FighterModel = cboFighter.SelectedIndex == 1 ? "new" : "original";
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
            currentGameIp = r.GetProperty("gameIp").GetString() ?? "127.0.0.1";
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
            lblServerStatus.Text = "● 无法连接管理中心: " + ex.Message;
            lblServerStatus.ForeColor = Color.FromArgb(248, 113, 113);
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
            MessageBox.Show(msg, "注册成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            txtAccount.Text = txtRegAcc.Text.Trim();
            txtPassword.Text = txtRegPwd.Text;
            tabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("请求失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task<bool> PerformLoginAsync(bool launchAfter)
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

            cboCharacter.Items.Clear();
            if (root.TryGetProperty("characters", out var chars) && chars.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in chars.EnumerateArray())
                    if (c.GetString() is { } cn) cboCharacter.Items.Add(cn);
            }
            if (cboCharacter.Items.Count > 0) cboCharacter.SelectedIndex = 0;

            bool hasPriv = root.TryGetProperty("hasPrivilegeCard", out var hp) && hp.GetBoolean();
            bool claimedPriv = root.TryGetProperty("privilegeClaimedToday", out var cp) && cp.GetBoolean();
            lblWelfareStatus.Text = $"已登录：{loggedAccount} | 特权卡：{(hasPriv ? (claimedPriv ? "今日已领" : "可领取") : "未开通")}";
            if (!launchAfter)
                MessageBox.Show($"验证成功！已加载 {cboCharacter.Items.Count} 个角色。", "登录成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("连接管理中心失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private async Task<HttpResponseMessage> PostPlayerJsonAsync(string url, object payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        if (!string.IsNullOrEmpty(loggedPlayerToken))
            req.Headers.Add("X-Player-Token", loggedPlayerToken);
        return await sync.Api.SendAsync(req);
    }

    private async Task RedeemCdkAsync()
    {
        if (loggedAccount is null || cboCharacter.SelectedItem is not string chName)
        {
            MessageBox.Show("请先验证登录并选择要接收奖励的角色（若刚注册请先进入游戏创建角色）。", "提示");
            return;
        }
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/redeem";
            using var resp = await PostPlayerJsonAsync(url, new { account = loggedAccount, characterName = chName, code = txtCdkCode.Text.Trim() });
            var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
            bool ok = doc?.RootElement.TryGetProperty("ok", out var p) == true && p.GetBoolean();
            string msg = ok
                ? (doc!.RootElement.TryGetProperty("message", out var m) ? m.GetString() : "兑换成功")!
                : (doc?.RootElement.TryGetProperty("error", out var e) == true ? e.GetString() : "兑换失败")!;
            MessageBox.Show(msg, ok ? "兑换成功" : "兑换失败", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex) { MessageBox.Show("兑换请求失败: " + ex.Message); }
    }

    private async Task ClaimEndpointAsync(string endpoint)
    {
        if (loggedAccount is null || cboCharacter.SelectedItem is not string chName)
        {
            MessageBox.Show("请先验证登录并选择领取角色。", "提示");
            return;
        }
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + endpoint;
            using var resp = await PostPlayerJsonAsync(url, new { account = loggedAccount, characterName = chName });
            var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
            bool ok = doc?.RootElement.TryGetProperty("ok", out var p) == true && p.GetBoolean();
            string msg = ok
                ? (doc!.RootElement.TryGetProperty("message", out var m) ? m.GetString() : "领取成功")!
                : (doc?.RootElement.TryGetProperty("error", out var e) == true ? e.GetString() : "领取失败")!;
            MessageBox.Show(msg, ok ? "领取成功" : "提示", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex) { MessageBox.Show("请求失败: " + ex.Message); }
    }

    private async Task ShowAbyssRankingAsync()
    {
        try
        {
            string url = cfg.ControlCenterUrl.TrimEnd('/') + "/api/public/abyss-ranking";
            using var doc = await sync.Api.GetFromJsonAsync<JsonDocument>(url);
            if (doc is null) return;
            var lines = new List<string> { $"=== 本周深渊史诗排行榜 ({doc.RootElement.GetProperty("week").GetString()}) ===", "" };
            foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
            {
                lines.Add($"#{row.GetProperty("rank").GetInt32():D2}  {row.GetProperty("characterName").GetString()}  —  史诗 {row.GetProperty("epics").GetInt32()} 件（最新：{row.GetProperty("lastItemName").GetString()}）");
            }
            if (lines.Count == 2) lines.Add("本周暂无出货记录，快去刷深渊冲击榜首吧！");
            MessageBox.Show(string.Join("\n", lines), "本周深渊排行榜", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show("读取榜单失败: " + ex.Message); }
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
            await sync.SyncPatchesAsync(
                cfg,
                status => { if (!IsDisposed && IsHandleCreated) BeginInvoke(() => lblProgress.Text = status); },
                (pct, desc) => { if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { prgUpdate.Value = Math.Clamp(pct, 0, 100); lblProgress.Text = desc; }); },
                updateCts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            lblProgress.Text = "更新失败: " + ex.Message;
            MessageBox.Show("客户端补丁更新失败: " + ex.Message, "更新失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            if (!IsDisposed)
            {
                btnUpdate.Enabled = true;
                btnLaunch.Enabled = true;
            }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        updateCts?.Cancel();
        updateCts?.Dispose();
        base.OnFormClosed(e);
    }

    private async Task LaunchGameFlowAsync()
    {
        if (!await PerformLoginAsync(launchAfter: true)) return;
        if (loggedAccount is null || loggedCredential is null) return;
        if (!await RunPatchUpdateAsync()) return;
        try
        {
            ClientSyncService.ApplyClientSettings(cfg, currentGameIp, currentChannelPort);
            var proc = ClientSyncService.LaunchArad(cfg, loggedAccount, loggedCredential);
            lblProgress.Text = $"已启动 ARAD.exe（PID={proc.Id}），祝您游戏愉快！";
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动 ARAD.exe 失败: " + ex.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
