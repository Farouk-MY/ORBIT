using System.Text;

namespace Orbit.P009.Harness;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string role = GetArgValue(args, "--role") ?? "coordinator";

        if (string.Equals(role, "coordinator", StringComparison.OrdinalIgnoreCase))
        {
            string expDir = ResolveExperimentDirectory();
            string resultsDir = GetArgValue(args, "--results") ?? Path.Combine(expDir, "results-v2.1");
            return await CoordinatorRunner.RunAllSuitesAsync(resultsDir);
        }

        if (string.Equals(role, "manual-physical-check", StringComparison.OrdinalIgnoreCase))
        {
            string expDir = ResolveExperimentDirectory();
            string defaultManualDir = Path.Combine(expDir, "results-manual");
            return await ManualPhysicalCheckRunner.RunAttendedSessionAsync(args, defaultManualDir);
        }

        // All child roles read the per-launch 256-bit secret from stdin (never CLI args — SR-09)
        string? secret = await Console.In.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(secret))
        {
            Console.Error.WriteLine("Missing per-launch secret on stdin.");
            return 3;
        }

        string sessionId = GetArgValue(args, "--session") ?? string.Empty;
        string pipeName = GetArgValue(args, "--pipe") ?? string.Empty;
        int timeoutSeconds = ProcessSafetyGuards.HardRunTimeoutSeconds;
        string? timeoutStr = GetArgValue(args, "--timeout");
        if (int.TryParse(timeoutStr, out int parsedTimeout))
        {
            timeoutSeconds = Math.Clamp(parsedTimeout, 60, 600);
        }

        return role.ToLowerInvariant() switch
        {
            "broker" => await BrokerRole.RunAsync(sessionId, secret, timeoutSeconds),
            "scratch-window" => await ScratchWindowRole.RunAsync(pipeName, secret, timeoutSeconds),
            "external-window" => await ExternalFocusWindowRole.RunAsync(pipeName, secret),
            "input-worker" => await InputWorkerAndDummies.RunInputWorkerServerAsync(sessionId, pipeName, secret, timeoutSeconds),
            "mock-audio" => await InputWorkerAndDummies.RunMockAudioAsync(sessionId, pipeName, secret),
            "dummy-core" => await InputWorkerAndDummies.RunDummyProcessAsync(sessionId, "DummyCore", secret),
            "dummy-shell" => await InputWorkerAndDummies.RunDummyProcessAsync(sessionId, "DummyShell", secret),
            _ => throw new ArgumentException($"Unknown role '{role}'.")
        };
    }

    private static string ResolveExperimentDirectory()
    {
        string cwd = Directory.GetCurrentDirectory();
        if (Directory.Exists(Path.Combine(cwd, "Orbit.P009.Harness")))
        {
            return cwd;
        }

        string candidate = Path.Combine(cwd, "experiments", "P0-09");
        if (Directory.Exists(Path.Combine(candidate, "Orbit.P009.Harness")))
        {
            return candidate;
        }

        return AppContext.BaseDirectory;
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
