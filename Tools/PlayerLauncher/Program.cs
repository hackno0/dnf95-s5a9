namespace PlayerLauncher;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? previewDir = null;
        string? previewFruitDir = null;
        string? urlOverride = null;
        string? autoAcct = null;
        string? autoPwd = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--preview-out", StringComparison.OrdinalIgnoreCase))
                previewDir = args[i + 1];
            else if (args[i].Equals("--preview-fruit", StringComparison.OrdinalIgnoreCase))
                previewFruitDir = args[i + 1];
            else if (args[i].Equals("--url", StringComparison.OrdinalIgnoreCase))
                urlOverride = args[i + 1];
            else if (args[i].Equals("--auto-acct", StringComparison.OrdinalIgnoreCase))
                autoAcct = args[i + 1];
            else if (args[i].Equals("--auto-pwd", StringComparison.OrdinalIgnoreCase))
                autoPwd = args[i + 1];
        }
        Application.Run(new MainForm(previewDir, previewFruitDir, urlOverride, autoAcct, autoPwd));
    }
}
