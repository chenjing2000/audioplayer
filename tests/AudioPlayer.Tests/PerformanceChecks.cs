using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using AudioPlayer.Silence;
using NAudio.Wave;

// Opt-in, device-independent measurements. Setup and fixture creation are
// outside the timed region; no real media, cache or settings are touched.
internal static class PerformanceChecks
{
    internal static async Task RunAsync()
    {
        string folder = Path.Combine(Path.GetTempPath(), "audioplayer-benchmark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string source = Path.Combine(folder, "cache.wav");
            string longSource = Path.Combine(folder, "detector.wav");
            CreateWave(source, 60);
            CreateWave(longSource, 600);
            var options = new SilenceOptions();
            string cache = SilenceResultStore.GetPath(source);
            if (!SilenceResultStore.LoadOrDetect(source, options).Saved)
                throw new IOException("Benchmark cache could not be prepared.");
            string valid = File.ReadAllText(cache);
            var stale = JsonNode.Parse(valid)!;
            stale["frameMilliseconds"] = 20;
            string invalid = stale.ToJsonString();

            Console.WriteLine($"BENCHMARK | {Environment.OSVersion} | .NET {Environment.Version} | logical CPU {Environment.ProcessorCount}");
            Console.WriteLine("Release; synthetic PCM16 mono 48000 Hz; 1 warm-up, 5 measured runs; elapsed milliseconds");
            await MeasureAsync("B06-missing-cache-60s", () => File.Delete(cache), () => AnalyzeAsync(source, options, false));
            await MeasureAsync("B06-valid-cache-60s", () => File.WriteAllText(cache, valid), () => AnalyzeAsync(source, options, true));
            await MeasureAsync("B06-invalid-cache-60s", () => File.WriteAllText(cache, invalid), () => AnalyzeAsync(source, options, false));
            await MeasureAsync("B07-detect-600s", () => { }, () =>
            {
                if (SilenceDetector.Detect(longSource, options).Count != 150)
                    throw new InvalidOperationException("Unexpected detector output.");
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void CreateWave(string path, int seconds)
    {
        const int rate = 48000;
        var sound = new byte[rate * 2];
        var silence = new byte[sound.Length];
        for (int i = 0; i < sound.Length; i += 2)
            sound[i + 1] = 32; // 8192 / 32768 = 0.25, safely above threshold.
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 1));
        for (int i = 0; i < seconds; i++)
        {
            byte[] block = i % 4 == 0 ? sound : silence;
            writer.Write(block, 0, block.Length);
        }
    }

    private static async Task AnalyzeAsync(string path, SilenceOptions options, bool cacheHit)
    {
        var tasks = new SilenceTasks();
        int starts = 0, completions = 0;
        Exception? error = null;
        tasks.AnalysisStarted += _ => starts++;
        tasks.AnalysisCompleted += _ => completions++;
        tasks.AnalysisFailed += ex => error = ex;
        tasks.StartAnalysis(path, options);
        await tasks.WaitForPendingAsync();
        if (error is not null) throw new InvalidOperationException("Benchmark analysis failed.", error);
        int expected = cacheHit ? 0 : 1;
        if (!tasks.AnalysisReady || tasks.IsAnalyzing || starts != expected || completions != expected
            || tasks.FindNext(TimeSpan.Zero, 200) is null)
            throw new InvalidOperationException("Unexpected analysis result or notification.");
    }

    private static async Task MeasureAsync(string name, Action prepare, Func<Task> run)
    {
        prepare();
        await run();
        var values = new double[5];
        for (int i = 0; i < values.Length; i++)
        {
            prepare();
            var watch = Stopwatch.StartNew();
            await run();
            watch.Stop();
            values[i] = watch.Elapsed.TotalMilliseconds;
        }
        double[] sorted = values.OrderBy(x => x).ToArray();
        string Format(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
        Console.WriteLine($"BENCHMARK | {name} | samples={string.Join(",", values.Select(Format))} | median={Format(sorted[2])} | min={Format(sorted[0])} | max={Format(sorted[^1])}");
    }
}
