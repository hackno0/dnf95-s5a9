using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GmWorkbenchApp;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? urlOverride = null;
        string? previewDir = null;
        string? autoLoginPwd = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--url", StringComparison.OrdinalIgnoreCase)) urlOverride = args[i + 1];
            if (args[i].Equals("--preview-out", StringComparison.OrdinalIgnoreCase)) previewDir = args[i + 1];
            if (args[i].Equals("--auto-pwd", StringComparison.OrdinalIgnoreCase)) autoLoginPwd = args[i + 1];
        }
        Application.Run(new GmWorkbenchForm(urlOverride, previewDir, autoLoginPwd));
    }
}

public sealed class GmWorkbenchForm : Form
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly WebView2 webView = new();
    private readonly string gmUrl;
    private readonly string? previewDir;
    private readonly string? autoLoginPwd;

    public GmWorkbenchForm(string? urlOverride, string? previewDir, string? autoLoginPwd)
    {
        this.previewDir = previewDir;
        this.autoLoginPwd = autoLoginPwd;
        gmUrl = ResolveTargetUrl(urlOverride);

        Text = "DNF95 GM · 运营工作台 v51";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 900);
        MinimumSize = new Size(1160, 720);
        BackColor = Color.FromArgb(9, 9, 11);

        webView.Dock = DockStyle.Fill;
        webView.DefaultBackgroundColor = Color.FromArgb(9, 9, 11);
        Controls.Add(webView);

        HandleCreated += (_, _) =>
        {
            try
            {
                int dark = 1;
                _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            }
            catch { }
        };
        Shown += async (_, _) => await InitAsync();
    }

    private static string ResolveTargetUrl(string? cliOverride)
    {
        if (!string.IsNullOrWhiteSpace(cliOverride))
            return cliOverride.Trim();

        try
        {
            string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            string cfgFile = Path.Combine(exeDir, "gm-url.txt");
            if (File.Exists(cfgFile))
            {
                string firstLine = File.ReadLines(cfgFile)
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#')) ?? "";
                if (!string.IsNullOrWhiteSpace(firstLine))
                    return firstLine;
            }
        }
        catch { }

        return typeof(GmWorkbenchForm).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DefaultGmUrl")?.Value
            ?? "http://114.66.24.121:28080/gm";
    }

    private async Task InitAsync()
    {
        try
        {
            string? loaderDir = FindWebView2LoaderDirectory();
            if (!string.IsNullOrEmpty(loaderDir))
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderDir);

            string userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DNF95GM", "WebView2");
            Directory.CreateDirectory(userData);

            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await webView.EnsureCoreWebView2Async(env);
            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreDevToolsEnabled = true;

            if (!string.IsNullOrWhiteSpace(previewDir))
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    "window.__gmErrs=[];window.addEventListener('error',e=>window.__gmErrs.push('ERR: '+e.message+' @'+e.filename+':'+e.lineno));window.addEventListener('unhandledrejection',e=>window.__gmErrs.push('REJ: '+(e.reason?.message||e.reason)));");
                bool captured = false;
                core.NavigationCompleted += async (_, _) =>
                {
                    if (captured) return;
                    captured = true;
                    await CapturePreviewsAsync(previewDir);
                };
            }
            core.Navigate(gmUrl);
        }
        catch (Exception ex)
        {
            if (string.IsNullOrWhiteSpace(previewDir))
                MessageBox.Show("无法启动 DNF95 GM 工作台界面引擎：\n" + ex.Message, "DNF95 GM", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
            {
                Directory.CreateDirectory(previewDir);
                File.WriteAllText(Path.Combine(previewDir, "init_error.txt"), ex.ToString());
            }
            Close();
        }
    }

    private async Task CapturePreviewsAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            await Task.Delay(1600);

            // Capture login screen before logging in
            using (var fsLogin = File.Create(Path.Combine(outDir, "gm_00_login.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fsLogin);

            if (!string.IsNullOrEmpty(autoLoginPwd))
            {
                string escaped = autoLoginPwd.Replace("\\", "\\\\").Replace("'", "\\'");
                await webView.CoreWebView2.ExecuteScriptAsync(
                    $"if(!document.getElementById('loginMask')?.classList.contains('hidden')){{document.getElementById('loginPass').value='{escaped}';document.getElementById('btnLogin').click();}}");
                await Task.Delay(2500);
            }

            string[] pages = ["accounts", "mail", "activities", "settings", "audit_clear", "cdk", "oplog"];
            for (int i = 0; i < pages.Length; i++)
            {
                string p = pages[i];
                await webView.CoreWebView2.ExecuteScriptAsync($"document.querySelector('.nav-item[data-page=\"{p}\"]')?.click();");
                await Task.Delay(1200);
                using var fs = File.Create(Path.Combine(outDir, $"gm_0{i + 1}_{p}.png"));
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            }

            // Also capture Ctrl+K command palette preview on accounts page
            await webView.CoreWebView2.ExecuteScriptAsync("document.querySelector('.nav-item[data-page=\"accounts\"]')?.click();");
            await Task.Delay(600);
            await webView.CoreWebView2.ExecuteScriptAsync("document.getElementById('btnOpenCmd')?.click();");
            await Task.Delay(500);
            using (var fsCmd = File.Create(Path.Combine(outDir, "gm_08_cmdk.png")))
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fsCmd);

            string errsJson = await webView.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__gmErrs || [])");
            File.WriteAllText(Path.Combine(outDir, "console_errors.json"), errsJson);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString());
        }
        finally
        {
            BeginInvoke(Close);
        }
    }

    private static string? FindWebView2LoaderDirectory()
    {
        var list = new List<string>();
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string dirs)
        {
            foreach (string d in dirs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                list.Add(d.Trim());
        }
        list.Add(AppContext.BaseDirectory);
        list.Add(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native"));
        return list.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && File.Exists(Path.Combine(d, "WebView2Loader.dll")));
    }
}
