using System.Diagnostics;
using System.Windows;

namespace Orbit.P006.Wpf;

public sealed record LaunchOptions(
    bool DemoMode,
    string? BenchOutputPath,
    string? StressOutputPath,
    string? BenchState,
    string? CaptureScreenshotsDir,
    FrostRenderMode FrostMode,
    BackdropKind? Backdrop,
    bool StaticRest,
    int HoldSeconds);

public partial class App : Application
{
    public static long ProcessEntryQpc { get; private set; }
    public static long ProcessEntryUtcMs { get; private set; }

    public App()
    {
        ProcessEntryQpc = Stopwatch.GetTimestamp();
        ProcessEntryUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LaunchOptions opts = ParseArgs(e.Args);
        var win = new MainWindow(opts);
        MainWindow = win;
        win.Show();
    }

    private static LaunchOptions ParseArgs(string[] args)
    {
        bool demo = false;
        bool staticRest = false;
        string? benchOut = null;
        string? stressOut = null;
        string? benchState = null;
        string? captureDir = null;
        FrostRenderMode frost = FrostRenderMode.Simulated;
        BackdropKind? backdrop = null;
        int holdSec = 0;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--demo", StringComparison.OrdinalIgnoreCase))
            {
                demo = true;
            }
            else if (a.Equals("--static-rest", StringComparison.OrdinalIgnoreCase))
            {
                staticRest = true;
            }
            else if (a.Equals("--bench", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                benchOut = args[++i];
            }
            else if (a.Equals("--stress", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                stressOut = args[++i];
            }
            else if (a.Equals("--bench-state", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                benchState = args[++i].ToLowerInvariant();
                if (benchState == "static-rest")
                {
                    staticRest = true;
                }
            }
            else if (a.Equals("--capture-screenshots", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                captureDir = args[++i];
            }
            else if (a.Equals("--frost", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                string f = args[++i];
                frost = f.ToLowerInvariant() switch
                {
                    "dwm-acrylic" => FrostRenderMode.DwmAcrylic,
                    "wincomp-blur" => FrostRenderMode.WinCompBlur,
                    _ => FrostRenderMode.Simulated
                };
            }
            else if (a.Equals("--backdrop", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    string b = args[++i];
                    backdrop = b.Equals("checker", StringComparison.OrdinalIgnoreCase)
                        ? BackdropKind.Checker
                        : BackdropKind.Aurora;
                }
                else
                {
                    backdrop = BackdropKind.Aurora;
                }
            }
            else if (a.Equals("--hold-seconds", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], out int hs))
            {
                holdSec = Math.Max(0, hs);
            }
        }

        return new LaunchOptions(demo, benchOut, stressOut, benchState, captureDir, frost, backdrop, staticRest, holdSec);
    }
}
