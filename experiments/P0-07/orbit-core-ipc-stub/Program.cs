using System.Text.Json;

namespace Orbit.P007.CoreIpcStub;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string? pipeOverride = null;
        string? jsonOutPath = null;
        int durationSeconds = 30;
        bool serveMode = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--serve":
                    serveMode = true;
                    break;
                case "--pipe-name" when i + 1 < args.Length:
                    pipeOverride = args[++i];
                    break;
                case "--duration-seconds" when i + 1 < args.Length && int.TryParse(args[++i], out int dur):
                    durationSeconds = Math.Clamp(dur, 1, 3600);
                    break;
                case "--json-out" when i + 1 < args.Length:
                    jsonOutPath = args[++i];
                    break;
            }
        }

        if (!serveMode)
        {
            var (allPassed, results) = await SelfTests.RunAllAsync().ConfigureAwait(false);
            var report = new
            {
                suite = "Orbit.P007.CoreIpcStub.SelfTests",
                executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
                dotnet_version = Environment.Version.ToString(),
                all_passed = allPassed,
                total = results.Count,
                passed = results.Count(r => r.Passed),
                failed = results.Count(r => !r.Passed),
                cases = results,
            };

            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(json);

            if (!string.IsNullOrWhiteSpace(jsonOutPath))
            {
                string? dir = Path.GetDirectoryName(jsonOutPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                await File.WriteAllTextAsync(jsonOutPath, json).ConfigureAwait(false);
            }

            return allPassed ? 0 : 1;
        }

        await using SecureNamedPipeHost host = new(pipeOverride, workerCount: 2);
        host.Start();
        Console.WriteLine($"READY pipe=\\\\.\\pipe\\Orbit.Core.P007.v1.<CURRENT_USER_SID> pid={Environment.ProcessId}");

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(durationSeconds));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Clean exit after requested duration or Ctrl+C
        }

        if (!string.IsNullOrWhiteSpace(jsonOutPath))
        {
            var summary = new
            {
                mode = "serve",
                pipe_short_name = host.PipeShortName,
                accepted_count = host.State.AcceptedCount,
                rejection_count = host.State.RejectionCount,
                authority_violation_count = host.State.AuthorityViolationCount,
                framing_error_count = host.State.FramingErrorCount,
                final_gaming_mode = host.State.GamingMode,
                final_capsule_visible = host.State.CapsuleVisible,
                final_voice_input_requested = host.State.VoiceInputRequested,
            };
            string? dir = Path.GetDirectoryName(jsonOutPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            await File.WriteAllTextAsync(
                jsonOutPath,
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
        }

        return 0;
    }
}
