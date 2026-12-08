using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShiKe.Presentation;
using ShiKe.Services;
using ShiKe.Tools.Craft;

// 独立计时入口。原文来自固定夹具，输入和剪贴板用替身，调度、计时器与报告落盘走产品代码。
internal static class CraftPerformanceProbe
{
    private sealed record Samples(string Name, long[] Ticks, long? AllocatedBytes, string AllocationScope,
        int Checksum, int[]? Collections = null);

    internal static void Run(string outputPath, string directory, Action<Action> runInSta)
    {
        var series = new List<Samples>();
        var equipment = ReadTexts("equipment");
        var maps = ReadTexts("maps");
        var rules = new CraftRules { Mode = CraftMode.AltAug, PrimaryHitCount = 1, SecondaryHitCount = 1 };
        AddRules(rules.PrimaryAffixes, "生命", "最大生命", "闪电", "基础电", "法术", "物理伤害");
        AddRules(rules.SecondaryAffixes, "抗性", "施法速度", "力量", "魔力", "技能", "弓");
        AddRules(rules.ExcludeAffixes, "无法");
        rules = rules.CreateSnapshot();
        var snapshots = equipment.Select(text => new CraftItemSnapshot(text)).ToArray();
        var identicalCopies = equipment.Select(text => new string(text.AsSpan())).ToArray();
        var lfCopies = equipment.Select(text => text.ReplaceLineEndings("\n")).ToArray();
        var mapFacts = maps.Select(AffixEngine.ParseItem).ToArray();
        var goal = new CraftGoal();
        AddRules(goal.ExcludeAffixes, "无法", "反射", "免疫", "不能偷取");
        foreach (var key in new[] { "quantity", "rarity", "pack_size" })
        {
            var group = new GoalGroup { RequiredPrimaryHits = 1 };
            group.Properties.Add(new() { Key = key, Min = 20 });
            AddRules(group.PrimaryAffixes, "怪物", "玩家", "抗性");
            goal.Groups.Add(group);
        }

        series.Add(Measure("parse-equipment", equipment.Length * 16, i =>
            AffixEngine.ParseItem(equipment[i % equipment.Length]).MatchCandidates.Count));
        series.Add(Measure("parse-map", maps.Length * 256, i =>
            AffixEngine.ParseItem(maps[i % maps.Length]).MatchCandidates.Count));
        series.Add(Measure("match-equipment", equipment.Length * 16, i =>
            AffixEngine.CheckAffixes(snapshots[i % equipment.Length].Parsed, rules).TotalHits));
        series.Add(Measure("goal-three-groups", maps.Length * 256, i =>
            goal.Meets(mapFacts[i % maps.Length]).Matched ? 1 : 0));
        series.Add(Measure("same-copy", equipment.Length * 16, i =>
            snapshots[i % equipment.Length].HasChangedTo(identicalCopies[i % equipment.Length]) ? 1 : 0));
        series.Add(Measure("same-copy-lf", equipment.Length * 16, i =>
            snapshots[i % equipment.Length].HasChangedTo(lfCopies[i % equipment.Length]) ? 1 : 0));
        series.Add(Measure("observe-and-match", equipment.Length * 16, i =>
        {
            var baseline = snapshots[i % equipment.Length];
            var next = equipment[(i + 1) % equipment.Length];
            if (!ClipboardHelper.IsItemText(next)) return 0;
            var hasHeaders = AffixEngine.HasAffixHeaderLine(next);
            var item = baseline.HasChangedTo(next) ? new CraftItemSnapshot(next) : baseline;
            return AffixEngine.CheckAffixes(item.Parsed, rules).TotalHits + (hasHeaders ? 1 : 0);
        }));

        var storage = new StorageService(directory);
        File.WriteAllText(Path.Combine(directory, "settings.json"),
            """{"schema_version":1,"craft":{"delay_ms":47},"host":{"gradient_speed":4}}""");
        series.Add(Measure("load-settings", 256, _ => storage.LoadSettings().Count, warmup: 16));
        series.Add(Measure("clipboard-two-busy-retries", 24, _ =>
        {
            var attempts = 0;
            return ClipboardHelper.WithOpenClipboard(() => ++attempts == 3, () => attempts,
                static () => { }, 0, CancellationToken.None);
        }, warmup: 2));

        var harvest = new CraftRules { Mode = CraftMode.Harvest };
        AddRules(harvest.PrimaryAffixes, "原始");
        using var cancellation = new CancellationTokenSource();
        var coordinates = new Dictionary<string, Point>
        {
            [CraftSlot.HarvestBench] = new(1, 1), [CraftSlot.HarvestArea] = new(2, 2)
        };
        var request = new CraftRunRequest(1, harvest.CreateSnapshot(), coordinates, 10,
            false, false, "", 10, false, false, null, CancellationToken.None, cancellation);
        series.Add(Measure("harvest-first-match", 100, _ =>
        {
            var environment = new CraftTestEnvironment(directory)
            {
                CopyReply = (_, _) => "物品类别: 可堆叠通货\n稀有度: 通货\n原始化石\n--------\n堆叠数量: 1/20"
            };
            var run = new CraftRun(environment, request, (_, _, _) => { }, (_, _) => { }, _ => { });
            run.ExecuteAsync(cancellation.Token).GetAwaiter().GetResult();
            if (run.MatchCount != 1 || environment.BenchClicks.Count != 1 || environment.CopyShortcuts.Count != 1)
                throw new InvalidOperationException("庄园计时没有完成一次点击、复制和命中");
            return run.MatchCount;
        }, warmup: 3, processAllocation: true));

        runInSta(() => series.Add(MeasureDispatcher()));
        var idleWorkers = MeasureEngine(series, directory);
        var result = new
        {
            schemaVersion = 1, measuredUtc = DateTime.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription, processors = Environment.ProcessorCount, GCSettings.IsServerGC,
            tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            stopwatchFrequency = Stopwatch.Frequency, equipment = equipment.Length, maps = maps.Length, idleWorkers,
            assemblies = new[] { typeof(AffixEngine).Assembly, typeof(CraftEngine).Assembly, typeof(CraftPerformanceProbe).Assembly }
                .ToDictionary(a => a.GetName().Name!, a => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))),
            series
        };
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, result);
        foreach (var sample in series)
        {
            var ordered = sample.Ticks.Order().ToArray();
            double Micros(double p) => ordered[(int)Math.Ceiling(ordered.Length * p) - 1] * 1_000_000d / Stopwatch.Frequency;
            Console.WriteLine($"{sample.Name,-28} n={ordered.Length,5}  us={Micros(.50):F2}/{Micros(.95):F2}/{Micros(.99):F2}" +
                $"  B/op={sample.AllocatedBytes / (double?)ordered.Length:F0}");
        }
        Console.WriteLine($"Idle thread-pool workers occupied by CraftEngine: {idleWorkers}");
    }

    private static string[] ReadTexts(string name) => ItemParsingChecks.ReadCraftFixture(name)["cases"]!.AsArray()
        .Select(entry => entry!["text"]!.GetValue<string>()).ToArray();

    private static void AddRules(List<AffixRule> pool, params string[] words) =>
        pool.AddRange(words.Select(text => new AffixRule { Text = text }));

    private static Samples Measure(string name, int count, Func<int, int> operation, int warmup = 768,
        bool processAllocation = false)
    {
        for (var i = 0; i < warmup; i++) operation(i);
        var ticks = new long[count];
        long Allocated() => processAllocation ? GC.GetTotalAllocatedBytes(true) : GC.GetAllocatedBytesForCurrentThread();
        var collections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
        var startBytes = Allocated();
        var checksum = 0;
        for (var i = 0; i < count; i++)
        {
            var start = Stopwatch.GetTimestamp();
            checksum += operation(i);
            ticks[i] = Stopwatch.GetTimestamp() - start;
        }
        var allocated = Allocated() - startBytes;
        for (var i = 0; i < collections.Length; i++) collections[i] = GC.CollectionCount(i) - collections[i];
        return new(name, ticks, allocated, processAllocation ? "process" : "calling-thread", checksum, collections);
    }

    private static Samples MeasureDispatcher()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var label = new TextBlock();
        long rendered = 0;
        var states = new LatestStateDispatcher<int>(action => { dispatcher.BeginInvoke(action); return true; },
            value => { label.Text = value.ToString(); rendered = Stopwatch.GetTimestamp(); });
        states.SetActive(true);
        var ticks = new long[128];
        for (var i = -8; i < ticks.Length; i++)
        {
            var value = i;
            var start = Task.Run(() =>
            {
                var posted = Stopwatch.GetTimestamp();
                states.Publish(value);
                return posted;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (label.Text != value.ToString()) throw new InvalidOperationException("WPF 未应用最新状态");
            if (i >= 0) ticks[i] = rendered - start;
        }
        states.Dispose();
        return new("wpf-publish-to-control", ticks, null, "timing-only", ticks.Length);
    }

    private static int MeasureEngine(List<Samples> series, string directory)
    {
        ThreadPool.GetAvailableThreads(out var availableBefore, out _);
        var environment = new CraftTestEnvironment(directory);
        using var ready = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        long claimed = 0, released = 0, finished = 0;
        var sampleCount = 0;
        var match = new AffixCheckResult { PrimaryHits = 1 };
        var engine = new CraftEngine(environment, (run, token) =>
        {
            for (var i = 0; i < sampleCount; i++)
            {
                run.Measurement.BeginClick("改造石");
                run.Measurement.ClickSent();
                run.Measurement.ConfirmTransition("物品原文");
                run.Measurement.CompleteMatching("物品原文", match);
            }
            var wait = Task.Delay(Timeout.Infinite, token);
            ready.Set();
            return wait;
        }, token =>
        {
            if (!token.CanBeCanceled) released = Stopwatch.GetTimestamp();
            return Task.CompletedTask;
        }, runClaimed: () => claimed = Stopwatch.GetTimestamp());
        engine.Stopped += _ => { finished = Stopwatch.GetTimestamp(); stopped.Set(); };
        var rules = new CraftRules { Mode = CraftMode.Single, SingleCurrency = Currency.Alteration };
        AddRules(rules.PrimaryAffixes, "生命");
        var coordinates = new Dictionary<string, Point> { [CraftSlot.Item] = new(1, 1), [Currency.Alteration] = new(2, 2) };
        try
        {
            foreach (var (steps, count) in new[] { (1, 100), (10000, 24) })
            {
                sampleCount = steps;
                var starts = new long[count];
                var releases = new long[count];
                var stops = new long[count];
                long stopBytes = 0;
                for (var i = -3; i < count; i++)
                {
                    ready.Reset();
                    stopped.Reset();
                    var start = Stopwatch.GetTimestamp();
                    engine.Start(rules, coordinates, 10, false, false, "", 10, false, false);
                    if (!ready.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("洗装请求没有认领");
                    var before = GC.GetTotalAllocatedBytes(true);
                    var stop = Stopwatch.GetTimestamp();
                    engine.Stop();
                    if (!stopped.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("洗装请求没有收尾");
                    var allocated = GC.GetTotalAllocatedBytes(true) - before;
                    if (released < stop || finished < released) throw new InvalidOperationException("释放与停止顺序有误");
                    if (i < 0) continue;
                    starts[i] = claimed - start;
                    releases[i] = released - stop;
                    stops[i] = finished - stop;
                    stopBytes += allocated;
                }
                series.Add(new($"start-to-claim-{steps}", starts, null, "timing-only", count));
                series.Add(new($"stop-to-release-{steps}", releases, null, "timing-only", count));
                series.Add(new($"stop-to-report-{steps}", stops, stopBytes, "process", count));
                var newest = Directory.GetFiles(Path.Combine(directory, "craft-runs"), "run-*.json").Order().Last();
                using var report = JsonDocument.Parse(File.ReadAllBytes(newest));
                if (report.RootElement.GetProperty("sampleCount").GetInt32() != steps)
                    throw new InvalidDataException("写出的计时样本数量不符");
            }
            Thread.Sleep(100);
            ThreadPool.GetAvailableThreads(out var availableIdle, out _);
            return availableBefore - availableIdle;
        }
        finally
        {
            if (!engine.Shutdown(TimeSpan.FromSeconds(3))) throw new TimeoutException("隔离引擎退出失败");
        }
    }
}
