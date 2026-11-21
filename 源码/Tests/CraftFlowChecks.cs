using System.Text.Json;
using System.Windows;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static class CraftFlowChecks
{
    private static readonly Dictionary<string, Point> Coordinates = new()
    {
        [CraftSlot.Item] = new(100, 100),
        [CraftSlot.HarvestArea] = new(200, 200),
        [CraftSlot.HarvestBench] = new(300, 300),
        [Currency.Alteration] = new(20, 20),
        [Currency.Augmentation] = new(30, 20),
        [Currency.Regal] = new(40, 20),
        [Currency.Scouring] = new(50, 20),
        [Currency.Transmutation] = new(60, 20),
        [Currency.Exalted] = new(70, 20),
    };

    public static void SingleAndHarvestRetryCopyWithoutRepeatingClick(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var items = new Queue<string?>([baseline, baseline, Item("魔法", "+51 最大生命")]);
        var single = new CraftTestEnvironment(directory) { CopyReply = (_, _) => items.Dequeue() };
        Run(Rules(CraftMode.Single, "最大生命"), single);
        Require(items.Count == 0 && single.Clicks.SequenceEqual([(20, false)]) &&
                single.CopyPositions.SequenceEqual([(100, 100), (100, 100), (100, 100)]),
            "单通货先取基线，点击后两次复制才确认状态变化");

        items = new Queue<string?>([null, Item("稀有", "+51 最大生命")]);
        var harvest = new CraftTestEnvironment(directory) { CopyReply = (_, _) => items.Dequeue() };
        Run(Rules(CraftMode.Harvest, "最大生命"), harvest);
        Require(items.Count == 0 && harvest.BenchClicks.SequenceEqual([(300, 300)]) &&
                harvest.CopyPositions.SequenceEqual([(200, 200), (200, 200)]),
            "庄园先用录制工艺按钮，再从工艺区域重试读取");
        Require(harvest.CopyShortcuts.SequenceEqual([(false, false), (false, false)]) &&
                harvest.SequenceChecks.All(checkedSequence => !checkedSequence),
            "庄园的复制使用无修饰键 Ctrl+C 且沿用独立的读取路径");
    }

    public static void Mode2ReusesAltCopyDuringShift(string directory)
    {
        var items = new Queue<string>([
            Item("魔法", "+50 最大生命"),
            Item("魔法", "+51 最大生命"),
            Item("魔法", "+51 最大生命", "+20% 冰霜抗性"),
        ]);
        var environment = new CraftTestEnvironment(directory)
        {
            CopyReply = (shift, alt) => shift && !alt ? null : items.Dequeue(),
        };
        var rules = Rules(CraftMode.AltAug, "最大生命", "冰霜抗性");
        Run(rules, environment);

        Require(items.Count == 0 &&
                environment.CopyShortcuts.SequenceEqual([(false, false), (true, false), (true, true), (true, true)]),
            "应使用普通键建立基线，保持 Shift 时试用并沿用备用键");
        Require(environment.Selections.SequenceEqual([20]) &&
                environment.Clicks.SequenceEqual([(20, false), (20, true)]),
            "Mode 2 只选择一次改造，空复制只重试复制且增幅走配对通货");
        Require(environment.ShiftHolds == 1 && environment.ShiftReleases == 1 && !environment.IsShiftHeld,
            "Mode 2 配对操作应连续保持 Shift 并在结束时释放");
    }

    public static void FracturedReportCountsConsecutiveUnchangedClicks(string directory)
    {
        const int firstStreak = 12;
        const int secondStreak = 2;
        var baseline = CraftLoopChecks.FracturedAmulet;
        const string lockedMod = "+62(60-64) 最大魔力";
        var changed = baseline.Replace(lockedMod,
            lockedMod + "\n{ 后缀属性 \"样本\" }\n+12 力量", StringComparison.Ordinal);
        var matched = changed.Replace("+12 力量", "+20% 冰霜抗性", StringComparison.Ordinal);
        var replies = new[] { baseline }
            .Concat(Enumerable.Repeat(baseline, firstStreak * 2))
            .Append(changed)
            .Concat(Enumerable.Repeat(changed, secondStreak * 2))
            .Append(matched)
            .ToArray();

        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug })
        {
            var dataDirectory = Path.Combine(directory, mode.ToString());
            var copies = new Queue<string>(replies);
            var environment = new CraftTestEnvironment(dataDirectory) { CopyReply = (_, _) => copies.Dequeue() };
            Run(Rules(mode, "冰霜抗性"), environment);

            var reportPath = Directory.GetFiles(Path.Combine(dataDirectory, "craft-runs"), "run-*.json").Single();
            using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
            var summary = report.RootElement.GetProperty("summary");
            Require(copies.Count == 0 && summary.GetProperty("sentClicks").GetInt32() == firstStreak + secondStreak + 2 &&
                    summary.GetProperty("confirmedTransitions").GetInt32() == 2 &&
                    summary.GetProperty("longestUnchangedResultStreak").GetInt32() == firstStreak,
                $"{mode} 必须按点击累计相同结果，确认变化后重新计数，且仍执行原有流程");
        }
    }

    public static void Mode3KeepsCurrencyOrderAndWritesMiss(string directory)
    {
        var items = new Queue<string>([
            Item("稀有", "+9 最大魔力", "+8 力量", "+12 闪避"),
            Item("普通"),
            Item("魔法", "+9 最大魔力", "+8 力量"),
            Item("魔法", "+10 最大魔力", "+8 力量"),
            Item("魔法", "+51 最大生命"),
            Item("魔法", "+51 最大生命", "+20% 冰霜抗性"),
            Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+10 最大魔力"),
            Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+10 最大魔力", "移动速度提高 10%"),
        ]);
        var environment = new CraftTestEnvironment(directory) { CopyReply = (_, _) => items.Dequeue() };
        var rules = Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度");
        Run(rules, environment, useExalt: true);

        Require(items.Count == 0 && environment.Selections.SequenceEqual([50, 60, 20, 30, 40, 70]) &&
                environment.Clicks.SequenceEqual([(50, false), (60, false), (20, false), (20, false),
                    (30, false), (40, false), (70, false)]),
            "应依次预重铸、蜕变、连续改造、增幅、富豪和可选崇高");
        Require(environment.ShiftHolds == 6 && environment.ShiftReleases == 6 && !environment.IsShiftHeld,
            "每次切换通货应成对按住并释放 Shift，连续改造期间只按住一次");
        var sample = Directory.GetFiles(Path.Combine(directory, "mode3-diagnostics"), "mode3-miss-*.txt").Single();
        Require(File.ReadAllText(sample).Contains("+10 最大魔力", StringComparison.Ordinal),
            "后台应保存首个改造未达阈值时的完整文本");
    }

    public static void Mode3DiagnosticsBufferNewestSamples(string directory)
    {
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<int>();
        var recorder = new Mode3DiagnosticRecorder(batch =>
        {
            writing.TrySetResult();
            Await(release.Task);
            written.AddRange(batch.Select(sample => sample.UseCount));
        }, _ => { });
        var timestamp = DateTimeOffset.Now;
        var rules = Rules(CraftMode.AltAugRegal, "冰霜抗性");
        Mode3DiagnosticSample Sample(int index)
            => new(timestamp.AddMilliseconds(index), $"样本 {index}", rules, new(), 2, 1, 1, index);
        try
        {
            recorder.Enqueue(Sample(1));
            Await(writing.Task);
            for (var index = 2; index <= 40; index++) recorder.Enqueue(Sample(index));
        }
        finally
        {
            release.TrySetResult();
            Await(recorder.CompleteAsync());
        }
        Require(written.SequenceEqual(new[] { 1 }.Concat(Enumerable.Range(11, 30))),
            "磁盘写入被阻塞时提交仍可返回，待写队列只保留最近 30 份");

        var disk = new Mode3DiagnosticRecorder(directory, _ => { });
        var sampleDirectory = Path.Combine(directory, "mode3-diagnostics");
        Directory.CreateDirectory(sampleDirectory);
        var personal = Path.Combine(sampleDirectory, "personal.txt");
        File.WriteAllText(personal, "保留");
        for (var index = 1; index <= 35; index++) disk.Enqueue(Sample(index));
        Await(disk.CompleteAsync());
        var paths = Directory.GetFiles(sampleDirectory, "mode3-miss-*.txt");
        Require(paths.Length == 30 && File.Exists(personal) &&
                Enumerable.Range(6, 30).All(index => paths.Any(path => path.EndsWith($"-use{index}.txt", StringComparison.Ordinal))),
            "排空后磁盘保留最近 30 份诊断且不清理其他文件");
    }

    public static void Mode3DiagnosticsContinuesAfterUnexpectedBatchFailure()
    {
        var failureReported = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<int>();
        var recorder = new Mode3DiagnosticRecorder(batch =>
        {
            if (batch[0].UseCount == 1) throw new InvalidOperationException("受控非 I/O 写入异常");
            saved.AddRange(batch.Select(sample => sample.UseCount));
        }, message => failureReported.TrySetResult(message));
        var sample = new Mode3DiagnosticSample(DateTimeOffset.Now, "样本", Rules(CraftMode.AltAugRegal, "冰霜抗性"),
            new AffixCheckResult(), 2, 1, 1, 1);

        try
        {
            recorder.Enqueue(sample);
            Await(failureReported.Task);
            Require(failureReported.Task.Result.Contains("受控非 I/O 写入异常", StringComparison.Ordinal),
                "后台样本写入异常须记录实际失败原因");
            recorder.Enqueue(sample with { UseCount = 2 });
        }
        finally { Await(recorder.CompleteAsync()); }
        Require(saved.SequenceEqual([2]), "诊断线程应能在后续批次继续保存样本");
    }

    private static void Run(CraftRules rules, CraftTestEnvironment environment, bool useExalt = false)
    {
        var engine = new CraftEngine(environment);
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Stopped += reason => stopped.TrySetResult(reason);
        try
        {
            engine.Start(rules, Coordinates, 10, false, false, "", 10, false, useExalt);
            Await(stopped.Task);
            Require(stopped.Task.Result.StartsWith("匹配成功!", StringComparison.Ordinal), stopped.Task.Result);
            Require(engine.UseCount == environment.Clicks.Count + environment.BenchClicks.Count &&
                    engine.MatchCount == rules.PrimaryHitCount,
                "停止后仍能读取本轮点击和命中计数");
        }
        finally { Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "模式回归须完整关闭引擎"); }
    }

    private static CraftRules Rules(CraftMode mode, params string[] words)
    {
        var rules = new CraftRules { Mode = mode, PrimaryHitCount = words.Length };
        rules.PrimaryAffixes.AddRange(words.Select(word => new AffixRule { Text = word }));
        return rules;
    }

    private static string Item(string rarity, params string[] affixes)
        => $"物品类别: 手套\n稀有度: {rarity}\n测试装备\n--------\n" + string.Join('\n',
            affixes.Select((text, index) => $"{{ {(index % 2 == 0 ? "前缀" : "后缀")}属性 \"样本\" }}\n{text}"));

    private static void Await(Task task) => task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class CraftTestEnvironment(string dataDirectory) : ICraftEnvironment
{
    private uint _sequence = 1;
    private string? _clipboard;
    private int _selected;

    internal Func<bool, bool, string?> CopyReply { get; set; } = (_, _) => null;
    internal List<(bool Shift, bool Alt)> CopyShortcuts { get; } = [];
    internal List<(int X, int Y)> CopyPositions { get; } = [];
    internal List<(int X, int Y)> BenchClicks { get; } = [];
    internal List<bool> SequenceChecks { get; } = [];
    internal List<int> Selections { get; } = [];
    internal List<(int Selected, bool Paired)> Clicks { get; } = [];
    internal int ShiftHolds { get; private set; }
    internal int ShiftReleases { get; private set; }

    public string DataDirectory => dataDirectory;
    public string TargetProcess => "fixture";
    public CancellationToken EmergencyToken => CancellationToken.None;
    public bool IsShiftHeld { get; private set; }

    public bool IsTargetForeground() => true;
    public bool IsKeyDown(ushort virtualKey) => false;
    public void ResetEmergencyStop() { }
    public void ResetCraftClickInterval() { }
    public void Log(string message) { }
    public void PlayCompletionSound(string name) { }
    public void ShowCompletionNotification(string message) { }
    public Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token) => Task.FromResult(default(ForegroundWaitResult));
    public Task MoveToAsync(int x, int y, int settleMs, CancellationToken token)
    {
        CopyPositions.Add((x, y));
        return Task.CompletedTask;
    }

    public Task ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token)
    {
        BenchClicks.Add((x, y));
        return Task.CompletedTask;
    }

    public Task ReleaseAllKeysAsync(CancellationToken token)
    {
        IsShiftHeld = false;
        return Task.CompletedTask;
    }

    public Task HoldShiftAsync(CancellationToken token)
    {
        ShiftHolds++;
        IsShiftHeld = true;
        return Task.CompletedTask;
    }

    public Task ReleaseShiftAsync(CancellationToken token)
    {
        ShiftReleases++;
        IsShiftHeld = false;
        return Task.CompletedTask;
    }

    public Task RightClickAsync(int x, int y, CancellationToken token)
    {
        _selected = x;
        Selections.Add(x);
        return Task.CompletedTask;
    }

    public Task ShiftClickAsync(int x, int y, int settleMs, CancellationToken token) => Click(paired: false);
    public Task ShiftAltClickAsync(int x, int y, int settleMs, CancellationToken token) => Click(paired: true);

    private Task Click(bool paired)
    {
        if (!IsShiftHeld) throw new InvalidOperationException("通货点击前必须保持 Shift");
        Clicks.Add((_selected, paired));
        return Task.CompletedTask;
    }

    public bool TryClearClipboard(CancellationToken token)
    {
        _clipboard = null;
        _sequence++;
        return true;
    }

    public Task<uint> CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt, bool captureClipboardSequence, CancellationToken token)
    {
        var sequence = _sequence;
        CopyShortcuts.Add((IsShiftHeld, withAlt));
        _clipboard = CopyReply(IsShiftHeld, withAlt);
        if (_clipboard is not null) _sequence++;
        return Task.FromResult(captureClipboardSequence ? sequence : 0);
    }

    public string ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token)
    {
        SequenceChecks.Add(sequenceBeforeCopy.HasValue);
        return sequenceBeforeCopy == _sequence ? string.Empty : _clipboard ?? string.Empty;
    }

    public uint ReadClipboardSequenceNumber() => _sequence;
}
