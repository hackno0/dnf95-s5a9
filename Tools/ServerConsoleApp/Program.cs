using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ServerConsoleApp;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? previewDir = null;
        string? autoLoginPwd = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--preview-out", StringComparison.OrdinalIgnoreCase)) previewDir = args[i + 1];
            if (args[i].Equals("--auto-pwd", StringComparison.OrdinalIgnoreCase)) autoLoginPwd = args[i + 1];
        }
        Application.Run(new ConsoleForm(previewDir, autoLoginPwd));
    }
}

public sealed class ConsoleForm : Form
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly WebView2 webView = new();
    private readonly string consoleUrl;
    private readonly string? previewDir;
    private readonly string? autoLoginPwd;

    public ConsoleForm(string? previewDir, string? autoLoginPwd)
    {
        this.previewDir = previewDir;
        this.autoLoginPwd = autoLoginPwd;
        consoleUrl = typeof(ConsoleForm).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DefaultConsoleUrl")?.Value
            ?? "http://114.66.24.121:28080/console";

        Text = "DNF95 管理中心 · Atelier Server Console v50";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1380, 860);
        MinimumSize = new Size(1100, 700);
        BackColor = Color.FromArgb(8, 10, 15);

        webView.Dock = DockStyle.Fill;
        webView.DefaultBackgroundColor = Color.FromArgb(8, 10, 15);
        Controls.Add(webView);

        HandleCreated += (_, _) =>
        {
            try { int dark = 1; _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)); }
            catch { }
        };
        Shown += async (_, _) => await InitAsync();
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
                "DNF95Console", "WebView2");
            Directory.CreateDirectory(userData);

            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await webView.EnsureCoreWebView2Async(env);
            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;

            if (!string.IsNullOrWhiteSpace(previewDir))
            {
                bool captured = false;
                core.NavigationCompleted += async (_, _) =>
                {
                    if (captured) return;
                    captured = true;
                    await CapturePreviewsAsync(previewDir);
                };
            }
            core.Navigate(consoleUrl);
        }
        catch (Exception ex)
        {
            if (string.IsNullOrWhiteSpace(previewDir))
                MessageBox.Show("无法启动管理中心界面引擎：\n" + ex.Message, "DNF95 管理中心", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private async Task CapturePreviewsAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            await Task.Delay(1800);
            if (!string.IsNullOrEmpty(autoLoginPwd))
            {
                string escaped = autoLoginPwd.Replace("\\", "\\\\").Replace("'", "\\'");
                await webView.CoreWebView2.ExecuteScriptAsync(
                    $"if(document.getElementById('loginOverlay')?.classList.contains('show')){{document.getElementById('lPwd').value='{escaped}';document.getElementById('btnDoLogin').click();}}");
                await Task.Delay(2200);
            }
            string[] pages = ["overview", "processes", "pvf", "launcher", "backups", "diagnostics", "security"];
            foreach (string p in pages)
            {
                await webView.CoreWebView2.ExecuteScriptAsync($"document.querySelector('.nav-btn[data-page=\"{p}\"]')?.click();");
                await Task.Delay(900);
                using var fs = File.Create(Path.Combine(outDir, $"console_{p}.png"));
                await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            }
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
            foreach (string d in dirs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) list.Add(d.Trim());
        list.Add(AppContext.BaseDirectory);
        list.Add(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native"));
        return list.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && File.Exists(Path.Combine(d, "WebView2Loader.dll")));
    }
}
