using AudioPlayer;
using AudioPlayer.Playback;
using AudioPlayer.Application;
using AudioPlayer.Library;
using AudioPlayer.Silence;
using AudioPlayer.Script;
using AudioPlayer.Settings;
using AudioPlayer.UI;
using PlayerEngine = global::AudioPlayer.Playback.PlaybackEngine;
using NAudio.Wave;
using System.IO;

if (args.Contains("--benchmark-reader"))
{
    string folder = Path.Combine(Path.GetTempPath(), "audioplayer-reader-benchmark-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try { return await UiChecks.RunAsync(folder, benchmarkReader: true); }
    finally
    {
        // WebView2 can release its profile files shortly after the window closes.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try { Directory.Delete(folder, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19) Console.WriteLine("Temporary benchmark directory still in use: " + folder);
                else await Task.Delay(250);
            }
        }
    }
}

if (args.Contains("--benchmark-progress"))
{
    string folder = Path.Combine(Path.GetTempPath(), "audioplayer-progress-benchmark-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try { return await UiChecks.RunAsync(folder, benchmarkProgress: true); }
    finally { Directory.Delete(folder, true); }
}

if (args.Contains("--benchmark-cuts"))
{
    await PerformanceChecks.RunCutEligibilityAsync();
    return 0;
}

if (args.Contains("--benchmark-library"))
{
    await PerformanceChecks.RunLibraryAsync();
    return 0;
}

if (args.Contains("--benchmark"))
{
    await PerformanceChecks.RunAsync();
    return 0;
}

int failures = 0;
int passed = 0;
void Check(string name, Action test)
{
    try { test(); Console.WriteLine("PASS " + name); passed++; }
    catch (Exception ex) { Console.WriteLine("FAIL " + name + ": " + ex.Message); failures++; }
}
void Assert(bool value, string message = "Assertion failed")
{
    if (!value) throw new Exception(message);
}
List<SilenceRange> Detect(float[] samples, int rate = 1000, int channels = 1, int maxRead = int.MaxValue, AppSettings? settings = null)
{
    var source = new Samples(samples, rate, channels, maxRead);
    return settings is null ? SilenceDetector.DetectSamples(source) : SilenceDetector.DetectSamples(source, settings.GetSilenceOptions());
}
float[] Signal(int soundBefore, int silence, int soundAfter)
    => Enumerable.Repeat(0.5f, soundBefore).Concat(new float[silence]).Concat(Enumerable.Repeat(0.5f, soundAfter)).ToArray();


Check("Script discovery uses filetype and preserves aligned and untimed text", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "script-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        File.WriteAllText(Path.Combine(folder, "a.json"), "{broken");
        File.WriteAllText(Path.Combine(folder, "b.json"), """{"filetype":"passage"}""");
        string path = Path.Combine(folder, "unrelated-name.json");
        string source = """{"filetype":"script","title":"","paragraphs":[[{"text":"Go go again.","timed_units":[["Go",0,0.5],["go",0.5,1],["again.",null,null],["missing",1,2]]}]]}""";
        File.WriteAllText(path, source);
        var article = ScriptContent.Find(Path.Combine(folder, "audio.wav"))!;
        var sentence = article.Paragraphs[0].Sentences[0];
        Assert(article.Title == "" && sentence.Text == "Go go again.");
        Assert(sentence.TimedUnits[0].Offset == 0 && sentence.TimedUnits[1].Offset == 3);
        Assert(sentence.TimedUnits[0].CanColor && !sentence.TimedUnits[2].CanColor && !sentence.TimedUnits[3].CanColor);
        Assert(File.ReadAllText(path) == source);
        File.Delete(path);
        Assert(ScriptContent.Find(Path.Combine(folder, "audio.wav")) is null);
    }
    finally { Directory.Delete(folder, true); }
});
Check("Script parser rejects invalid intervals and accepts empty timed units", () =>
{
    foreach (string pair in new[] { "null,1", "1,1", "2,1", "-1,1" })
    {
        using var invalid = System.Text.Json.JsonDocument.Parse(
            "{\"filetype\":\"script\",\"title\":\"\",\"paragraphs\":[[{\"text\":\"a\",\"timed_units\":[[\"a\"," + pair + "]]}]]}");
        try { ScriptContent.Parse(invalid.RootElement); throw new Exception("Invalid interval accepted"); }
        catch (InvalidDataException) { }
    }
    using var valid = System.Text.Json.JsonDocument.Parse("""{"filetype":"script","title":"A","paragraphs":[[{"text":"a","timed_units":[]}]]}""");
    Assert(ScriptContent.Parse(valid.RootElement).Paragraphs[0].Sentences[0].TimedUnits.Count == 0);
});

Check("Script appearance defaults, persistence and validation", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "appearance-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        var store = new SettingsStore(Path.Combine(folder, "player.settings.json"));
        File.WriteAllText(store.FilePath, """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":2.0}""");
        var settings = store.LoadOrCreate();
        Assert(settings.ScriptAppearance == new ScriptAppearance());
        Assert(settings.ScriptAppearance.Font == "Newsreader" && settings.ScriptAppearance.FontSize == 17 && settings.ScriptAppearance.LineHeight == 1.6 &&
            settings.ScriptAppearance.ParagraphAfter == 16 && settings.ScriptAppearance.FirstLineIndent == 2 && settings.ScriptAppearance.ScriptColor == "#F6EDC2");
        Assert(ScriptAppearance.Fonts.SequenceEqual(new[] { "Newsreader", "Source Serif 4", "Georgia", "Microsoft YaHei UI", "Nunito" }));
        Assert(ScriptAppearance.Colors.Length == 5 && ScriptAppearance.Backgrounds.Length == 5 &&
            ScriptAppearance.PlaybackColors.SequenceEqual(new[] { "#F6EDC2", "#F5E4D6", "#E1EEDB", "#E0ECF4", "#ECE6F3" }));
        settings.ScriptAppearance = new ScriptAppearance { Font = "Source Serif 4", FontSize = 18, LineHeight = 1.8, ParagraphAfter = 20, FirstLineIndent = 0, Background = "#EFF5F0" };
        foreach (string color in ScriptAppearance.PlaybackColors)
        {
            settings.ScriptAppearance = settings.ScriptAppearance with { ScriptColor = color };
            store.Save(settings);
            Assert(store.LoadOrCreate().ScriptAppearance == settings.ScriptAppearance);
        }
        foreach (string font in ScriptAppearance.Fonts)
        {
            settings.ScriptAppearance = settings.ScriptAppearance with { Font = font };
            store.Save(settings);
            Assert(store.LoadOrCreate().ScriptAppearance == settings.ScriptAppearance);
        }
        foreach (var appearance in new[]
        {
            new ScriptAppearance { FontSize = 10, LineHeight = 1, ParagraphAfter = 0, FirstLineIndent = 0 },
            new ScriptAppearance { FontSize = 40, LineHeight = 3, ParagraphAfter = 40, FirstLineIndent = 5 },
            new ScriptAppearance { FontSize = 28, LineHeight = 1.65, ParagraphAfter = 24, FirstLineIndent = 3 }
        })
        {
            settings.ScriptAppearance = appearance;
            store.Save(settings);
            Assert(store.LoadOrCreate().ScriptAppearance == appearance);
        }
        string original = File.ReadAllText(store.FilePath);
        foreach (var appearance in new[]
        {
            new ScriptAppearance { FontSize = 9 }, new ScriptAppearance { FontSize = 41 },
            new ScriptAppearance { LineHeight = 0.99 }, new ScriptAppearance { LineHeight = 3.01 },
            new ScriptAppearance { LineHeight = 1.625 }, new ScriptAppearance { LineHeight = double.NaN },
            new ScriptAppearance { ParagraphAfter = -1 }, new ScriptAppearance { ParagraphAfter = 41 },
            new ScriptAppearance { FirstLineIndent = -1 }, new ScriptAppearance { FirstLineIndent = 6 }
        })
        {
            settings.ScriptAppearance = appearance;
            try { store.Save(settings); throw new Exception("Invalid appearance accepted"); }
            catch (ArgumentOutOfRangeException) { }
            Assert(File.ReadAllText(store.FilePath) == original);
        }
    }
    finally { Directory.Delete(folder, true); }
});

Check("Retired script options normalize only on load without rewriting the file", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "appearance-legacy-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        var store = new SettingsStore(Path.Combine(folder, "player.settings.json"));
        var settings = new AppSettings();
        void CheckMigration(ScriptAppearance oldAppearance, ScriptAppearance expected)
        {
            settings.ScriptAppearance = oldAppearance;
            string json = System.Text.Json.JsonSerializer.Serialize(settings);
            File.WriteAllText(store.FilePath, json);
            var loaded = store.LoadOrCreate();
            Assert(loaded.ScriptAppearance == expected);
            Assert(File.ReadAllText(store.FilePath) == json);
            store.Save(loaded);
            Assert(store.LoadOrCreate().ScriptAppearance == expected);
        }

        foreach (string font in new[] { "Segoe UI", "Arial", "Times New Roman" })
            CheckMigration(new ScriptAppearance { Font = font }, new ScriptAppearance { Font = "Newsreader" });

        foreach (int size in new[] { 14, 15, 16, 17, 18, 19, 20, 22, 24, 26, 28 })
            CheckMigration(new ScriptAppearance { FontSize = size }, new ScriptAppearance { FontSize = size });
        foreach (double height in new[] { 1.4, 2.0 })
            CheckMigration(new ScriptAppearance { LineHeight = height }, new ScriptAppearance { LineHeight = height });
        foreach (int spacing in new[] { 0, 14, 18, 24 })
            CheckMigration(new ScriptAppearance { ParagraphAfter = spacing }, new ScriptAppearance { ParagraphAfter = spacing });

        CheckMigration(new ScriptAppearance { Font = "Segoe UI", FontSize = 28, LineHeight = 2.0,
            ParagraphAfter = 0, FirstLineIndent = 3, ScriptColor = "#A33D30", Background = "#FFFFFF" },
            new ScriptAppearance { FontSize = 28, LineHeight = 2.0, ParagraphAfter = 0, FirstLineIndent = 3 });

        foreach (var (oldColor, newColor) in new[]
        {
            ("#A33D30", "#F6EDC2"), ("#B64550", "#F6EDC2"), ("#A45A2C", "#F5E4D6"),
            ("#856300", "#ECE6F3"), ("#53713C", "#E1EEDB"), ("#26798A", "#E0ECF4"),
            ("#D71920", "#F6EDC2"), ("#BC4600", "#F5E4D6"), ("#007D45", "#E1EEDB"),
            ("#1685B8", "#E0ECF4"), ("#8A2BE2", "#ECE6F3"),
            ("#F5E7A6", "#F6EDC2"), ("#F4D9C4", "#F5E4D6"), ("#D5E8CC", "#E1EEDB"), ("#D3E5F3", "#E0ECF4"), ("#E5DDF2", "#ECE6F3")
        })
        {
            CheckMigration(new ScriptAppearance { ScriptColor = oldColor },
                new ScriptAppearance { ScriptColor = newColor });
        }

        settings.ScriptAppearance = new ScriptAppearance { ScriptColor = "#123456" };
        string invalidColor = System.Text.Json.JsonSerializer.Serialize(settings);
        File.WriteAllText(store.FilePath, invalidColor);
        try { store.LoadOrCreate(); throw new Exception("Unknown playback color accepted"); }
        catch (ArgumentOutOfRangeException) { }
        Assert(File.ReadAllText(store.FilePath) == invalidColor);

        foreach (var appearance in new[]
        {
            new ScriptAppearance { FontSize = 9 }, new ScriptAppearance { FontSize = 41 },
            new ScriptAppearance { LineHeight = 0.99 }, new ScriptAppearance { LineHeight = 3.01 },
            new ScriptAppearance { LineHeight = 1.625 },
            new ScriptAppearance { ParagraphAfter = -1 }, new ScriptAppearance { ParagraphAfter = 41 },
            new ScriptAppearance { FirstLineIndent = -1 }, new ScriptAppearance { FirstLineIndent = 6 },
            new ScriptAppearance { Font = "Unknown Font" }, new ScriptAppearance { Font = null! }
        })
        {
            settings.ScriptAppearance = appearance;
            string invalid = System.Text.Json.JsonSerializer.Serialize(settings);
            File.WriteAllText(store.FilePath, invalid);
            try { store.LoadOrCreate(); throw new Exception("Unknown appearance value accepted"); }
            catch (ArgumentOutOfRangeException) { }
            Assert(File.ReadAllText(store.FilePath) == invalid);
        }

        string partial = """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":2.0,"ScriptAppearance":{"FontSize":17,"FirstLineIndent":0}}""";
        File.WriteAllText(store.FilePath, partial);
        Assert(store.LoadOrCreate().ScriptAppearance == new ScriptAppearance { FontSize = 17, FirstLineIndent = 0 });
        Assert(File.ReadAllText(store.FilePath) == partial);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Settings initialize beside executable, persist and preserve invalid files", () =>
{
    string folder = Path.Combine(AppContext.BaseDirectory, "settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        var store = new SettingsStore(Path.Combine(folder, "RenamedPlayer.settings.json"));
        Assert(!File.Exists(store.FilePath));
        var settings = store.LoadOrCreate();
        Assert(File.Exists(store.FilePath) && settings.FrameMilliseconds == 10);
        Assert(settings.BackwardStepSeconds == 5 && settings.ForwardStepSeconds == 4);
        File.WriteAllText(store.FilePath, """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":2.0}""");
        settings = store.LoadOrCreate();
        Assert(settings.BackwardStepSeconds == 5 && settings.ForwardStepSeconds == 4);
        Assert(settings.ExcludedFolderNames == "" && settings.PlaybackMode == PlaybackMode.PlayOne);
        settings.PlaybackMode = PlaybackMode.RepeatAll;
        settings.ExcludedFolderNames = "audio, 视频";
        settings.BackwardStepSeconds = 0;
        settings.ForwardStepSeconds = 99;
        settings.FrameMilliseconds = 20;
        settings.MinimumSilenceMilliseconds = 500;
        settings.SilenceThresholdDb = -40;
        settings.NavigationToleranceMilliseconds = 250;
        store.Save(settings);
        var loaded = new SettingsStore(store.FilePath).LoadOrCreate();
        Assert(loaded.FrameMilliseconds == 20 && loaded.MinimumSilenceMilliseconds == 500
            && loaded.SilenceThresholdDb == -40 && loaded.NavigationToleranceMilliseconds == 250);
        Assert(loaded.BackwardStepSeconds == 0 && loaded.ForwardStepSeconds == 99 && loaded.ExcludedFolderNames == "audio, 视频" && loaded.PlaybackMode == PlaybackMode.RepeatAll);
        Assert(File.ReadAllText(store.FilePath).Contains("\"PlaybackMode\": \"RepeatAll\""));
        string previous = File.ReadAllText(store.FilePath);
        try { store.Save(new AppSettings { PlaybackMode = (PlaybackMode)99 }); throw new Exception("Invalid mode accepted"); }
        catch (ArgumentOutOfRangeException) { }
        Assert(File.ReadAllText(store.FilePath) == previous);
        foreach (string invalidName in new[] { "audio*", "a/b", "CON", "NUL.txt", "folder.", ".." })
        {
            try { store.Save(new AppSettings { ExcludedFolderNames = invalidName }); throw new Exception("Invalid folder accepted"); }
            catch (ArgumentOutOfRangeException) { }
            Assert(File.ReadAllText(store.FilePath) == previous);
        }
        foreach (var invalidStep in new[] { new AppSettings { BackwardStepSeconds = -1 }, new AppSettings { ForwardStepSeconds = 100 } })
        {
            try { store.Save(invalidStep); throw new Exception("Invalid step accepted"); }
            catch (ArgumentOutOfRangeException) { }
            Assert(File.ReadAllText(store.FilePath) == previous);
        }
        settings.FrameMilliseconds = 0;
        try { store.Save(settings); throw new Exception("Invalid settings accepted"); }
        catch (ArgumentOutOfRangeException) { }
        Assert(File.ReadAllText(store.FilePath) == previous);
        foreach (string invalid in new[] { "{broken", "null", "{\"FrameMilliseconds\":0}" })
        {
            File.WriteAllText(store.FilePath, invalid);
            bool rejected = false;
            try { store.LoadOrCreate(); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException) { rejected = true; }
            Assert(rejected && File.ReadAllText(store.FilePath) == invalid);
        }
        Assert(Directory.GetFiles(folder).Length == 1, "Temporary settings files left behind");
        Assert(SettingsStore.GetFilePath(Path.Combine(folder, "RenamedPlayer.exe")) == store.FilePath);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Settings require all five historical fields with exact names and keep optional defaults", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "required-settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        var store = new SettingsStore(Path.Combine(folder, "player.settings.json"));
        const string json = """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":2.0}""";
        foreach (string name in new[] { "FrameMilliseconds", "MinimumSilenceMilliseconds", "SilenceThresholdDb",
            "NavigationToleranceMilliseconds", "AllowedSilenceSeconds" })
        {
            foreach (bool wrongCase in new[] { false, true })
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
                var value = node[name]!.DeepClone();
                node.Remove(name);
                if (wrongCase) node[name.ToLowerInvariant()] = value;
                string invalid = node.ToJsonString();
                File.WriteAllText(store.FilePath, invalid);
                bool rejected = false;
                try { store.LoadOrCreate(); }
                catch (System.Text.Json.JsonException) { rejected = true; }
                Assert(rejected && File.ReadAllText(store.FilePath) == invalid,
                    "Missing or wrong-case required property must be rejected without rewriting: " + name);
            }
        }
        File.WriteAllText(store.FilePath, json);
        var settings = store.LoadOrCreate();
        Assert(settings.BackwardStepSeconds == 5 && settings.ForwardStepSeconds == 4
            && settings.ExcludedFolderNames == "" && settings.PlaybackMode == PlaybackMode.PlayOne
            && settings.ScriptAppearance == new ScriptAppearance());
        Assert(File.ReadAllText(store.FilePath) == json);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Settings save failure preserves original configuration", () =>
{
    string folder = Path.Combine(AppContext.BaseDirectory, "readonly-settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    string path = Path.Combine(folder, "Player.settings.json");
    try
    {
        var store = new SettingsStore(path);
        store.LoadOrCreate();
        string original = File.ReadAllText(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        bool rejected = false;
        try { store.Save(new AppSettings { FrameMilliseconds = 30 }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected = true; }
        Assert(rejected && File.ReadAllText(path) == original);
        Assert(Directory.GetFiles(folder).Length == 1);
    }
    finally
    {
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }
});

Check("Playback mode completion policy", () =>
{
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.PlayOne, 1, 3) == -1);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.RepeatOne, 1, 3) == 1);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.Sequential, 1, 3) == 2);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.Sequential, 2, 3) == -1);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.RepeatAll, 2, 3) == 0);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.Sequential, 0, 1) == -1);
    Assert(PlayerController.NextPlaybackIndex(PlaybackMode.RepeatAll, 0, 1) == 0);
    foreach (var mode in Enum.GetValues<PlaybackMode>())
        Assert(PlayerController.NextPlaybackIndex(mode, -1, 3) == -1 && PlayerController.NextPlaybackIndex(mode, 0, 0) == -1);
});

Check("Silence operation options are isolated from mutable application settings", () =>
{
    var settings = new AppSettings();
    var snapshot = settings.GetSilenceOptions();
    settings.FrameMilliseconds = 20;
    settings.AllowedSilenceSeconds = 3.0m;
    settings.BackwardStepSeconds = 99;
    Assert(snapshot.FrameMilliseconds == 10 && snapshot.AllowedSilenceSeconds == 2.0m);
    Assert(settings.GetSilenceOptions() == new SilenceOptions(FrameMilliseconds: 20, AllowedSilenceSeconds: 3.0m));
    using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(settings));
    Assert(json.RootElement.EnumerateObject().Select(property => property.Name).ToHashSet().SetEquals(new[]
    {
        "FrameMilliseconds", "MinimumSilenceMilliseconds", "SilenceThresholdDb",
        "NavigationToleranceMilliseconds", "AllowedSilenceSeconds", "BackwardStepSeconds",
        "ForwardStepSeconds", "ExcludedFolderNames", "PlaybackMode", "ScriptAppearance"
    }), "Application settings retain the exact existing JSON field set");
});
Check("Silence settings defaults", () =>
{
    var settings = new AppSettings();
    Assert(settings.FrameMilliseconds == 10);
    Assert(settings.MinimumSilenceMilliseconds == 300);
    Assert(settings.SilenceThresholdDb == -45);
    Assert(settings.NavigationToleranceMilliseconds == 200);
});
Check("Custom minimum silence is used", () =>
{
    var settings = new AppSettings { MinimumSilenceMilliseconds = 100 };
    Assert(Detect(new float[100], settings: settings).Count == 1);
});
Check("Custom silence threshold is used", () =>
{
    var settings = new AppSettings { SilenceThresholdDb = -50 };
    Assert(Detect(Enumerable.Repeat(0.005f, 400).ToArray(), settings: settings).Count == 0);
});
Check("Minimum threshold detects digital silence and very quiet samples", () =>
{
    var settings = new AppSettings { SilenceThresholdDb = -100 };
    Assert(Detect(new float[400], settings: settings).Count == 1);
    Assert(Detect(Enumerable.Repeat(1e-8f, 400).ToArray(), settings: settings).Count == 1);
    Assert(Detect(Enumerable.Repeat(0.0001f, 400).ToArray(), settings: settings).Count == 0);
});
Check("RMS detector preserves strict threshold and floating-point boundary behavior", () =>
{
    int differences = 0;
    void VerifyFrame(int thresholdDb, float[] frame)
    {
        double sum = 0;
        foreach (float sample in frame) sum += (double)sample * sample;
        double power = sum / frame.Length;
        double rms = Math.Sqrt(power);
        double db = rms == 0 ? double.NegativeInfinity : 20.0 * Math.Log10(rms);
        bool expected = db < thresholdDb;
        if ((power < Math.Pow(10.0, thresholdDb / 10.0)) != expected) differences++;

        // Three PCM samples per 1 ms frame, repeated for exactly 50 ms.
        var samples = Enumerable.Range(0, 50).SelectMany(_ => frame).ToArray();
        var settings = new SilenceOptions(FrameMilliseconds: 1, MinimumSilenceMilliseconds: 50,
            SilenceThresholdDb: thresholdDb);
        var ranges = SilenceDetector.DetectSamples(new Samples(samples, 3000, 1, 2), settings);
        Assert(expected
            ? ranges.Count == 1 && ranges[0].Start == TimeSpan.Zero && ranges[0].End == TimeSpan.FromMilliseconds(50)
            : ranges.Count == 0, "Legacy RMS classification changed at " + thresholdDb + " dBFS");
    }

    // Cover every allowed integer dB setting and adjacent binary32 amplitudes.
    for (int threshold = -100; threshold <= 0; threshold++)
    {
        float center = (float)Math.Pow(10.0, threshold / 20.0);
        foreach (float value in new[] { MathF.BitDecrement(center), center, MathF.BitIncrement(center) })
            VerifyFrame(threshold, new[] { value, -value, value });
    }

    // Mixed binary32 sample frames constructed near the power threshold.
    // Candidate power comparison can differ by rounding; do not require the
    // same count of differences on every platform's math implementation.
    VerifyFrame(-92, new[] { 4.350714880274609e-05f, 6.0412159719192005e-09f, 1.346502987234488e-12f });
    VerifyFrame(-79, new[] { 0.0001943392853718251f, 6.719369594065938e-08f, 2.3079267663650427e-11f });
    VerifyFrame(-19, new[] { 0.19433929026126862f, 5.1132879889337346e-05f, 9.073020112992936e-10f });
    VerifyFrame(-16, new[] { 0.27451154589653015f, 6.414658128051087e-05f, 2.657837860908785e-08f });
    VerifyFrame(-6, new[] { 0.8680817484855652f, 8.601812442066148e-05f, 1.600393062517469e-08f });
    VerifyFrame(-100, new float[3]);
    VerifyFrame(0, new[] { 1f, -1f, 1f });
    Assert(SilenceDetector.DetectSamples(new Samples(Enumerable.Repeat(1f, 150).ToArray(), 3000, 1, 2),
        new SilenceOptions(FrameMilliseconds: 1, MinimumSilenceMilliseconds: 50, SilenceThresholdDb: 0)).Count == 0,
        "Equality at 0 dBFS is not silence");
    Console.WriteLine($"RMS boundary probe: power comparison differs on {differences} of 310 frames (informational).");
});

Check("Cancel PCM silence scan", () =>
{
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    bool cancelled = false;
    try
    {
        SilenceDetector.DetectSamples(new Samples(new float[1000], 1000, 1, 1000),
            new SilenceOptions(), cancellation.Token);
    }
    catch (OperationCanceledException) { cancelled = true; }
    Assert(cancelled);
});
Check("299 ms is too short", () => Assert(Detect(new float[299]).Count == 0));
Check("300 ms qualifies at EOF", () => { var r = Detect(new float[300]); Assert(r.Count == 1 && r[0].Start == TimeSpan.Zero && r[0].End == TimeSpan.FromMilliseconds(300)); });
Check("No silence", () => Assert(Detect(Enumerable.Repeat(0.5f, 1000).ToArray()).Count == 0));
Check("Empty PCM", () => Assert(Detect(Array.Empty<float>()).Count == 0));
Check("Leading silence", () => { var r = Detect(Signal(0, 400, 100)); Assert(r.Count == 1 && r[0].End == TimeSpan.FromMilliseconds(400)); });
Check("Interior silence", () => { var r = Detect(Signal(100, 400, 100)); Assert(r.Count == 1 && r[0].Middle == TimeSpan.FromMilliseconds(300)); });
Check("Partial final frame", () => { var r = Detect(Signal(100, 305, 0)); Assert(r.Count == 1 && r[0].End == TimeSpan.FromMilliseconds(405)); });
Check("Short reads are not EOF", () => { var r = Detect(Signal(100, 400, 100), maxRead: 3); Assert(r.Count == 1 && r[0].Start == TimeSpan.FromMilliseconds(100) && r[0].End == TimeSpan.FromMilliseconds(500)); });
Check("Opposite stereo does not cancel", () => { float[] s = new float[1000]; for (int i = 0; i < s.Length; i++) s[i] = i % 2 == 0 ? 0.5f : -0.5f; Assert(Detect(s, channels: 2).Count == 0); });
Check("Stereo duration", () => { var r = Detect(new float[800], channels: 2, maxRead: 3); Assert(r.Count == 1 && r[0].End == TimeSpan.FromMilliseconds(400)); });
Check("Non integral frame sampling rate", () => { var r = Detect(new float[11025], rate: 11025, maxRead: 17); Assert(r.Count == 1 && r[0].End == TimeSpan.FromSeconds(1)); });
Check("Low energy below threshold", () => Assert(Detect(Enumerable.Repeat(0.005f, 400).ToArray()).Count == 1));
Check("Energy above threshold", () => Assert(Detect(Enumerable.Repeat(0.006f, 400).ToArray()).Count == 0));
Check("Allowed silence default and linked minimum", () =>
{
    var settings = new AppSettings();
    Assert(settings.AllowedSilenceSeconds == 2.0m);
    settings.MinimumSilenceMilliseconds = 5000;
    bool rejected = false;
    try { settings.Validate(); }
    catch (ArgumentOutOfRangeException) { rejected = true; }
    Assert(rejected);
    settings.AllowedSilenceSeconds = 5.0m;
    settings.Validate();
    settings.AllowedSilenceSeconds = 5.01m;
    rejected = false;
    try { settings.Validate(); }
    catch (ArgumentOutOfRangeException) { rejected = true; }
    Assert(rejected);
});
Check("Missing trim value is not migrated and invalid precision is rejected", () =>
{
    string path = Path.Combine(Path.GetTempPath(), "legacy-audio-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        File.WriteAllText(path, """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200}""");
        bool missingRejected = false;
        try { new SettingsStore(path).LoadOrCreate(); }
        catch (System.Text.Json.JsonException) { missingRejected = true; }
        Assert(missingRejected, "Do not silently fill a missing allowed-silence field");
        File.WriteAllText(path, """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":300,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":1.25}""");
        bool precisionRejected = false;
        try { new SettingsStore(path).LoadOrCreate(); }
        catch (ArgumentOutOfRangeException) { precisionRejected = true; }
        Assert(precisionRejected, "Old precision is not migrated");
        File.WriteAllText(path, """{"FrameMilliseconds":10,"MinimumSilenceMilliseconds":3000,"SilenceThresholdDb":-45,"NavigationToleranceMilliseconds":200,"AllowedSilenceSeconds":2}""");
        bool rejected = false;
        try { new SettingsStore(path).LoadOrCreate(); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        Assert(rejected);
    }
    finally { if (File.Exists(path)) File.Delete(path); }
});
Check("Silence results reuse verified metadata and ignore navigation and trim parameters", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-result-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    string source = Path.Combine(folder, "lesson (1).wav");
    try
    {
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var settings = new AppSettings();
        string path = SilenceResultStore.GetPath(source);
        Assert(path == Path.Combine(folder, "results", "lesson (1).wav.silent_segments.json"));
        // Old nested results are not imported or changed by the new flat result store.
        string legacy = Path.Combine(folder, "results", "lesson (1).wav", "silence.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, "{old-cache}");
        var first = SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions());
        Assert(File.ReadAllText(legacy) == "{old-cache}", "Legacy result remains untouched");
        Assert(!first.FromCache && first.Saved && first.Ranges.Count == 1 && File.Exists(path));
        string original = File.ReadAllText(path);
        Assert(!original.Contains("sha256", StringComparison.OrdinalIgnoreCase), "No content hashing");

        var reused = SilenceResultStore.LoadOrDetect(source, (new AppSettings
        {
            NavigationToleranceMilliseconds = 500, AllowedSilenceSeconds = 3.0m
        }).GetSilenceOptions());
        Assert(reused.FromCache && reused.Ranges.Count == 1);
        var verified = SilenceResultStore.TryLoadVerified(source, settings.GetSilenceOptions());
        Assert(verified is not null && verified.FromCache && verified.Saved
            && verified.Fingerprint.SampleRate == 1000
            && verified.Ranges.Count == 1,
            "Verified cache exposes its original metadata without re-opening the reader");
        Assert(File.ReadAllText(path) == original, "Cache hit did not rewrite JSON");

        settings.FrameMilliseconds = 20;
        Assert(!SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions()).FromCache, "Detection parameters invalidate cache");
        string newJson = File.ReadAllText(path);
        Assert(newJson != original && Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1);

        File.WriteAllText(path, "{broken");
        Assert(!SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions()).FromCache, "Corrupt cache regenerates");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        node["ranges"]![0]!["endTicks"] = node["durationTicks"]!.GetValue<long>() + 10001;
        File.WriteAllText(path, node.ToJsonString());
        Assert(!SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions()).FromCache, "Out-of-bounds range regenerates");

        File.SetLastWriteTimeUtc(source, File.GetLastWriteTimeUtc(source).AddSeconds(4));
        Assert(!SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions()).FromCache, "Metadata change invalidates");
        Assert(SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions()).FromCache, "New result is reusable");
        Assert(!Directory.Exists(Path.Combine(folder, "cache")), "No legacy cache directory created");
    }
    finally { Directory.Delete(folder, true); }
});

Check("One PCM sample of decoder duration rounding keeps cached silence usable", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-eof-rounding-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    string source = Path.Combine(folder, "end-silence.wav");
    try
    {
        using (var writer = new WaveFileWriter(source, WaveFormat.CreateIeeeFloatWaveFormat(48000, 1)))
        {
            float[] audio = new float[48000 * 3];
            writer.WriteSamples(audio, 0, audio.Length);
        }

        var settings = new AppSettings();
        var detected = SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions());
        Assert(detected.Saved && detected.Ranges.Count == 1, "End-of-file silence was detected");

        string path = SilenceResultStore.GetPath(source);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        long durationTicks = node["durationTicks"]!.GetValue<long>();
        Assert(node["ranges"]![0]!["endTicks"]!.GetValue<long>() == durationTicks,
            "New results store normalized PCM end boundaries");

        // Reproduce the supplied 48-kHz M4A result: last end 208 ticks past duration.
        node["ranges"]![0]!["endTicks"] = durationTicks + 208;
        File.WriteAllText(path, node.ToJsonString());
        var reused = SilenceResultStore.LoadOrDetect(source, settings.GetSilenceOptions());
        Assert(reused.FromCache && reused.Ranges.Count == 1
            && reused.Ranges[0].End.Ticks == durationTicks,
            "A 208-tick EOF rounding difference must not trigger re-detection");

        node["ranges"]![0]!["endTicks"] = durationTicks + 210;
        File.WriteAllText(path, node.ToJsonString());
        Assert(SilenceResultStore.TryLoad(source, settings.GetSilenceOptions()) is null,
            "More than one sample beyond duration must remain invalid");
    }
    finally { Directory.Delete(folder, true); }
});

Check("Absent silence cache does not open the audio file", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-cache-missing-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var settings = new SilenceOptions();
        using (var locked = File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert(SilenceResultStore.TryLoadVerified(source, settings) is null,
                "Missing cache must be detected without opening the exclusively locked audio");
        }
        Assert(SilenceResultStore.LoadOrDetect(source, settings).Saved);
        Assert(SilenceResultStore.TryLoadVerified(source, settings) is { FromCache: true });
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            bool canceled = false;
            try { SilenceResultStore.TryLoadVerified(source, settings, cancellation.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Assert(canceled, "Cache lookup still honors cancellation");
        }
    }
    finally { Directory.Delete(folder, true); }
});

Check("Silence tasks distinguish playing analysis from selected cache checks", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-tasks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string playing = Path.Combine(folder, "playing.wav");
        string selected = Path.Combine(folder, "selected.wav");
        WaveFileWriter.CreateWaveFile16(playing, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        WaveFileWriter.CreateWaveFile16(selected, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var tasks = new SilenceTasks();
        var settings = new SilenceOptions();
        int starts = 0, completions = 0;
        tasks.AnalysisStarted += _ => starts++;
        tasks.AnalysisCompleted += _ => completions++;
        tasks.CheckTrimAvailability(selected, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(!tasks.CanTrimSelected && !File.Exists(SilenceResultStore.GetPath(selected)));
        tasks.StartAnalysis(playing, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(tasks.AnalysisReady && !tasks.IsAnalyzing && starts == 1 && completions == 1);
        Assert(tasks.FindNext(TimeSpan.Zero, 200) is not null && !tasks.CanTrimSelected);
        tasks.StartAnalysis(playing, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(tasks.AnalysisReady && starts == 1 && completions == 1, "Cache hit has no progress notification");
        tasks.CheckTrimAvailability(playing, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(tasks.CanTrimSelected);
        tasks.CancelPending();
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(!tasks.AnalysisReady && !tasks.CanTrimSelected && tasks.FindNext(TimeSpan.Zero, 200) is null);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Unreadable silence cache falls back to verified in-memory detection without overwriting it", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-cache-locked-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var options = new SilenceOptions();
        Assert(SilenceResultStore.LoadOrDetect(source, options).Saved);
        string cache = SilenceResultStore.GetPath(source);
        byte[] original = File.ReadAllBytes(cache);
        using (var locked = File.Open(cache, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert(SilenceResultStore.TryLoadVerified(source, options) is null);
            var tasks = new SilenceTasks();
            SilenceAnalysisSummary? summary = null;
            Exception? failure = null;
            int starts = 0;
            tasks.AnalysisStarted += _ => starts++;
            tasks.AnalysisCompleted += result => summary = result;
            tasks.AnalysisFailed += ex => failure = ex;
            tasks.StartAnalysis(source, options);
            tasks.WaitForPendingAsync().GetAwaiter().GetResult();
            Assert(failure is null && tasks.AnalysisReady && !tasks.IsAnalyzing && starts == 1
                && summary is { Saved: false, RangeCount: 1, CutCount: 0 }
                && tasks.FindNext(TimeSpan.Zero, 200) is not null,
                "Locked cache must not disable valid in-memory navigation");
            tasks.CheckTrimAvailability(source, options);
            tasks.WaitForPendingAsync().GetAwaiter().GetResult();
            Assert(!tasks.CanTrimSelected);
        }
        Assert(File.ReadAllBytes(cache).SequenceEqual(original), "Locked cache was modified");
        Assert(Directory.GetFiles(Path.GetDirectoryName(cache)!).Length == 1, "Temporary cache leaked");
        Assert(SilenceResultStore.TryLoadVerified(source, options) is { FromCache: true });
    }
    finally { Directory.Delete(folder, true); }
});

Check("Source validation failure never becomes a cache-only save failure", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-source-invalid-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var options = new SilenceOptions();
        var detected = SilenceResultStore.LoadOrDetect(source, options);
        string cache = SilenceResultStore.GetPath(source);
        byte[] original = File.ReadAllBytes(cache);
        void Reject()
        {
            bool rejected = false;
            try { SilenceResultStore.TrySave(source, detected.Fingerprint, options, detected.Ranges, CancellationToken.None); }
            catch (IOException) { rejected = true; }
            Assert(rejected, "An unverifiable source must not yield an in-memory success");
        }
        // A source change after detection must not overwrite a previous result.
        File.SetLastWriteTimeUtc(source, File.GetLastWriteTimeUtc(source).AddSeconds(4));
        Reject();
        Assert(File.ReadAllBytes(cache).SequenceEqual(original));
        File.Delete(source);
        Reject();
        Assert(File.ReadAllBytes(cache).SequenceEqual(original));
        Assert(Directory.GetFiles(Path.GetDirectoryName(cache)!).Length == 1);

        // A failed cache staging operation must still validate the source.
        Directory.Delete(Path.GetDirectoryName(cache)!, true);
        File.WriteAllText(Path.GetDirectoryName(cache)!, "blocked");
        Reject();
        Assert(File.ReadAllText(Path.GetDirectoryName(cache)!) == "blocked");
    }
    finally { Directory.Delete(folder, true); }
});

Check("Analysis uses its initial cache fingerprint and rejects a changed source before publishing", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-source-change-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var options = new SilenceOptions();
        Assert(SilenceResultStore.LoadOrDetect(source, options).Saved);
        string cache = SilenceResultStore.GetPath(source);
        byte[] original = File.ReadAllBytes(cache);
        var tasks = new SilenceTasks();
        Exception? failure = null;
        int completed = 0;
        tasks.AnalysisStarted += _ => File.SetLastWriteTimeUtc(source, File.GetLastWriteTimeUtc(source).AddSeconds(4));
        tasks.AnalysisFailed += ex => failure = ex;
        tasks.AnalysisCompleted += _ => completed++;
        tasks.StartAnalysis(source, options with { FrameMilliseconds = 20 });
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        Assert(failure is IOException && completed == 0 && !tasks.AnalysisReady && !tasks.IsAnalyzing
            && tasks.FindNext(TimeSpan.Zero, 200) is null);
        Assert(File.ReadAllBytes(cache).SequenceEqual(original), "Stale analysis overwrote old cache");
        Assert(Directory.GetFiles(Path.GetDirectoryName(cache)!).Length == 1);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Silence trim stays active through output commit", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-task-trim-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var tasks = new SilenceTasks();
        var settings = new SilenceOptions();
        tasks.StartAnalysis(source, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        tasks.CheckTrimAvailability(source, settings);
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
        string? output = null;
        tasks.TrimAsync(source, settings, result =>
        {
            Assert(tasks.IsTrimming && File.Exists(result.OutputPath));
            output = result.OutputPath;
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
        Assert(!tasks.IsTrimming && output is not null && File.Exists(output));
        tasks.CancelPending();
        tasks.WaitForPendingAsync().GetAwaiter().GetResult();
    }
    finally { Directory.Delete(folder, true); }
});

Check("Uncompressible silence does not create an output file", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "silence-short-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    string path = Path.Combine(folder, "short.wav");
    try
    {
        WaveFileWriter.CreateWaveFile16(path, new Samples(Signal(100, 700, 100), 1000, 1, int.MaxValue));
        bool rejected = false;
        try { SilenceTrimmer.TrimAsync(path, new SilenceOptions()).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && Directory.GetFiles(folder).Length == 1);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Trim WAV output is separately saved, validated, and never overwritten", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "audio-trim-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    string source = Path.Combine(folder, "sample.wav");
    try
    {
        float[] input = Signal(100, 7000, 100);
        WaveFileWriter.CreateWaveFile16(source, new Samples(input, 1000, 1, int.MaxValue));
        byte[] original = File.ReadAllBytes(source);
        SilenceTrimResult trimmed = SilenceTrimmer.TrimAsync(source, new SilenceOptions()).GetAwaiter().GetResult();
        Assert(trimmed.TrimmedRangeCount == 1 && Math.Abs(trimmed.RemovedDuration.TotalSeconds - 5) < 0.01);
        Assert(trimmed.OutputPath == Path.Combine(folder, "sample.new.wav"));
        Assert(File.ReadAllBytes(source).SequenceEqual(original), "Original source modified");
        using (var output = new AudioFileReader(trimmed.OutputPath))
            Assert(Math.Abs(output.TotalTime.TotalSeconds - 2.2) < 0.02);
        Assert(trimmed.OutputSilenceSaved, "Re-encoded output must have its own silence result");
        Assert(File.Exists(SilenceResultStore.GetPath(source)), "Source has independent silent_segments.json");
        Assert(File.Exists(SilenceResultStore.GetPath(trimmed.OutputPath)), "Output has independent silent_segments.json");
        byte[] firstOutput = File.ReadAllBytes(trimmed.OutputPath);
        byte[] firstCache = File.ReadAllBytes(SilenceResultStore.GetPath(trimmed.OutputPath));
        var second = SilenceTrimmer.TrimAsync(source, new SilenceOptions()).GetAwaiter().GetResult();
        var third = SilenceTrimmer.TrimAsync(source, new SilenceOptions()).GetAwaiter().GetResult();
        Assert(second.OutputPath == Path.Combine(folder, "sample.new (1).wav"));
        Assert(third.OutputPath == Path.Combine(folder, "sample.new (2).wav"));
        Assert(second.OutputSilenceSaved && third.OutputSilenceSaved && Directory.GetFiles(folder).Length == 4,
            "Numbered files coexist with independent results");
        File.Delete(second.OutputPath);
        var reusedSlot = SilenceTrimmer.TrimAsync(source, new SilenceOptions()).GetAwaiter().GetResult();
        Assert(reusedSlot.OutputPath == second.OutputPath && reusedSlot.OutputSilenceSaved,
            "Smallest available numbered slot is used without preserving stale coordinates");
        Assert(File.ReadAllBytes(source).SequenceEqual(original), "Repeated trim changed original audio");
        Assert(File.ReadAllBytes(trimmed.OutputPath).SequenceEqual(firstOutput)
            && File.ReadAllBytes(SilenceResultStore.GetPath(trimmed.OutputPath)).SequenceEqual(firstCache),
            "Repeated trim overwrote existing audio or its cache");
    }
    finally { Directory.Delete(folder, true); }
});
Check("Trim commit honors cancellation and preserves occupied names and committed files", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "trim-commit-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        string occupied = Path.Combine(folder, "lesson.new.wav");
        string temporary = Path.Combine(folder, ".lesson.new." + Guid.NewGuid().ToString("N") + ".wav");
        string next = Path.Combine(folder, "lesson.new (1).wav");
        byte[] original = [1, 2, 3, 4], existing = [5, 6, 7, 8], output = [9, 10, 11, 12];
        File.WriteAllBytes(source, original);
        File.WriteAllBytes(occupied, existing);
        File.WriteAllBytes(temporary, output);

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            bool rejected = false;
            try { SilenceTrimmer.CommitOutput(temporary, folder, "lesson", ".wav", canceled.Token); }
            catch (OperationCanceledException) { rejected = true; }
            Assert(rejected && !File.Exists(next) && File.ReadAllBytes(temporary).SequenceEqual(output),
                "Canceled commit must not move the staged file");
            Assert(File.ReadAllBytes(source).SequenceEqual(original) && File.ReadAllBytes(occupied).SequenceEqual(existing));
        }

        using var active = new CancellationTokenSource();
        Assert(SilenceTrimmer.CommitOutput(temporary, folder, "lesson", ".wav", active.Token) == next);
        active.Cancel();
        Assert(!File.Exists(temporary) && File.ReadAllBytes(next).SequenceEqual(output)
            && File.ReadAllBytes(source).SequenceEqual(original) && File.ReadAllBytes(occupied).SequenceEqual(existing),
            "Successful commit must preserve the original and occupied destination");
    }
    finally { Directory.Delete(folder, true); }
});

Check("Canceled trim leaves original audio and existing output untouched", () =>
{
    string folder = Path.Combine(Path.GetTempPath(), "trim-cancel-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "lesson.wav");
        WaveFileWriter.CreateWaveFile16(source, new Samples(Signal(100, 4500, 100), 1000, 1, int.MaxValue));
        var options = new SilenceOptions();
        var existing = SilenceTrimmer.TrimAsync(source, options).GetAwaiter().GetResult();
        byte[] original = File.ReadAllBytes(source);
        byte[] output = File.ReadAllBytes(existing.OutputPath);
        string sourceCache = SilenceResultStore.GetPath(source);
        string outputCache = SilenceResultStore.GetPath(existing.OutputPath);
        byte[] originalCache = File.ReadAllBytes(sourceCache), existingCache = File.ReadAllBytes(outputCache);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool rejected = false;
        try { SilenceTrimmer.TrimAsync(source, options, cancellation.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { rejected = true; }
        Assert(rejected && Directory.GetFiles(folder).Length == 2
            && Directory.GetFiles(Path.GetDirectoryName(sourceCache)!).Length == 2);
        Assert(File.ReadAllBytes(source).SequenceEqual(original)
            && File.ReadAllBytes(existing.OutputPath).SequenceEqual(output)
            && File.ReadAllBytes(sourceCache).SequenceEqual(originalCache)
            && File.ReadAllBytes(outputCache).SequenceEqual(existingCache),
            "Canceled trim changed previously committed files");
    }
    finally { Directory.Delete(folder, true); }
});

Check("FFmpeg concat list retains original time ranges and escapes apostrophes", () =>
{
    var cuts = new List<SilenceCut>
    {
        new(1000, 2000, 7000, 8000),
        new(9000, 10000, 15000, 16000)
    };
    string source = Path.Combine(Path.GetTempPath(), "O'Brien 课程.m4a");
    string text = FfmpegM4aTrimmer.BuildConcat(source, cuts, 1000, 18);
    Assert(text.StartsWith("ffconcat version 1.0\n"));
    Assert(text.Contains("O'\\''Brien 课程.m4a"));
    Assert(text.Contains("inpoint 0\noutpoint 2\n"));
    Assert(text.Contains("inpoint 7\noutpoint 10\n"));
    Assert(text.Contains("inpoint 15\noutpoint 18\n"));
    Assert(text.Split("file '").Length == 4);
    Assert(FfmpegM4aTrimmer.ExecutablePath.EndsWith(
        Path.Combine("runtimes", "ffmpeg", "win-x64", "bin", "ffmpeg.exe")));
});
Check("Missing FFmpeg reports the setup TXT without invoking an encoder", () =>
{
    if (File.Exists(FfmpegM4aTrimmer.ExecutablePath)) return; // local machine may have optional tools
    string folder = Path.Combine(Path.GetTempPath(), "missing-ffmpeg-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        string source = Path.Combine(folder, "source.m4a");
        bool missing = false;
        try
        {
            FfmpegM4aTrimmer.Trim(source, Path.Combine(folder, "out.m4a"),
                new List<SilenceCut>(), 48000, 2, CancellationToken.None);
        }
        catch (FfmpegUnavailableException ex)
        {
            missing = ex.Message.Contains("FFmpeg-Setup.txt");
        }
        Assert(missing && Directory.GetFiles(folder).Length == 0);
    }
    finally { Directory.Delete(folder, true); }
});

Check("Trim plan keeps equal sides and drops only middle", () =>
{
    var silence = new List<SilenceRange> { new() { Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(8) } };
    var cuts = SilenceTrimmer.PlanCuts(silence, 1000, 2.000m);
    Assert(cuts.Count == 1 && cuts[0].SilenceStart == 1000
        && cuts[0].CutStart == 2000 && cuts[0].CutEnd == 7000 && cuts[0].SilenceEnd == 8000);
    Assert(SilenceTrimmer.PlanCuts(silence, 1000, 7.000m).Count == 0);
    Assert(SilenceTrimmer.PlanCuts(silence, 1000, 8.000m).Count == 0);
});
Check("Trim eligibility shares exact frame rounding and full range validation", () =>
{
    SilenceRange Range(long start, long end) => new()
    {
        Start = TimeSpan.FromTicks(start), End = TimeSpan.FromTicks(end)
    };
    // For 1000 Hz, one sample is 10000 ticks. Away-from-zero rounding
    // at each endpoint determines whether a cut is strictly longer.
    var cases = new[]
    {
        (Ranges: Array.Empty<SilenceRange>(), Rate: 1000, Allowed: 2m, Expected: false),
        (Ranges: new[] { Range(0, 20000000) }, Rate: 1000, Allowed: 2m, Expected: false),
        (Ranges: new[] { Range(0, 20004999) }, Rate: 1000, Allowed: 2m, Expected: false),
        (Ranges: new[] { Range(0, 20005000) }, Rate: 1000, Allowed: 2m, Expected: true),
        (Ranges: new[] { Range(5000, 20005000) }, Rate: 1000, Allowed: 2m, Expected: false),
        (Ranges: new[] { Range(0, 20005000) }, Rate: 1000, Allowed: 2.0005m, Expected: false),
        (Ranges: new[] { Range(0, 20015000) }, Rate: 1000, Allowed: 2.0005m, Expected: true),
        (Ranges: new[] { Range(0, 30000000), Range(30000000, 31000000) }, Rate: 44100, Allowed: 2m, Expected: true),
        (Ranges: new[] { Range(0, 30000000) }, Rate: 48000, Allowed: decimal.MaxValue, Expected: false),
    };
    foreach (var item in cases)
    {
        bool eligible = SilenceTrimmer.HasCuts(item.Ranges, item.Rate, item.Allowed);
        Assert(eligible == item.Expected
            && eligible == (SilenceTrimmer.PlanCuts(item.Ranges, item.Rate, item.Allowed).Count > 0));
    }

    Type? Failure(Action action)
    {
        try { action(); return null; }
        catch (Exception ex) { return ex.GetType(); }
    }
    var invalid = new[]
    {
        (Ranges: new[] { Range(0, 30000000), Range(29000000, 40000000) }, Rate: 1000, Allowed: 2m, Error: typeof(InvalidDataException)),
        (Ranges: new[] { Range(0, 30000000), Range(40000000, 35000000) }, Rate: 1000, Allowed: 2m, Error: typeof(InvalidDataException)),
        (Ranges: new[] { Range(-10000, 30000000) }, Rate: 1000, Allowed: 2m, Error: typeof(InvalidDataException)),
        (Ranges: Array.Empty<SilenceRange>(), Rate: 0, Allowed: 2m, Error: typeof(ArgumentOutOfRangeException)),
        (Ranges: Array.Empty<SilenceRange>(), Rate: 1000, Allowed: 0m, Error: typeof(ArgumentOutOfRangeException)),
        (Ranges: new[] { Range(0, TimeSpan.MaxValue.Ticks) }, Rate: int.MaxValue, Allowed: 2m, Error: typeof(OverflowException)),
    };
    foreach (var item in invalid)
        Assert(Failure(() => SilenceTrimmer.HasCuts(item.Ranges, item.Rate, item.Allowed)) == item.Error
            && Failure(() => SilenceTrimmer.PlanCuts(item.Ranges, item.Rate, item.Allowed)) == item.Error);
});

Check("Trim output keeps all speech and frame count", () =>
{
    const int rate = 1000;
    float[] samples = Signal(100, 7000, 100);
    var silence = Detect(samples, rate);
    var cuts = SilenceTrimmer.PlanCuts(silence, rate, 2m);
    var provider = new TrimSampleProvider(new Samples(samples, rate, 1, 8192), cuts, CancellationToken.None);
    var result = new List<float>();
    float[] block = new float[257];
    int read;
    while ((read = provider.Read(block, 0, block.Length)) > 0)
        result.AddRange(block.Take(read));
    Assert(result.Count == 2200, "Unexpected output sample length");
    Assert(result.Take(100).All(x => x == 0.5f));
    Assert(result.Skip(2100).All(x => x == 0.5f));
});
Check("Fade reaches zero at both sides of the join", () =>
{
    float[] input = Enumerable.Repeat(0.001f, 7000).ToArray();
    var ranges = new List<SilenceRange> { new() { Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(7) } };
    var cuts = SilenceTrimmer.PlanCuts(ranges, 1000, 2m);
    var provider = new TrimSampleProvider(new Samples(input, 1000, 1, 8192), cuts, CancellationToken.None);
    float[] result = new float[2000];
    int written = 0, n;
    while (written < result.Length && (n = provider.Read(result, written, result.Length - written)) > 0) written += n;
    Assert(written == 2000);
    Assert(result[989] > result[995] && result[999] == 0f);
    Assert(result[1000] == 0f && result[1005] > result[1001] && result[1010] > 0f);
});
var ranges = new List<SilenceRange> { new() { Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(2) }, new() { Start = TimeSpan.FromSeconds(3), End = TimeSpan.FromSeconds(4) } };
Check("Next excludes exactly 200 ms", () => Assert(SilenceDetector.FindNext(ranges, TimeSpan.FromMilliseconds(1300)) == TimeSpan.FromMilliseconds(3500)));
Check("Next outside tolerance", () => Assert(SilenceDetector.FindNext(ranges, TimeSpan.FromMilliseconds(1299)) == TimeSpan.FromMilliseconds(1500)));
Check("Previous excludes exactly 200 ms", () => Assert(SilenceDetector.FindPrevious(ranges, TimeSpan.FromMilliseconds(3700)) == TimeSpan.FromMilliseconds(1500)));
Check("Previous outside tolerance", () => Assert(SilenceDetector.FindPrevious(ranges, TimeSpan.FromMilliseconds(3701)) == TimeSpan.FromMilliseconds(3500)));

Check("Custom navigation tolerance is used", () =>
{
    var settings = new AppSettings { NavigationToleranceMilliseconds = 1 };
    Assert(SilenceDetector.FindNext(ranges, TimeSpan.FromMilliseconds(1300), settings.NavigationToleranceMilliseconds) == TimeSpan.FromMilliseconds(1500));
    Assert(SilenceDetector.FindPrevious(ranges, TimeSpan.FromMilliseconds(1700), settings.NavigationToleranceMilliseconds) == TimeSpan.FromMilliseconds(1500));
});
Check("Navigation tolerance must be positive", () =>
{
    var settings = new AppSettings { NavigationToleranceMilliseconds = 0 };
    bool failed = false;
    try { settings.Validate(); }
    catch (ArgumentOutOfRangeException) { failed = true; }
    Assert(failed);
    failed = false;
    try { SilenceDetector.FindNext(ranges, TimeSpan.Zero, 0); }
    catch (ArgumentOutOfRangeException) { failed = true; }
    Assert(failed);
});
Check("No next retains position", () => Assert(SilenceDetector.FindNext(ranges, TimeSpan.FromSeconds(4)) is null));
Check("No previous retains position", () => Assert(SilenceDetector.FindPrevious(ranges, TimeSpan.Zero) is null));
Check("Empty navigation", () =>
{
    var empty = new List<SilenceRange>();
    Assert(SilenceDetector.FindNext(empty, TimeSpan.Zero) is null && SilenceDetector.FindPrevious(empty, TimeSpan.Zero) is null);
});

string audioFolder = Path.GetFullPath(Environment.GetEnvironmentVariable("AUDIOPLAYER_TEST_AUDIO_DIRECTORY") ?? "audio");
string? sampleMp3 = Directory.Exists(audioFolder)
    ? Directory.GetFiles(audioFolder, "*.mp3").FirstOrDefault()
    : null;

string fixture = Path.Combine(AppContext.BaseDirectory, "fixtures-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
try
{
    foreach (string name in new[] { "10.mp3", "2.MP3", "01.mp3", "3.mp3" })
        File.WriteAllText(Path.Combine(fixture, name), "not an mp3");

    Directory.CreateDirectory(Path.Combine(fixture, "nested"));
    File.WriteAllText(Path.Combine(fixture, "nested", "4.mp3"), "not an mp3");

    Directory.CreateDirectory(Path.Combine(fixture, "Book 9"));
    Directory.CreateDirectory(Path.Combine(fixture, "Book 10", "deep"));
    File.WriteAllText(Path.Combine(fixture, "Book 9", "2.wav"), "broken WAV fixture");
    File.WriteAllText(Path.Combine(fixture, "Book 10", "deep", "2.m4a"), "broken M4A fixture");
    File.WriteAllText(Path.Combine(fixture, "nested", "ignore.txt"), "not audio");

    Check("Recursive scan, supported extensions and natural relative-path order", () =>
    {
        var tracks = AudioLibrary.LoadFolder(fixture);
        Assert(tracks.Select(t => Path.GetRelativePath(fixture, t.FilePath)).SequenceEqual(new[]
        {
            "01.mp3", "2.MP3", "3.mp3", "10.mp3",
            Path.Combine("Book 9", "2.wav"), Path.Combine("Book 10", "deep", "2.m4a"),
            Path.Combine("nested", "4.mp3")
        }));
        Assert(tracks.All(t => t.DisplayName == Path.GetFileNameWithoutExtension(t.FilePath)));
        Assert(tracks.All(t => t.RowToolTip.StartsWith(Path.GetDirectoryName(t.FilePath)!))); 
        var tooltipTrack = new AudioTrack { FilePath = Path.Combine(fixture, "媒体文件.mp3") };
        Assert(tooltipTrack.RowToolTip == fixture);
    });

    Check("Recursive scan and restore use configurable exact folder exclusions", () =>
    {
        string root = Path.Combine(fixture, "exclusion");
        string[] excluded = { Path.Combine(root, "audio", "word.mp3"),
            Path.Combine(root, "Book", "Audio", "deep", "word.m4a"),
            Path.Combine(root, "video", "nested", "clip.wav"), Path.Combine(root, "Book", "中文 文件夹", "word.mp3") };
        string[] included = { Path.Combine(root, "audio.mp3"),
            Path.Combine(root, "AudioBooks", "book.wav"),
            Path.Combine(root, "Book", "audio-files", "lesson.mp3") };
        try
        {
            foreach (string path in excluded.Concat(included))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "metadata fixture");
            }
            var settings = new AppSettings { ExcludedFolderNames = " audio , video; AUDIO；中文 文件夹， " };
            var names = settings.GetExcludedFolderNames();
            Assert(names.Count == 3 && names.Contains("Audio") && names.Contains("中文 文件夹"));
            Assert(new AppSettings().GetExcludedFolderNames().Count == 0);
            Assert(AudioLibrary.LoadFolder(root).Count == included.Length + excluded.Length);
            var expected = included.ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert(AudioLibrary.LoadFolder(root, excludedNames: names).Select(t => t.FilePath).ToHashSet().SetEquals(expected));
            Assert(AudioLibrary.LoadPaths(root, excluded.Concat(included), restore: true, excludedNames: names)
                .Select(t => t.FilePath).ToHashSet().SetEquals(expected));
            Assert(excluded.All(path => !AudioLibrary.IsPlaylistPath(root, path, names)));
            Assert(AudioLibrary.LoadFolder(Path.Combine(root, "audio"), excludedNames: names).Count == 1);
        }
        finally { Directory.Delete(root, true); }
    });

    Check("Playlist JSON uses executable stem, preserves full paths and replaces safely", () =>
    {
        string path = PlaylistStore.GetFilePath(Path.Combine(fixture, "Renamed Player.exe"));
        var store = new PlaylistStore(path);
        Assert(Path.GetFileName(path) == "Renamed Player.playlist.json" && store.Load() is null);
        var files = AudioLibrary.LoadFolder(fixture).Select(t => t.FilePath).ToArray();
        store.Save(fixture, files);
        var saved = store.Load()!;
        Assert(saved.RootFolder == fixture && saved.Files.SequenceEqual(files));
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            Assert(json.RootElement.GetProperty("rootFolder").GetString() == fixture
                && json.RootElement.GetProperty("files").GetArrayLength() == files.Length);
        var restored = AudioLibrary.LoadPaths(fixture, files.Concat(new[] { files[0], Path.Combine(fixture, "..", "outside.wav") }));
        Assert(restored.Count == files.Length);
        store.Save(null, Array.Empty<string>());
        Assert(store.Load() is { RootFolder: null, Files.Length: 0 });
        Assert(!Directory.EnumerateFiles(fixture, "*.tmp").Any());
        foreach (string invalid in new[] { "{broken", "null", "{}", "{\"rootFolder\":null,\"files\":[\"relative.mp3\"]}" })
        {
            File.WriteAllText(path, invalid);
            bool rejected = false;
            try { store.Load(); }
            catch (System.Text.Json.JsonException) { rejected = true; }
            Assert(rejected && File.ReadAllText(path) == invalid);
        }
        string chineseRoot = Path.Combine(fixture, "英语学习");
        string chineseFile = Path.Combine(chineseRoot, "剑桥雅思.mp3");
        store.Save(chineseRoot, new[] { chineseFile });
        string readableJson = File.ReadAllText(path);
        Assert(readableJson.Contains("英语学习") && readableJson.Contains("剑桥雅思") &&
            store.Load()!.Files.SequenceEqual(new[] { chineseFile }));
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(
            new { rootFolder = chineseRoot, files = new[] { chineseFile } }));
        Assert(store.Load()!.Files.SequenceEqual(new[] { chineseFile }));
        File.Delete(path);
    });

    Check("Playlist save failure preserves prior JSON", () =>
    {
        string path = Path.Combine(fixture, "locked.playlist.json");
        var store = new PlaylistStore(path);
        store.Save(fixture, new[] { Path.Combine(fixture, "01.mp3") });
        string old = File.ReadAllText(path);
        using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool rejected = false;
            try { store.Save(null, Array.Empty<string>()); }
            catch (IOException) { rejected = true; }
            Assert(rejected);
        }
        Assert(File.ReadAllText(path) == old && !Directory.EnumerateFiles(fixture, "*.tmp").Any());
        File.Delete(path);
    });

    Check("Playlist module owns read-only tracks, scan, insertion and saved restoration", () =>
    {
        string root = Path.Combine(fixture, "playlist-module");
        string savedPath = Path.Combine(fixture, "module.playlist.json");
        var store = new PlaylistStore(savedPath);
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "skip" };
        Directory.CreateDirectory(Path.Combine(root, "skip"));
        string original = Path.Combine(root, "10.mp3");
        string added = Path.Combine(root, "2.mp3");
        string omitted = Path.Combine(root, "skip", "1.mp3");
        File.WriteAllText(original, "metadata fixture");
        File.WriteAllText(omitted, "metadata fixture");
        try
        {
            using var playlist = new Playlist(store);
            Assert(playlist.LoadFolderAsync(root, excluded).GetAwaiter().GetResult());
            Assert(playlist.RootFolder == root && playlist.Tracks.Count == 1);
            Assert(((ICollection<AudioTrack>)playlist.Tracks).IsReadOnly);
            File.WriteAllText(added, "metadata fixture");
            playlist.AddFile(added, excluded);
            playlist.AddFile(added, excluded);
            playlist.AddFile(omitted, excluded);
            playlist.AddFile(Path.Combine(fixture, "01.mp3"), excluded);
            Assert(playlist.Tracks.Select(track => track.FilePath).SequenceEqual(new[] { added, original }));
            Assert(store.Load()!.Files.SequenceEqual(new[] { added, original }));
            File.Delete(original);
            File.WriteAllText(Path.Combine(root, "3.mp3"), "not in saved playlist");
            using var restored = new Playlist(store);
            Assert(restored.RestoreAsync(excluded).GetAwaiter().GetResult());
            Assert(restored.RootFolder == root && restored.Tracks.Single().FilePath == added);
            Assert(store.Load()!.Files.SequenceEqual(new[] { added }));
        }
        finally { Directory.Delete(root, true); File.Delete(savedPath); }
    });

    Check("Playlist removal preserves files, saved selection and root; refresh restores removed paths", () =>
    {
        string root = Path.Combine(fixture, "playlist-removal");
        string savedPath = Path.Combine(fixture, "removal.playlist.json");
        var store = new PlaylistStore(savedPath);
        var excluded = new HashSet<string>();
        Directory.CreateDirectory(root);
        string[] paths = new[] { "1.mp3", "2.mp3", "3.mp3", "4.new.mp3" }.Select(name => Path.Combine(root, name)).ToArray();
        foreach (string path in paths) File.WriteAllText(path, "metadata fixture");
        string scriptPath = Path.Combine(root, "script.json");
        string cachePath = SilenceResultStore.GetPath(paths[0]);
        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
        File.WriteAllText(scriptPath, "{\"filetype\":\"script\"}");
        File.WriteAllText(cachePath, "{\"ranges\":[]}");
        var protectedFiles = paths.Append(scriptPath).Append(cachePath)
            .ToDictionary(path => path, File.ReadAllBytes);
        try
        {
            using var playlist = new Playlist(store);
            Assert(playlist.LoadFolderAsync(root, excluded).GetAwaiter().GetResult());
            var removed = new[] { playlist.Tracks[0], playlist.Tracks[2] };
            playlist.RemoveTracks(removed);
            Assert(playlist.Tracks.Select(t => t.FilePath).SequenceEqual(new[] { paths[1], paths[3] }));
            Assert(store.Load()!.Files.SequenceEqual(new[] { paths[1], paths[3] }));
            using var restored = new Playlist(store);
            Assert(restored.RestoreAsync(excluded).GetAwaiter().GetResult());
            Assert(restored.Tracks.Count == 2);
            restored.RemoveTracks(restored.Tracks.ToArray());
            Assert(restored.Tracks.Count == 0 && store.Load() is { Files.Length: 0 } empty && empty.RootFolder == root);
            Assert(protectedFiles.All(file => File.ReadAllBytes(file.Key).SequenceEqual(file.Value)));
            using var emptyRestored = new Playlist(store);
            Assert(emptyRestored.RestoreAsync(excluded).GetAwaiter().GetResult());
            Assert(emptyRestored.Tracks.Count == 0 && emptyRestored.RootFolder == root);
            Assert(restored.LoadFolderAsync(root, excluded).GetAwaiter().GetResult() && restored.Tracks.Count == 4);
            using (var locked = File.Open(savedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var errors = new List<string>();
                restored.Error += errors.Add;
                restored.RemoveTracks(new[] { restored.Tracks[0] });
                Assert(restored.Tracks.Count == 3 && errors.Count == 1 && store.Load()!.Files.SequenceEqual(paths));
            }
        }
        finally { Directory.Delete(root, true); File.Delete(savedPath); }
    });

    Check("Playlist full removal clears once and rejects false full selections", () =>
    {
        string root = Path.Combine(fixture, "playlist-bulk");
        string savedPath = Path.Combine(fixture, "bulk.playlist.json");
        Directory.CreateDirectory(root);
        string[] paths = Enumerable.Range(1, 8).Select(i => Path.Combine(root, i + ".mp3")).ToArray();
        foreach (string path in paths) File.WriteAllText(path, "metadata fixture");
        try
        {
            var store = new PlaylistStore(savedPath);
            using var playlist = new Playlist(store);
            Assert(playlist.LoadFolderAsync(root, new HashSet<string>()).GetAwaiter().GetResult());
            var original = playlist.Tracks.ToArray();
            var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            ((System.Collections.Specialized.INotifyCollectionChanged)playlist.Tracks).CollectionChanged +=
                (_, e) => changes.Add(e.Action);

            // Equal input count alone must not be interpreted as a full selection.
            var falseFull = original.Take(6).Append(original[0]).Append(new AudioTrack { FilePath = paths[7] }).ToArray();
            playlist.RemoveTracks(falseFull);
            Assert(playlist.Tracks.SequenceEqual(original.Skip(6)) && store.Load()!.Files.SequenceEqual(paths.Skip(6)));
            Assert(changes.Count == 6 && changes.All(action => action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove));

            changes.Clear();
            playlist.RemoveTracks(playlist.Tracks.Reverse().ToArray());
            Assert(playlist.Tracks.Count == 0 && changes.SequenceEqual(new[] {
                System.Collections.Specialized.NotifyCollectionChangedAction.Reset }));
            Assert(store.Load() is { Files.Length: 0 } empty && empty.RootFolder == root);
            Assert(paths.All(File.Exists), "Source media must remain after collection reset.");
            changes.Clear();
            string saved = File.ReadAllText(savedPath);
            playlist.RemoveTracks(Array.Empty<AudioTrack>());
            Assert(changes.Count == 0 && File.ReadAllText(savedPath) == saved);
        }
        finally { Directory.Delete(root, true); File.Delete(savedPath); }
    });

    Check("Cached relative sorting keys preserve natural path ordering", () =>
    {
        string root = Path.Combine(fixture, "sort-keys");
        string[] names = { "chapter10/lesson2.mp3", "chapter2/lesson10.mp3", "chapter2/lesson02.mp3",
            "chapter2/lesson2.mp3", "chapter2/lesson999999999999999999999999.mp3",
            "chapter2/lesson1000000000000000000000000.mp3", "Chapter1/中文3.mp3", "Chapter1/中文12.mp3",
            "root10.MP3", "root2.mp3", "root02.mp3", "课2/1.m4a", "课10/1.wav" };
        string[] paths = names.Select(name => Path.GetFullPath(Path.Combine(root, name))).ToArray();
        string[] expected = paths.ToArray();
        Array.Sort(expected, (left, right) => AudioLibrary.ComparePaths(root, left, right));
        try
        {
            foreach (string path in paths)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "metadata fixture");
            }
            Assert(AudioLibrary.LoadPaths(root, paths.Reverse()).Select(t => t.FilePath).SequenceEqual(expected));
            Assert(AudioLibrary.LoadFolder(root).Select(t => t.FilePath).SequenceEqual(expected));
            Assert(AudioLibrary.LoadPaths(root, paths, restore: true).Select(t => t.FilePath).SequenceEqual(expected));
        }
        finally { Directory.Delete(root, true); }
    });

    Check("Playlist module preserves saved state on cancellation and clears it on scan failure", () =>
    {
        string path = Path.Combine(fixture, "module-cancel.playlist.json");
        var store = new PlaylistStore(path);
        var excluded = new HashSet<string>();
        try
        {
            using (var playlist = new Playlist(store))
            {
                Assert(playlist.LoadFolderAsync(fixture, excluded).GetAwaiter().GetResult());
                string old = File.ReadAllText(path);
                playlist.CancelPending();
                try { playlist.LoadFolderAsync(fixture, excluded).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                Assert(File.ReadAllText(path) == old);
            }
            using var next = new Playlist(store);
            Assert(next.RestoreAsync(excluded).GetAwaiter().GetResult());
            bool failed = false;
            try { next.LoadFolderAsync(Path.Combine(fixture, "absent"), excluded).GetAwaiter().GetResult(); }
            catch (DirectoryNotFoundException) { failed = true; }
            Assert(failed && next.RootFolder is null && next.Tracks.Count == 0);
            Assert(store.Load() is { RootFolder: null, Files.Length: 0 });
        }
        finally { File.Delete(path); }
    });

    Check("Playlist module reports save failure without discarding in-memory tracks", () =>
    {
        string path = Path.Combine(fixture, "module-locked.playlist.json");
        var store = new PlaylistStore(path);
        var excluded = new HashSet<string>();
        store.Save(null, Array.Empty<string>());
        string old = File.ReadAllText(path);
        try
        {
            using var playlist = new Playlist(store);
            var errors = new List<string>();
            playlist.Error += errors.Add;
            using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert(playlist.LoadFolderAsync(fixture, excluded).GetAwaiter().GetResult());
            Assert(playlist.RootFolder == fixture && playlist.Tracks.Count > 0);
            Assert(errors.Count == 1 && File.ReadAllText(path) == old);
        }
        finally { File.Delete(path); }
    });

    Check("Restore skips missing files and directories posing as audio", () =>
    {
        string fake = Path.Combine(fixture, "folder.wav");
        Directory.CreateDirectory(fake);
        try
        {
            var restored = AudioLibrary.LoadPaths(fixture, new[]
            {
                Path.Combine(fixture, "absent.mp3"), fake, Path.Combine(fixture, "01.mp3")
            }, restore: true);
            Assert(restored.Count == 1 && restored[0].DisplayName == "01");
        }
        finally { Directory.Delete(fake); }
    });

    Check("Recursive scan and restore exclude directory junctions", () =>
    {
        string junction = Path.Combine(fixture, "junction");
        string target = Path.Combine(fixture, "nested");
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{junction}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
        process.WaitForExit();
        Assert(process.ExitCode == 0, "Could not create junction fixture");
        try
        {
            Assert(!AudioLibrary.LoadFolder(fixture).Any(t => t.FilePath.StartsWith(junction + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
            Assert(AudioLibrary.LoadPaths(fixture, new[] { Path.Combine(junction, "4.mp3") }, restore: true).Count == 0);
        }
        finally { Directory.Delete(junction); }
    });

    Check("Recursive scan and restore honor cancellation", () =>
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool scanCanceled = false, restoreCanceled = false;
        try { AudioLibrary.LoadFolder(fixture, cancellation.Token); }
        catch (OperationCanceledException) { scanCanceled = true; }
        try { AudioLibrary.LoadPaths(fixture, new[] { Path.Combine(fixture, "01.mp3") }, cancellation.Token, restore: true); }
        catch (OperationCanceledException) { restoreCanceled = true; }
        Assert(scanCanceled && restoreCanceled);
    });

    Check("Folder scans ignore only in-progress trim audio", () =>
    {
        string id = Guid.NewGuid().ToString("N");
        foreach (string extension in new[] { ".wav", ".mp3", ".m4a" })
            File.WriteAllText(Path.Combine(fixture, "nested", ".lesson.new." + id + extension), "unfinished");
        string ordinary = "lesson.new." + id + ".wav";
        string unusual = ".lesson.new.not-a-guid.wav";
        File.WriteAllText(Path.Combine(fixture, ordinary), "ordinary audio name");
        File.WriteAllText(Path.Combine(fixture, unusual), "dot-prefixed audio name");

        var names = AudioLibrary.LoadFolder(fixture)
            .Select(track => Path.GetFileName(track.FilePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert(!names.Contains(".lesson.new." + id + ".wav")
            && !names.Contains(".lesson.new." + id + ".mp3")
            && !names.Contains(".lesson.new." + id + ".m4a")
            && names.Contains(ordinary) && names.Contains(unusual));
    });

    Check("Broken file retained with error and unknown duration", () =>
    {
        var track = AudioLibrary.LoadFolder(fixture).Single(t => Path.GetFileName(t.FilePath) == "3.mp3");
        Assert(track.LoadError is not null && track.Duration is null && track.DisplayName == "3" && track.DurationText == "未知");
    });

    Check("Metadata readers release broken files", () =>
    {
        AudioLibrary.LoadFolder(fixture);
        using var file = new FileStream(Path.Combine(fixture, "2.MP3"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert(file.Length > 0);
    });

    if (sampleMp3 is not null)
    {
        string valid = Path.Combine(fixture, "sample.mp3");
        File.Copy(sampleMp3, valid, true);

        using (var tags = TagLib.File.Create(valid))
        {
            tags.Tag.Title = "Test title";
            tags.Tag.Album = "Test album";
            tags.Save();
        }

        Check("Album and duration metadata; name uses filename", () =>
        {
            var track = AudioLibrary.LoadFolder(fixture).Single(t => Path.GetFileName(t.FilePath) == "sample.mp3");
            Assert(track.DisplayName == "sample" && track.Album == "Test album" && track.Duration > TimeSpan.Zero);
        });

        using (var tags = TagLib.File.Create(valid))
        {
            tags.Tag.Title = " ";
            tags.Tag.Album = null;
            tags.Save();
        }

        Check("Missing metadata falls back", () =>
        {
            var track = AudioLibrary.LoadFolder(fixture).Single(t => Path.GetFileName(t.FilePath) == "sample.mp3");
            Assert(track.DisplayName == "sample" && track.Album == "");
        });
    }
    else
    {
        Console.WriteLine("SKIP valid-MP3 metadata tests: add a local audio/*.mp3 file to enable them.");
    }

    Check("Missing folder reports error", () =>
    {
        try
        {
            AudioLibrary.LoadFolder(Path.Combine(fixture, "absent"));
            throw new Exception("No error");
        }
        catch (DirectoryNotFoundException)
        {
        }
    });
}
finally
{
    Directory.Delete(fixture, true);
}

Check("Active state follows playback flags", () =>
{
    var track = new AudioTrack { IsPaused = true };
    Assert(track.IsActive);
    track.IsPaused = false;
    Assert(!track.IsActive);
    track.IsPlaying = true;
    Assert(track.IsActive);
});

Check("Long duration formatting", () => Assert(AudioTrack.FormatTime(TimeSpan.FromSeconds(3661)) == "1:01:01"));

if (args.Contains("--report") && sampleMp3 is null)
    Console.WriteLine("SKIP --report: add local audio/*.mp3 files first.");
else if (args.Contains("--report"))
{
    string reportFolder = Path.GetFullPath("docs/test-results");
    Directory.CreateDirectory(reportFolder);
    var report = new System.Text.StringBuilder($"# 真实音频检测结果\n\n参数：{SilenceOptions.DefaultFrameMilliseconds} ms / "
        + $"{SilenceOptions.DefaultMinimumSilenceMilliseconds} ms / {SilenceOptions.DefaultSilenceThresholdDb} dBFS；"
        + $"导航容差 {SilenceOptions.DefaultNavigationToleranceMilliseconds} ms。\n\n"
        + "区间仅经自动数值检查，尚未经人工试听确认。\n\n");
    foreach (var track in AudioLibrary.LoadFolder(audioFolder))
    {
        Check("Real audio: " + track.DisplayName, () =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var found = SilenceDetector.Detect(track.FilePath);
            watch.Stop();
            using (var reader = new AudioFileReader(track.FilePath))
            {
                foreach (var r in found) Assert(r.Start >= TimeSpan.Zero && r.End <= reader.TotalTime + TimeSpan.FromMilliseconds(1) && r.End - r.Start >= TimeSpan.FromMilliseconds(SilenceOptions.DefaultMinimumSilenceMilliseconds));
                Assert(found.Count > 0);
            }
            using (var file = new FileStream(track.FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) Assert(file.Length > 0);
            report.AppendLine($"## {Path.GetFileName(track.FilePath)}\n\nAlbum：{track.Album}；标签时长：{track.Duration}；分析耗时：{watch.Elapsed.TotalMilliseconds:F1} ms；有效停顿：{found.Count}。\n");
            report.AppendLine("| 起点（秒） | 终点（秒） | 中点（秒） |\n|---:|---:|---:|");
            foreach (var r in found) report.AppendLine($"| {r.Start.TotalSeconds:F3} | {r.End.TotalSeconds:F3} | {r.Middle.TotalSeconds:F3} |");
            report.AppendLine();
        });
    }
    File.WriteAllText(Path.Combine(reportFolder, "silence-report.md"), report.ToString());
}

string? realTrimInput = Environment.GetEnvironmentVariable("AUDIOPLAYER_TEST_TRIM_FILE");
if (!string.IsNullOrWhiteSpace(realTrimInput))
{
    Check("Real WAV/MP3/M4A trim retains its source and output format", () =>
    {
        string source = Path.GetFullPath(realTrimInput);
        long initialLength = new FileInfo(source).Length;
        SilenceTrimResult trim = SilenceTrimmer.TrimAsync(source, new SilenceOptions()).GetAwaiter().GetResult();
        Assert(File.Exists(source) && File.Exists(trim.OutputPath));
        Assert(new FileInfo(source).Length == initialLength, "Original test input was changed");
        Assert(Path.GetExtension(trim.OutputPath).Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase));
        Assert(trim.TrimmedRangeCount > 0, "Real trimming input must contain compressible silence");
        Assert(trim.RemovedDuration >= TimeSpan.Zero);
        using var reader = new AudioFileReader(trim.OutputPath);
        Assert(reader.TotalTime > TimeSpan.Zero);
        Assert(Math.Abs((reader.TotalTime - trim.OutputDuration).TotalMilliseconds) < 10);
        Console.WriteLine($"REAL TRIM: {Path.GetFileName(source)}, sections={trim.TrimmedRangeCount}, " +
            $"removed={trim.RemovedDuration.TotalSeconds:F3}s, " +
            $"source={trim.OriginalDuration.TotalSeconds:F3}s, " +
            $"output={trim.OutputDuration.TotalSeconds:F3}s");
    });
}

try
{
    using var player = new PlayerEngine();
    await player.StopAsync(); await player.SeekAsync(TimeSpan.Zero); await player.PlayAsync(); player.Pause();
    Assert(!player.IsLoaded && player.PlaybackState == PlaybackState.Stopped);
    Console.WriteLine("PASS Unloaded playback actions"); passed++;
}
catch (Exception ex) { Console.WriteLine("FAIL Unloaded playback actions: " + ex.Message); failures++; }

if (args.Contains("--playback"))
{
    if (sampleMp3 is null)
    {
        Console.WriteLine("SKIP --playback: add local audio/*.mp3 files first.");
    }
    else
    {
        string playbackFixture = Path.Combine(AppContext.BaseDirectory, "playback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(playbackFixture);
        try
        {
            string path = Path.Combine(playbackFixture, "first.mp3");
            string secondPath = Path.Combine(playbackFixture, "second.mp3");
            File.Copy(sampleMp3, path);
            File.Copy(sampleMp3, secondPath);

            using var player = new PlayerEngine();
            await player.OpenAsync(path);
            Assert(player.IsLoaded && player.GetDuration() > TimeSpan.Zero);

            await player.PlayAsync();
            await Task.Delay(150);
            Assert(player.PlaybackState == PlaybackState.Playing);

            player.Pause();
            Assert(player.PlaybackState == PlaybackState.Paused);

            await player.SeekAsync(TimeSpan.FromSeconds(2));
            Assert(player.PlaybackState == PlaybackState.Paused && Math.Abs(player.GetCurrentTime().TotalSeconds - 2) < 0.1);

            await player.PlayAsync();
            await Task.Delay(100);
            await player.SeekAsync(TimeSpan.FromSeconds(4));
            Assert(player.PlaybackState == PlaybackState.Playing);

            await player.StopAsync();
            Assert(player.PlaybackState == PlaybackState.Stopped && player.GetCurrentTime() == TimeSpan.Zero);

            await player.PlayAsync();
            await Task.WhenAll(player.StopAsync(), player.SeekAsync(TimeSpan.FromSeconds(2))).WaitAsync(TimeSpan.FromSeconds(5));
            Assert(player.PlaybackState == PlaybackState.Stopped && Math.Abs(player.GetCurrentTime().TotalSeconds - 2) < 0.1);
            Console.WriteLine("PASS Concurrent stop and seek are serialized");
            passed++;

            await player.SeekAsync(TimeSpan.FromSeconds(-1));
            Assert(player.GetCurrentTime() == TimeSpan.Zero);
            await player.SeekAsync(TimeSpan.MaxValue);
            Assert(player.GetCurrentTime() <= player.GetDuration());

            await player.OpenAsync(secondPath);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert(file.Length > 0);

            await player.CloseAsync();
            Assert(!player.IsLoaded);
            Console.WriteLine("PASS Playback lifecycle, seek and file release");
            passed++;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL Playback integration: " + ex);
            failures++;
        }
        finally
        {
            Directory.Delete(playbackFixture, true);
        }
    }
}

if (args.Contains("--ui"))
{
    {
        string uiFixture = Path.Combine(AppContext.BaseDirectory, "ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(uiFixture);
        try
        {
            if (sampleMp3 is not null)
            {
                File.Copy(sampleMp3, Path.Combine(uiFixture, "01.mp3"));
                File.Copy(sampleMp3, Path.Combine(uiFixture, "02.mp3"));
                File.Copy(sampleMp3, Path.Combine(uiFixture, "03.mp3"));
            }
            failures += await UiChecks.RunAsync(uiFixture);
        }
        finally
        {
            Directory.Delete(uiFixture, true);
        }
    }
}

Console.WriteLine($"Tests: {passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

sealed class Samples : ISampleProvider
{
    private readonly float[] samples;
    private readonly int maxRead;
    private int position;

    public Samples(float[] samples, int rate, int channels, int maxRead)
    {
        this.samples = samples;
        this.maxRead = maxRead;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int remaining = samples.Length - position;
        int read = Math.Min(Math.Min(count, maxRead), remaining);
        Array.Copy(samples, position, buffer, offset, read);
        position += read;
        return read;
    }
}
