using System.Collections.Concurrent;
using System.Text;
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
        [Currency.Chaos] = new(80, 20),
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

    public static void StopDiagnosticsCapturesSameTextBeforeError(string directory)
    {
        var magic = Item("魔法", "+9 最大魔力");
        var rare = Item("稀有", "+9 最大魔力", "+8 力量", "+7 敏捷");
        var changed = Item("稀有", "+51 最大生命", "+8 力量", "+7 敏捷") + "\n" + new string('词', 800);
        var single = Rules(CraftMode.Single, "最大生命");
        single.SingleCurrency = Currency.Chaos;
        var singleDirectory = Path.Combine(directory, "single");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        using var singleReport = CheckStop(singleDirectory, single, [rare, rare, rare, changed], Currency.Chaos, 1);
        var recheck = singleReport.RootElement.GetProperty("recheckDetails");
        Require(singleReport.RootElement.GetProperty("recheck").GetString() == "ok" &&
                recheck.GetProperty("sequenceBeforeCopy").GetUInt32() == 7 &&
                recheck.GetProperty("sequenceAfterCopy").GetUInt32() == 8 &&
                recheck.GetProperty("textLength").GetInt32() == changed.Length &&
                Encoding.UTF8.GetByteCount(recheck.GetProperty("text").GetString()!) is > 2044 and <= 2048 &&
                recheck.GetProperty("changed").GetBoolean() && recheck.GetProperty("transitionAccepted").GetBoolean() &&
                recheck.GetProperty("rarity").GetString() == "Rare" && recheck.GetProperty("explicitAffixCount").GetInt32() == 3,
            "复查应收到序号更新的变化文本，按 UTF-8 字节限制截断并判定转换");

        using var runReport = JsonDocument.Parse(File.ReadAllText(
            Directory.GetFiles(Path.Combine(singleDirectory, "craft-runs"), "run-*.json").Single()));
        var summary = runReport.RootElement.GetProperty("summary");
        Require(summary.GetProperty("elapsedMs").GetDouble() < elapsed.Elapsed.TotalMilliseconds - 1800 &&
                summary.GetProperty("copyAttempts").GetInt32() == 3 && summary.GetProperty("confirmedTransitions").GetInt32() == 0,
            "原报告不得计入诊断等待、复制或复查到的转换");

        var normal = Item("普通");
        var mode3 = Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性");
        using var alteration = CheckStop(Path.Combine(directory, "alteration"), mode3,
            [normal, normal, magic, magic, magic], Currency.Alteration, 2);
        var twoAffixes = Item("魔法", "+51 最大生命", "+9 最大魔力");
        var afterRegal = Item("稀有", "+51 最大生命", "+9 最大魔力", "+8 力量");
        using var exalted = CheckStop(Path.Combine(directory, "exalted"), mode3,
            [normal, normal, twoAffixes, afterRegal, afterRegal, afterRegal], Currency.Exalted, 3);

        static JsonDocument CheckStop(string caseDirectory, CraftRules rules, string[] replies,
            string currency, int clickNumber)
        {
            var single = rules.Mode == CraftMode.Single;
            var copies = new Queue<string>(replies);
            var environment = new CraftTestEnvironment(caseDirectory);
            environment.CopyReply = (_, _) =>
            {
                var text = copies.Dequeue();
                if (!single && copies.Count == 0) environment.TargetInForeground = false;
                return text;
            };
            var diag = Path.Combine(caseDirectory, "diag");
            var filesAtError = 0;
            var message = Run(rules, environment, useExalt: currency == Currency.Exalted, expectSuccess: false,
                exhaustionThreshold: 2, expectedUseCount: clickNumber,
                onError: () => filesAtError = Directory.Exists(diag) ? Directory.GetFiles(diag, "*.json").Length : 0);
            var stopMessage = single
                ? "异常: 通货点击后物品信息在 900ms 内未变化；可能通货已耗尽或游戏尚未响应，已安全停止"
                : $"异常: {Currency.Label(currency)}后未观察到预期物品变化（完整物品文本仍与点击前相同）；已安全停止，未继续使用其他通货";
            Require(message == stopMessage && environment.Clicks.Count == clickNumber && environment.Selections.Count == clickNumber,
                $"原停机文案、点击和选币须保持，实际停机文案：{message}");
            Require(filesAtError == 1, $"ErrorOccurred 前应已写入一份停机诊断 JSON，实际 {filesAtError}");
            Require(copies.Count == 0 && environment.CopyShortcuts.Count == replies.Length &&
                    environment.CopyPositions.Count == replies.Length - (single ? 1 : 0),
                "复查最多发一次复制，跳过前台时不发键，复查不移动光标");
            var report = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(diag, "*.json").Single()));
            var root = report.RootElement;
            Require(root.GetProperty("mode").GetString() == rules.Mode.ToString() &&
                    root.GetProperty("currency").GetString() == currency &&
                    root.GetProperty("currencyName").GetString() == Currency.Label(currency) &&
                    root.GetProperty("clickNumber").GetInt32() == clickNumber &&
                    root.GetProperty("attempts").GetInt32() == 2 && root.GetProperty("rejectedCopies").GetInt32() == 2 &&
                    root.GetProperty("emptyCopies").GetInt32() == 0 &&
                    root.GetProperty("recheck").GetString() == (single ? "ok" : "skipped-foreground"),
                "停机诊断应记录本次通货、点击、复制计数和复查结果");
            return report;
        }
    }

    public static void StopDiagnosticsSkipsOtherOutcomes(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        Check("match", CraftMode.Single, [baseline, Item("魔法", "+51 最大生命")], expectSuccess: true);
        Check("mixed-rarity", CraftMode.AltAug, [baseline, Item("稀有", "+51 最大生命"), baseline]);
        Check("mixed-empty", CraftMode.Single, [baseline, null, baseline, baseline]);

        void Check(string name, CraftMode mode, string?[] replies, bool expectSuccess = false)
        {
            var paths = Path.Combine(directory, name);
            var copies = new Queue<string?>(replies);
            var environment = new CraftTestEnvironment(paths) { CopyReply = (_, _) => copies.Dequeue() };
            Run(Rules(mode, "最大生命"), environment, expectSuccess: expectSuccess, exhaustionThreshold: 2, expectedUseCount: 1);
            Require(copies.Count == 0 && !Directory.Exists(Path.Combine(paths, "diag")),
                $"{name} 不应产生停机诊断或追加复制");
        }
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

    public static void TransmutationKeepsMissingHeaderEvidenceThroughRetries(string directory)
    {
        var baseline = Item("普通");
        var withoutHeaders = Item("魔法") + "+51 最大生命";
        var stale = Item("魔法", "+80 最大生命");
        var environment = new CraftTestEnvironment(directory);
        var postClickAttempts = 0;
        environment.CopyReply = (_, _) =>
        {
            if (environment.Clicks.Count == 0) return baseline;
            postClickAttempts++;
            environment.KeepCopySequence = postClickAttempts == 2;
            return postClickAttempts switch
            {
                1 => withoutHeaders,
                2 => stale,
                3 => null,
                _ => baseline,
            };
        };
        var message = Run(Rules(CraftMode.AltAugRegal, "最大生命"), environment,
            expectSuccess: false, exhaustionThreshold: 2);
        AssertTransitionMessage(message, "未获取到高级词缀头", "普通", 1);
        Require(environment.Selections.SequenceEqual([60]) && environment.Clicks.SequenceEqual([(60, false)]) &&
                postClickAttempts == 4 && environment.SequenceChecks.All(checkedSequence => checkedSequence) &&
                environment.CopyShortcuts.SequenceEqual([(false, false), (false, true), (true, false),
                    (true, true), (true, false), (true, false)]),
            $"蜕变只点击一次，备用复制的旧写入应拒绝，空读与回读基线后停止。复制次数={postClickAttempts}");
        Require(environment.LogMessages.Any(log => log.Contains("本次复制未收到物品文本", StringComparison.Ordinal)) &&
                environment.LogMessages.Any(log => log.Contains("收到物品文本但无高级词缀头", StringComparison.Ordinal)),
            "日志应区分空读和收到无属性头的新文本");
        AssertSavedAffixEvidence(directory, "MissingAdvancedAffixHeaders", 0, withoutHeaders);
    }

    public static void AugmentationKeepsUnrecognizedHeaderEvidenceThroughRetries(string directory)
    {
        var altered = Item("魔法", "+51 最大生命");
        var unrecognized = Item("魔法") + "  { 基底属性 }\n+51 最大生命";
        var replies = new Queue<string?>([Item("魔法", "+50 最大生命"), altered, unrecognized, null, altered]);
        var environment = new CraftTestEnvironment(directory) { CopyReply = (_, _) => replies.Dequeue() };
        var message = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), environment,
            expectSuccess: false, exhaustionThreshold: 2);
        AssertTransitionMessage(message, "有属性头但未识别到显式前缀或后缀", "魔法", 2);
        Require(replies.Count == 0 && environment.Selections.SequenceEqual([20]) &&
                environment.Clicks.SequenceEqual([(20, false), (20, true)]) &&
                environment.CopyShortcuts.SequenceEqual([(false, false), (true, false), (true, false), (true, false), (true, true)]),
            "有头文本不触发备用复制，只有随后的空读触发现有备用，仍只点击一次增幅");
        AssertSavedAffixEvidence(directory, "NoRecognizedExplicitAffixHeaders", 1, unrecognized);
    }

    public static void AlterationKeepsExistingStopWithEvidence(string directory)
    {
        var unrecognized = Item("魔法") + "{ 基底属性 }\n+51 最大生命";
        var replies = new Queue<string>([Item("魔法", "+50 最大生命"), unrecognized]);
        var environment = new CraftTestEnvironment(directory) { CopyReply = (_, _) => replies.Dequeue() };
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), environment, expectSuccess: false);
        AssertTransitionMessage(message, "有属性头但未识别到显式前缀或后缀", "魔法", 1);
        Require(replies.Count == 0 && environment.Selections.SequenceEqual([20]) &&
                environment.Clicks.SequenceEqual([(20, false)]) &&
                environment.CopyShortcuts.SequenceEqual([(false, false), (true, false)]),
            "有头但未识别的改造结果按原次数读取并停机");
        AssertSavedAffixEvidence(directory, "NoRecognizedExplicitAffixHeaders", 1, unrecognized);
    }

    public static void Mode2RejectsHeaderlessBaselineBeforeSelecting(string directory)
        => AssertMode2BaselineStop(directory, Item("魔法") + "+50 最大生命",
            "未获取到高级词缀头", [(false, false), (false, true)]);

    public static void Mode2RejectsUnrecognizedBaselineBeforeSelecting(string directory)
        => AssertMode2BaselineStop(directory, Item("魔法") + "{ 基底属性 }\n+50 最大生命",
            "有属性头但未识别到显式前缀或后缀", [(false, false)]);

    private static void AssertMode2BaselineStop(string directory, string baseline, string reason,
        (bool Shift, bool Alt)[] expectedCopies)
    {
        var environment = new CraftTestEnvironment(directory)
        {
            CopyReply = (shift, _) => shift ? Item("魔法", "+51 最大生命") : baseline,
        };
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), environment, expectSuccess: false);
        Require(environment.Selections.Count == 0 && environment.ShiftHolds == 0 && environment.Clicks.Count == 0,
            $"启动应零选币、零 Shift、零点击。实际选币 {environment.Selections.Count}，Shift {environment.ShiftHolds}，" +
            $"点击 {environment.Clicks.Count}；停止信息：{message}");
        Require(message.Contains($"启动时无法确认显式词缀数量（{reason}），通货点击 0 次，请核查复制文本", StringComparison.Ordinal),
            $"实际停止信息：{message}");
        Require(environment.CopyShortcuts.SequenceEqual(expectedCopies), "只对无头基线尝试一次备用复制");
        Console.WriteLine($"INFO {message}");
    }

    public static void HeaderlessCopyRetriesWithAlternateAndKeepsCurrencyOrder(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (shift, alt) => (shift, alt, environment.Clicks.Count) switch
        {
            (false, true, _) => Item("魔法", "+50 最大生命"),
            (true, true, 1) => Item("魔法", "+51 最大生命"),
            (true, true, 2) => Item("魔法", "+51 最大生命", "+20% 冰霜抗性"),
            _ => Item("魔法") + "+49 最大生命",
        };
        var message = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), environment, expectSuccess: false);
        Require(environment.CopyShortcuts.SequenceEqual([(false, false), (false, true), (true, false), (true, true), (true, true)]),
            $"实际复制组合：{string.Join(", ", environment.CopyShortcuts)}；停止信息：{message}");
        Require(message.StartsWith("匹配成功!", StringComparison.Ordinal) &&
                environment.Selections.SequenceEqual([20]) && environment.Clicks.SequenceEqual([(20, false), (20, true)]),
            "基线备用成功仍以 Ctrl+C 首试 Shift，Shift 下备用成功后只切换剪贴板组合");
        Require(environment.LogMessages.Any(message => message.Contains("收到物品文本但无高级词缀头", StringComparison.Ordinal)) &&
                environment.SequenceChecks.All(checkedSequence => checkedSequence),
            "记录收到无头文本，所有尝试仍须验证写入序号");
        Console.WriteLine($"INFO 复制组合 (Shift, Alt) 为 {string.Join(", ", environment.CopyShortcuts)}");
    }

    public static void AffixStopReportStoresBoundedOriginalTextAndHeaderCounts(string directory)
    {
        var raw = Item("魔法") + "  { 基底属性 }\r\n" + string.Concat(Enumerable.Repeat("词😀", 400)) +
                  "\n{ 附魔 }\n后面的头也要计数";
        var environment = new CraftTestEnvironment(directory)
        {
            CopyReply = (shift, _) => shift ? Item("魔法", "+51 最大生命") : raw,
        };
        Run(Rules(CraftMode.AltAug, "最大生命"), environment, expectSuccess: false);
        AssertSavedAffixEvidence(directory, "NoRecognizedExplicitAffixHeaders", 2, raw);

        var occupied = Path.Combine(directory, "不能作为报告目录");
        File.WriteAllText(occupied, "占用路径");
        var failing = new CraftTestEnvironment(occupied) { CopyReply = (_, _) => raw };
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), failing, expectSuccess: false);
        Require(message.Contains("启动时无法确认显式词缀数量", StringComparison.Ordinal) && failing.Clicks.Count == 0 &&
                failing.LogMessages.Any(message => message.Contains("报告未保存", StringComparison.Ordinal)),
            "报告写入失败时仍完成原本的安全停机");
    }

    private static void AssertTransitionMessage(string message, string reason, string beforeRarity, int clicks)
    {
        Require(message.Contains(reason, StringComparison.Ordinal) &&
                message.Contains($"稀有度 {beforeRarity} → 魔法（期望 {beforeRarity} → 魔法）", StringComparison.Ordinal) &&
                message.Contains($"已发送 {clicks} 次通货点击", StringComparison.Ordinal),
            $"实际停止信息：{message}");
        Console.WriteLine($"INFO {message}");
    }

    private static void AssertSavedAffixEvidence(string directory, string reason, int headers, string raw)
    {
        var reportPath = Directory.GetFiles(Path.Combine(directory, "craft-runs"), "run-*.json").Single();
        using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
        Require(report.RootElement.TryGetProperty("affixFailureEvidence", out var evidence), "craft-runs 报告没有 affixFailureEvidence");
        Require(evidence.GetProperty("reasonCode").GetString() == reason &&
                evidence.GetProperty("headerLineCount").GetInt32() == headers &&
                evidence.GetProperty("recognizedExplicitHeaderCount").GetInt32() == 0,
            $"报告必须保存原始证据的分类和计数。实际：{evidence}");
        var saved = evidence.GetProperty("itemText").GetString()!;
        const int maxBytes = 2048;
        Require(raw.StartsWith(saved, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(saved) <= maxBytes &&
                (saved.Length == raw.Length || Encoding.UTF8.GetByteCount(raw[..saved.Length] +
                     Rune.GetRuneAt(raw, saved.Length)) > maxBytes),
            "报告应逐字符保留原文前缀，UTF-8 最多 2 KB");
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
            Item("普通"), // 普通物品可没有属性头，重铸后的备用复制仍读取同一件底材。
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

    private static string Run(CraftRules rules, CraftTestEnvironment environment, bool useExalt = false,
        bool expectSuccess = true, int exhaustionThreshold = 10, int? expectedUseCount = null, Action? onError = null)
    {
        var engine = new CraftEngine(environment);
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? error = null;
        engine.ErrorOccurred += message =>
        {
            error = message;
            onError?.Invoke();
        };
        engine.Stopped += reason => stopped.TrySetResult(reason);
        try
        {
            engine.Start(rules, Coordinates, 10, false, false, "", exhaustionThreshold, false, useExalt);
            Await(stopped.Task);
            if (expectedUseCount is { } count)
                Require(engine.UseCount == count, $"预期 UseCount={count}，实际 {engine.UseCount}");
            if (expectSuccess)
            {
                Require(stopped.Task.Result.StartsWith("匹配成功!", StringComparison.Ordinal), stopped.Task.Result);
                Require(engine.UseCount == environment.Clicks.Count + environment.BenchClicks.Count &&
                        engine.MatchCount == rules.PrimaryHitCount,
                    "停止后仍能读取本轮点击和命中计数");
            }
            return error ?? stopped.Task.Result;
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
    internal bool TargetInForeground { get; set; } = true;
    internal bool KeepCopySequence { get; set; }
    internal ConcurrentQueue<string> LogMessages { get; } = new();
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

    public bool IsTargetForeground() => TargetInForeground;
    public bool IsKeyDown(ushort virtualKey) => false;
    public void ResetEmergencyStop() { }
    public void ResetCraftClickInterval() { }
    public void Log(string message) => LogMessages.Enqueue(message);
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
        if (_clipboard is not null && !KeepCopySequence) _sequence++;
        KeepCopySequence = false;
        return Task.FromResult(captureClipboardSequence ? sequence : 0);
    }

    public string ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token)
    {
        SequenceChecks.Add(sequenceBeforeCopy.HasValue);
        return sequenceBeforeCopy == _sequence ? string.Empty : _clipboard ?? string.Empty;
    }

    public uint ReadClipboardSequenceNumber() => _sequence;
}
