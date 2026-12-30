using System.IO;
using System.Windows;

namespace Orbit.P005.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string[] args = e.Args;
        string? previewOutDir = GetArgValue(args, "--render-previews");
        string? speaker = GetArgValue(args, "--speaker") ?? "owner";
        string experimentDir = SessionStore.ResolveExperimentDirectory();
        string outputRoot = GetArgValue(args, "--output")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OrbitPhase0Audio");

        try
        {
            if (!string.IsNullOrWhiteSpace(previewOutDir))
            {
                // Display-only preview mode: zero microphone activation, zero audio playback, zero writes to OrbitPhase0Audio.
                Directory.CreateDirectory(previewOutDir);
                var previewWindow = new MainWindow(experimentDir, outputRoot, speaker, isPreviewMode: true);
                previewWindow.RenderLanguagePreviewsAndExit(previewOutDir);
                Shutdown(0);
                return;
            }

            var mainWindow = new MainWindow(experimentDir, outputRoot, speaker, isPreviewMode: false);
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"ORBIT P0-05 Voice Studio could not start:\n\n{ex.Message}",
                "ORBIT P0-05 Voice Studio",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}
