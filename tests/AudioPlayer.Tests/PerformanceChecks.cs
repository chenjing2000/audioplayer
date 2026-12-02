using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using AudioPlayer.Library;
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

    internal static async Task RunLibraryAsync()
    {
        string folder = Path.Combine(Path.GetTempPath(), "audioplayer-library-benchmark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string sample = Path.Combine(folder, "fixture.wav");
            using (var writer = new WaveFileWriter(sample, new WaveFormat(8000, 16, 1)))
                writer.Write(new byte[1600], 0, 1600);

            Console.WriteLine($"BENCHMARK | {Environment.OSVersion} | .NET {Environment.Version} | logical CPU {Environment.ProcessorCount}");
            Console.WriteLine("Release; generated 100 ms PCM16 WAV; 1 warm-up, 5 measured runs; elapsed milliseconds");
            foreach (int count in new[] { 100, 1000, 10000 })
            {
                string root = Path.Combine(folder, "media-" + count);
                Directory.CreateDirectory(root);
                // Reverse insertion order, natural numeric names, nested folders.
                for (int i = count; i >= 1; i--)
                {
                    string group = Path.Combine(root, "chapter" + ((i - 1) / 100 + 1));
                    Directory.CreateDirectory(group);
                    File.Copy(sample, Path.Combine(group, "lesson" + i + ".wav"));
                }
                var store = new PlaylistStore(Path.Combine(folder, "library-" + count + ".json"));
                var excluded = new HashSet<string>();
                List<AudioTrack> loaded = new();
                string[] expected = Enumerable.Range(1, count).Select(i =>
                    Path.Combine(root, "chapter" + ((i - 1) / 100 + 1), "lesson" + i + ".wav")).ToArray();

                await MeasureAsync("B04-load-sort-" + count, () => { }, () =>
                {
                    loaded = AudioLibrary.LoadFolder(root);
                    return Task.CompletedTask;
                }, () =>
                {
                    if (!loaded.Select(t => t.FilePath).SequenceEqual(expected) || loaded.Any(t => t.LoadError is not null))
                        throw new InvalidOperationException("Unexpected sorted library.");
                });

                using var playlist = new Playlist(store);
                AudioTrack[] selected = Array.Empty<AudioTrack>();
                foreach (bool all in new[] { true, false })
                {
                    await MeasureAsync($"B05-remove-{(all ? "all" : "half")}-{count}", () =>
                    {
                        if (!playlist.LoadFolderAsync(root, excluded).GetAwaiter().GetResult())
                            throw new InvalidOperationException("Benchmark playlist load failed.");
                        selected = all ? playlist.Tracks.ToArray() : playlist.Tracks.Where((_, i) => i % 2 == 0).ToArray();
                    }, () =>
                    {
                        playlist.RemoveTracks(selected);
                        return Task.CompletedTask;
                    }, () =>
                    {
                        string[] remaining = all ? Array.Empty<string>() : expected.Where((_, i) => i % 2 != 0).ToArray();
                        var snapshot = store.Load();
                        if (playlist.RootFolder != root || snapshot is null || snapshot.RootFolder != root
                            || !playlist.Tracks.Select(t => t.FilePath).SequenceEqual(remaining)
                            || !snapshot.Files.SequenceEqual(remaining))
                            throw new InvalidOperationException("Unexpected playlist removal.");
                    });
                }
                if (Directory.EnumerateFiles(root, "*.wav", SearchOption.AllDirectories).Count() != count)
                    throw new InvalidOperationException("Benchmark removed source files.");
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    internal static async Task RunCutEligibilityAsync()
    {
        Console.WriteLine($"BENCHMARK | {Environment.OSVersion} | .NET {Environment.Version} | logical CPU {Environment.ProcessorCount}");
        Console.WriteLine("Release; 200 evaluations per sample; 1 warm-up, 5 measured runs; elapsed milliseconds; no file IO");
        foreach (int count in new[] { 100, 1000, 10000 })
        {
            foreach (bool eligible in new[] { true, false })
            {
                var ranges = Enumerable.Range(0, count).Select(i => new SilenceRange
                {
                    Start = TimeSpan.FromSeconds(i * 4),
                    End = TimeSpan.FromSeconds(i * 4 + (eligible ? 3 : 1))
                }).ToArray();
                const int repetitions = 200;
                foreach (bool plan in new[] { true, false, false, true })
                {
                    Func<bool> evaluate = plan
                        ? () => SilenceTrimmer.PlanCuts(ranges, 48000, 2m).Count > 0
                        : () => SilenceTrimmer.HasCuts(ranges, 48000, 2m);
                    string name = $"P04-{(plan ? "plan" : "eligibility")}-{(eligible ? "cuts" : "no-cuts")}-{count}";
                    await MeasureAsync(name, () => { }, () =>
                    {
                        for (int i = 0; i < repetitions; i++)
                            if (evaluate() != eligible)
                                throw new InvalidOperationException("Unexpected eligibility.");
                        return Task.CompletedTask;
                    });
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < repetitions; i++)
                        if (evaluate() != eligible)
                            throw new InvalidOperationException("Unexpected eligibility.");
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    Console.WriteLine($"ALLOCATION | {name} | bytes-per-evaluation={bytes / (double)repetitions:F2}");
                }
            }
        }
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

    private static async Task MeasureAsync(string name, Action prepare, Func<Task> run, Action? verify = null)
    {
        prepare();
        await run();
        verify?.Invoke();
        var values = new double[5];
        for (int i = 0; i < values.Length; i++)
        {
            prepare();
            var watch = Stopwatch.StartNew();
            await run();
            watch.Stop();
            values[i] = watch.Elapsed.TotalMilliseconds;
            verify?.Invoke();
        }
        double[] sorted = values.OrderBy(x => x).ToArray();
        string Format(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
        Console.WriteLine($"BENCHMARK | {name} | samples={string.Join(",", values.Select(Format))} | median={Format(sorted[2])} | min={Format(sorted[0])} | max={Format(sorted[^1])}");
    }
}
