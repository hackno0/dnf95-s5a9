using System.Text;

namespace Pvf90Fusion;

internal static class Program
{
    public static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length < 1)
        {
            PrintUsage();
            return 1;
        }

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "audit":
                    if (args.Length < 4) { PrintUsage(); return 1; }
                    FusionAudit.RunAudit(args[1], args[2], args[3]);
                    return 0;

                case "audit-npk":
                    if (args.Length < 4) { PrintUsage(); return 1; }
                    string? csv = args.Length >= 5 ? args[4] : null;
                    NpkAuditor.AuditNpkDirectories(args[1], args[2], csv, args[3]);
                    return 0;

                case "fuse":
                    if (args.Length < 4) { PrintUsage(); return 1; }
                    bool includeCosmetics = args.Any(a => a.Equals("--include-cosmetics", StringComparison.OrdinalIgnoreCase));
                    FusionBuilder.RunFuse(args[1], args[2], args[3], includeCosmetics);
                    return 0;

                case "pack-npk-overlay":
                    if (args.Length < 5) { PrintUsage(); return 1; }
                    NpkOverlayPacker.PackSafeOverlay(args[1], args[2], args[3], args[4]);
                    return 0;

                case "patch-dragon-hud":
                    if (args.Length < 3) { PrintUsage(); return 1; }
                    DragonRobePvfBuilder.PatchDragonHud(args[1], args[2], args.Length >= 4 ? args[3] : null);
                    return 0;

                case "merge-lunhui":
                    if (args.Length < 6) { PrintUsage(); return 1; }
                    LunhuiPvfMerger.RunMerge(args[1], args[2], args[3], args[4], args[5]);
                    return 0;

                default:
                    PrintUsage();
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[ERROR] " + ex);
            return 2;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Pvf90Fusion 用法:");
        Console.WriteLine("  audit <pvf90> <pvf95> <outDir>");
        Console.WriteLine("  audit-npk <npk90Dir> <npk95Dir> <outDir> [client_artifacts.csv]");
        Console.WriteLine("  fuse <pvf90> <pvf95> <outDir> [--include-cosmetics]");
        Console.WriteLine("  pack-npk-overlay <npkAuditJson> <npk95Dir> <outNpkDir> <mode:copy-safe|pack-delta>");
        Console.WriteLine("  patch-dragon-hud <srcPvf> <outPvf> [pvf90Path]");
        Console.WriteLine("  merge-lunhui <d95Pvf> <lunhui031226Pvf> <d95ImagePacks2Dir> <outPvf> <reportJson>");
    }
}
