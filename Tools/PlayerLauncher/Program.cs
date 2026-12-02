namespace PlayerLauncher;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? previewDir = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--preview-out", StringComparison.OrdinalIgnoreCase))
                previewDir = args[i + 1];
        }
        Application.Run(new MainForm(previewDir));
    }
}
