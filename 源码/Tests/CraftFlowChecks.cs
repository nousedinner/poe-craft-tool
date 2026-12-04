using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Windows;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static partial class CraftFlowChecks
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
        [Currency.Custom] = new(90, 20),
        [Currency.Alchemy] = new(25, 20),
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
        var baseline = Item("稀有", "+9 最大魔力", "+8 力量", "+7 敏捷");
        var changed = Item("稀有", "+51 最大生命", "+8 力量", "+7 敏捷") + "\n" + new string('词', 800);
        var rules = Rules(CraftMode.Single, "最大生命");
        rules.SingleCurrency = Currency.Chaos;
        var environment = new CraftTestEnvironment(directory);
        var copies = 0;
        environment.CopyReply = (_, _) => environment.CopyTimings[^1].Before == 0
            ? changed : ++copies == 2 || environment.Selections.Count == 2 ? null : baseline;
        var diag = Path.Combine(directory, "diag");
        var filesAtError = 0;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var result = Run(rules, environment, expectSuccess: false, exhaustionThreshold: 2, expectedUseCount: 1,
            onError: () => filesAtError = Directory.Exists(diag) ? Directory.GetFiles(diag, "*.json").Length : 0);
        Require(filesAtError == 1 && result.Contains("复查时未读到新复制的物品信息", StringComparison.Ordinal) &&
                result.Contains("检查复制快捷键是否冲突", StringComparison.Ordinal),
            $"错误事件前须写一份停机诊断，实际 {filesAtError} 份，{result}");
        using var report = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(diag, "*.json").Single()));
        var root = report.RootElement;
        Require(root.GetProperty("currency").GetString() == Currency.Chaos &&
                root.GetProperty("clickNumber").GetInt32() == 1 &&
                root.GetProperty("segmentStopTrigger").GetString() == "RecheckFailed" &&
                root.GetProperty("stopClickNumber").GetInt32() == 1 &&
                root.GetProperty("stopTrigger").GetString() == "ObservationBudget" &&
                root.GetProperty("sameCopies").GetInt32() > 2 &&
                root.GetProperty("emptyCopies").GetInt32() == 1 &&
                root.GetProperty("differentRejectedCopies").GetInt32() == 0,
            $"诊断须保留通货、实际预算收窗原因和夹空读的计数，实际 {root}");
        var recheck = root.GetProperty("recheckDetails");
        Require(root.GetProperty("recheck").GetString() == "ok" &&
                recheck.GetProperty("sequenceBeforeCopy").GetUInt32() != recheck.GetProperty("sequenceAfterCopy").GetUInt32() &&
                recheck.GetProperty("textLength").GetInt32() == changed.Length &&
                Encoding.UTF8.GetByteCount(recheck.GetProperty("text").GetString()!) is > 2044 and <= 2048 &&
                recheck.GetProperty("changed").GetBoolean() && recheck.GetProperty("transitionAccepted").GetBoolean(),
            "2 秒复查应收到序号更新的变化文本，原文按 UTF-8 字节限制截断");

        using var runReport = JsonDocument.Parse(File.ReadAllText(
            Directory.GetFiles(Path.Combine(directory, "craft-runs"), "run-*.json").Single()));
        var summary = runReport.RootElement.GetProperty("summary");
        var failedRecheck = runReport.RootElement.GetProperty("recentStall").GetProperty("rechecks")[0];
        Require(summary.GetProperty("stopReason").GetString() == result && environment.LogMessages.Any(log =>
                log.StartsWith("[同步] 混沌石 补点前复查失败", StringComparison.Ordinal) &&
                log.Contains("outcome=NoFreshText, reasonCode=NoFreshText", StringComparison.Ordinal) &&
                log.Contains($"attempts={failedRecheck.GetProperty("attempts").GetInt32()}", StringComparison.Ordinal) &&
                log.Contains($"elapsed={failedRecheck.GetProperty("elapsedMs").GetInt64()}ms", StringComparison.Ordinal)),
            "复查失败提示须进入运行报告，复查日志须对应实际结果、尝试和耗时");
        Require(summary.GetProperty("elapsedMs").GetDouble() < elapsed.Elapsed.TotalMilliseconds - 1800 &&
                summary.GetProperty("diagnosticMs").GetDouble() >= 1950 &&
                summary.GetProperty("copyAttempts").GetInt32() == copies && summary.GetProperty("confirmedTransitions").GetInt32() == 0,
            "运行报告不计入诊断等待、复制或复查到的转换");
    }

    public static void StopDiagnosticsSkipsOtherOutcomes(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        Check("match", CraftMode.Single, Item("魔法", "+51 最大生命"), expectSuccess: true);
        Check("mixed-rarity", CraftMode.AltAug, Item("稀有", "+51 最大生命"));
        Check("all-empty", CraftMode.Single, null);

        void Check(string name, CraftMode mode, string? firstReply, bool expectSuccess = false)
        {
            var paths = Path.Combine(directory, name);
            var copies = 0;
            var environment = new CraftTestEnvironment(paths)
            {
                CopyReply = (_, _) => ++copies == 1 || (name == "mixed-rarity" && copies > 2) ? baseline : firstReply,
            };
            var message = Run(Rules(mode, "最大生命"), environment, expectSuccess: expectSuccess, exhaustionThreshold: 2, expectedUseCount: 1);
            Require(!Directory.Exists(Path.Combine(paths, "diag")), $"{name} 不应产生停机诊断");
            using var report = ReadRunReport(paths);
            var segment = report.RootElement.GetProperty("recentStall");
            if (expectSuccess) Require(segment.ValueKind == JsonValueKind.Null, "命中不产生异常窗口");
            else
            {
                var window = segment.GetProperty("windows")[0];
                Require(window.GetProperty("stopTrigger").GetString() == (firstReply is null ? "ObservationBudget" : "RejectionLimit") &&
                        window.GetProperty("different").GetInt32() == (firstReply is null ? 0 : 1),
                    "空读用满预算，不相容候选才允许用原拒绝阈值收窗");
                if (firstReply is null)
                    Require(message.Contains("物品读取失败", StringComparison.Ordinal) &&
                            message.Contains("检查物品位置及复制快捷键冲突", StringComparison.Ordinal) &&
                            environment.LogMessages.Any(log =>
                                log.StartsWith("[同步] 改造石 状态转换确认失败", StringComparison.Ordinal) &&
                                log.Contains($"attempts={window.GetProperty("attempts").GetInt32()}", StringComparison.Ordinal) &&
                                log.Contains($"budget={window.GetProperty("budgetMs").GetInt32()}ms", StringComparison.Ordinal)),
                        $"运行空读应提示物品位置及复制键，日志应记录观察窗预算。实际：{message}");
            }
        }
    }

    public static void CopyFailuresDistinguishBaselineAndHarvest(string directory)
    {
        Check(CraftMode.AltAug, 0, "无法读取物品信息", "检查录制坐标、复制快捷键冲突及运行权限", "Mode2 启动基线复制超时");
        Check(CraftMode.Harvest, 1, "物品读取失败", "检查工艺区域及复制快捷键冲突", "庄园工艺 复制超时");

        void Check(CraftMode mode, int uses, string cause, string action, string phase)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, mode.ToString()));
            var message = Run(Rules(mode, "最大生命"), environment, expectSuccess: false, expectedUseCount: uses);
            using var report = ReadRunReport(environment.DataDirectory);
            var summary = report.RootElement.GetProperty("summary");
            Require(message.Contains(cause, StringComparison.Ordinal) && message.Contains(action, StringComparison.Ordinal) &&
                    summary.GetProperty("stopReason").GetString() == message && environment.LogMessages.Any(log =>
                        log.StartsWith($"[同步] {phase}", StringComparison.Ordinal) &&
                        log.Contains($"attempts={summary.GetProperty("copyAttempts").GetInt32()}", StringComparison.Ordinal) &&
                        log.Contains($"budget={CraftStateSync.CalculateChangeTimeoutMs(10)}ms", StringComparison.Ordinal)),
                $"{mode} 空读应保留对应提示、预算和尝试次数。实际：{message}");
        }
    }

    public static void FailureMessagesKeepFullExceptionsInEngineLog(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        foreach (var inputFailure in new[] { false, true })
        {
            Exception failure = inputFailure
                ? new InputSimulationException("受控输入失败。请重新尝试。")
                : new InvalidOperationException("仅供诊断的受控异常细节");
            var environment = new CraftTestEnvironment(Path.Combine(directory, inputFailure ? "input" : "unexpected"));
            environment.CopyReply = (_, _) => environment.Clicks.Count == 0 ? baseline : throw failure;
            var message = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: false, expectedUseCount: 1);
            using var report = ReadRunReport(environment.DataDirectory);
            Require((inputFailure
                        ? message.Contains("受控输入失败", StringComparison.Ordinal) && message.Contains("重新尝试", StringComparison.Ordinal)
                        : message.Contains("洗词缀运行失败", StringComparison.Ordinal) && message.Contains("反馈诊断日志", StringComparison.Ordinal) &&
                          !message.Contains(failure.Message, StringComparison.Ordinal)) &&
                    report.RootElement.GetProperty("summary").GetProperty("stopReason").GetString() == message &&
                    environment.LogMessages.Any(log => log.StartsWith("[引擎] Loop: 异常", StringComparison.Ordinal) &&
                        log.Contains(failure.Message, StringComparison.Ordinal) &&
                        log.Contains($"{nameof(CraftTestEnvironment)}.{nameof(CraftTestEnvironment.CopyItemTextAsync)}", StringComparison.Ordinal)),
                $"提示应按异常类型发布，完整异常和抛出位置应保留在引擎日志。实际：{message}");
        }
    }

    public static void SuccessMessageUsesUseCount(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        var engine = new CraftEngine(environment, (run, token) =>
        {
            // 夹具让诊断点击计数和 UseCount 分离，以区分成功提示实际读取的计数。
            run.Measurement.BeginClick("受控诊断点击");
            run.Measurement.ClickSent();
            run.OnSuccess(token);
            return Task.CompletedTask;
        }, environment.ReleaseAllKeysAsync);
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CraftStatus? status = null;
        engine.StatusUpdated += update => status = update;
        engine.Stopped += message => stopped.TrySetResult(message);
        try
        {
            engine.Start(Rules(CraftMode.Single, "最大生命"), Coordinates, 10, false, true, "", 10, false, false);
            var message = stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            using var report = ReadRunReport(directory);
            var summary = report.RootElement.GetProperty("summary");
            Require(engine.UseCount == 0 && summary.GetProperty("sentClicks").GetInt32() == 1 &&
                    message.StartsWith("匹配成功", StringComparison.Ordinal) &&
                    message.Contains($"共使用 {engine.UseCount} 次通货", StringComparison.Ordinal) &&
                    status?.Text == message && environment.CompletionMessages.Single() == message &&
                    summary.GetProperty("stopReason").GetString() == message,
                $"弹窗、状态和报告应使用 UseCount。实际：{message}");
        }
        finally { Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "成功提示用例须完整关闭引擎"); }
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

    private const string ImplicitAffixHeaders = "{ 基底属性 }\n+9 最大魔力\n{ 附魔 }\n+8 智慧";

    private static string MagicZero(string variant, string headers = "")
        => Item("魔法").Replace("测试装备", $"{variant} 测试装备", StringComparison.Ordinal) + headers;

    public static void TransmutationAcceptsMagicZero(string directory, bool hasHeaders, bool late = false)
    {
        var baseline = Item("普通");
        var zero = MagicZero("最大生命冰霜抗性", hasHeaders ? ImplicitAffixHeaders : "");
        var one = Item("魔法", "+51 最大生命");
        var two = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var three = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "移动速度提高 10%");
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, alt) =>
        {
            if (environment.Clicks.Count == 1 && !late && !hasHeaders && alt)
            {
                environment.KeepCopySequence = true;
                return two;
            }
            return environment.Clicks.Count switch
            {
                0 => baseline,
                1 => late && environment.Selections.Count == 1 ? baseline : zero,
                2 => one,
                3 => two,
                4 => three,
                _ => throw new InvalidOperationException("多点了一次"),
            };
        };
        var message = Run(Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"), environment, expectSuccess: false);
        Require(message.StartsWith("匹配成功", StringComparison.Ordinal), $"蜕变至魔法零词缀应继续改造，实际：{message}");
        int[] selections = late ? [60, 60, 20, 30, 40] : [60, 20, 30, 40];
        Require(environment.Selections.SequenceEqual(selections) &&
                environment.Clicks.SequenceEqual([(60, false), (20, false), (30, false), (40, false)]) &&
                environment.SequenceChecks.All(checkedSequence => checkedSequence) && !environment.IsShiftHeld,
            "魔法零词缀即使名称命中也应改造，一条命中才增幅。蜕变不得补点或采用旧写入");
        using var report = ReadRunReport(directory);
        var summary = report.RootElement.GetProperty("summary");
        Require(summary.GetProperty("confirmedTransitions").GetInt32() == 4 &&
                summary.GetProperty("supplementClicksSent").GetInt32() == 0 &&
                report.RootElement.GetProperty("recentItemStates")[0].GetProperty("afterText").GetString() == zero,
            "正式确认过的蜕变结果须为 Magic/0，蜕变只确认一次");
        if (late)
            Require(report.RootElement.GetProperty("recentStall").GetProperty("rechecks")[0].GetProperty("outcome").GetString() == "Accepted",
                "补点前晚到的魔法零词缀须归原击");
        else if (!hasHeaders)
            Require(summary.GetProperty("emptyCopies").GetInt32() == 1 &&
                    environment.CopyShortcuts.Take(4).SequenceEqual([(false, false), (false, true), (true, false), (true, true)]),
                "应尝试备用复制，并拒绝其序号未更新的非零文本");
    }

    public static void Mode3RejectsOverfullTransmutation(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count == 0
            ? Item("普通") : Item("魔法", "+51 最大生命", "+8 力量", "+7 智慧");
        var message = Run(Rules(CraftMode.AltAugRegal, "最大生命"), environment, expectSuccess: false, exhaustionThreshold: 1);
        Require(environment.Selections.SequenceEqual([60]) && environment.Clicks.SequenceEqual([(60, false)]) &&
                !environment.IsShiftHeld && message.Contains("蜕变后识别到 3 条显式词缀", StringComparison.Ordinal) &&
                message.Contains("超出本玩法支持的 2 条", StringComparison.Ordinal) &&
                message.Contains("按 Ctrl+C 反馈完整文本", StringComparison.Ordinal),
            $"蜕变后超过两条必须在选下一种通货前停止，实际：{message}");
    }

    public static void AugmentationReportsMissingAffixTitles(string directory)
    {
        var raw = Item("魔法") + "+51 最大生命";
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count switch
        {
            0 => Item("魔法", "+50 最大生命"),
            1 => Item("魔法", "+51 最大生命"),
            _ => raw,
        };
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), environment,
            expectSuccess: false, exhaustionThreshold: 1);
        Require(message.Contains("增幅石后，复制文本里没有词缀标题", StringComparison.Ordinal) &&
                message.Contains("可能是客户端打了修改物品文本的补丁", StringComparison.Ordinal),
            $"A 类标题缺失应说明原因和处理办法。实际：{message}");
        Console.WriteLine($"INFO A 类标题缺失 {message}");
        AssertSavedAffixEvidence(directory, "MissingAdvancedAffixHeaders", 0, raw);
    }

    public static void AugmentationKeepsUnrecognizedHeaderEvidenceThroughRetries(string directory)
    {
        var altered = Item("魔法", "+51 最大生命");
        var unrecognized = Item("魔法") + "  { 基底属性 }\n+51 最大生命";
        var replies = new Queue<string?>([Item("魔法", "+50 最大生命"), altered, unrecognized, null, altered]);
        var environment = new CraftTestEnvironment(directory) { CopyReply = (_, _) => replies.Dequeue() };
        var message = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), environment,
            expectSuccess: false, exhaustionThreshold: 2);
        Require(message.Contains("属性标题里认不出前缀或后缀", StringComparison.Ordinal) &&
                message.Contains("可能是客户端打了修改物品文本的补丁", StringComparison.Ordinal) &&
                environment.LogMessages.Any(log => log.StartsWith("[同步] 增幅石 词缀标题校验失败", StringComparison.Ordinal) &&
                    log.Contains("reasonCode=NoRecognizedExplicitAffixHeaders", StringComparison.Ordinal) &&
                    log.Contains("rarity=Magic→Magic, expected=Magic, clicks=2", StringComparison.Ordinal)),
            $"B 类应指向未识别的前后缀和反馈办法，日志保留稀有度及点击。实际：{message}");
        Require(replies.Count == 0 && environment.Selections.SequenceEqual([20]) &&
                environment.Clicks.SequenceEqual([(20, false), (20, true)]) &&
                environment.CopyShortcuts.SequenceEqual([(false, false), (true, false), (true, false), (true, false), (true, true)]),
            "有头文本不触发备用复制，只有随后的空读触发现有备用，仍只点击一次增幅");
        AssertSavedAffixEvidence(directory, "NoRecognizedExplicitAffixHeaders", 1, unrecognized);
    }

    public static void Mode2AcceptsMagicZeroBaseline(string directory, bool hasHeaders)
    {
        var zero = MagicZero("启动", hasHeaders ? ImplicitAffixHeaders : "");
        var environment = new CraftTestEnvironment(directory);
        var alterations = hasHeaders ? 2 : 1;
        environment.CopyReply = (_, _) => environment.Clicks.Count switch
        {
            0 => zero,
            var count when count < alterations => Item("魔法", "+42 最大魔力"),
            var count when count == alterations => Item("魔法", "+51 最大生命"),
            var count when count == alterations + 1 => Item("魔法", "+51 最大生命", "+20% 冰霜抗性"),
            _ => throw new InvalidOperationException("多点了一次"),
        };
        var message = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), environment, expectSuccess: false);
        Require(message.StartsWith("匹配成功", StringComparison.Ordinal) && environment.Selections.SequenceEqual([20]) &&
                environment.Clicks.SequenceEqual(Enumerable.Repeat((20, false), alterations).Append((20, true))) &&
                environment.ShiftHolds == 1 && environment.ShiftReleases == 1 && !environment.IsShiftHeld,
            $"Mode 2 应从 Magic/0 启动，改造第一条无命中应继续、有命中才增幅，实际：{message}");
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
        Require(message.StartsWith("匹配成功", StringComparison.Ordinal) &&
                environment.Selections.SequenceEqual([20]) && environment.Clicks.SequenceEqual([(20, false), (20, true)]),
            "基线备用成功仍以 Ctrl+C 首试 Shift，Shift 下备用成功后只切换剪贴板组合");
        Require(environment.LogMessages.Any(message => message.Contains("收到物品文本但无高级词缀头", StringComparison.Ordinal)) &&
                environment.SequenceChecks.All(checkedSequence => checkedSequence),
            "记录收到无头文本，所有尝试仍须验证写入序号");
        Console.WriteLine($"INFO 复制组合 (Shift, Alt) 为 {string.Join(", ", environment.CopyShortcuts)}");
    }

    private static string ExcludedItem => Item("魔法", "+10 最大生命").Replace("样本", "禁用词名", StringComparison.Ordinal);
    private static string PartialHit => Item("魔法") + "+10 最大生命";

    public static void FullCopyOverridesTentativeHit(string directory)
    {
        var clean = Item("魔法", "+20 最大生命");
        var rules = Rules(CraftMode.Single, "最大生命");
        rules.ExcludeAffixes.Add(new AffixRule { Text = "禁用词名" });
        foreach (var withExclusion in new[] { true, false })
        {
            if (!withExclusion) rules.ExcludeAffixes.Clear();
            var environment = new CraftTestEnvironment(Path.Combine(directory, withExclusion.ToString()));
            var copies = new Queue<string>([ExcludedItem, PartialHit, ExcludedItem, clean]);
            environment.CopyReply = (_, _) => copies.Dequeue();
            Run(rules, environment, expectedUseCount: 1);
            using var report = ReadRunReport(environment.DataDirectory);
            var observed = report.RootElement.GetProperty("recentItemStates")[0].GetProperty("afterText").GetString();
            Require(copies.Count == 0 && observed == clean && environment.Selections.Count == 1,
                "备用完整同文必须撤销暂存的格式变化，只有后续完整新文本可确认原击");
        }
    }

    public static void ExclusionsRequireVerifiableHit(string directory)
    {
        Check("alternate-empty", [ExcludedItem, PartialHit], null, true, false);
        Check("both-partial", [PartialHit], PartialHit, true, false);
        Check("conflicting-partial", [ExcludedItem, PartialHit], Item("魔法") + "+11 最大魔力", true, false);
        Check("late-full", [ExcludedItem, PartialHit, null], Item("魔法", "+20 最大生命"), true, true);
        Check("no-exclusions", [ExcludedItem, PartialHit], null, false, true);

        void Check(string name, string?[] copies, string? furtherCopy, bool exclude, bool success)
        {
            var rules = Rules(CraftMode.Single, "最大生命");
            if (exclude) rules.ExcludeAffixes.Add(new AffixRule { Text = "禁用词名" });
            var initial = new Queue<string?>(copies);
            var environment = new CraftTestEnvironment(Path.Combine(directory, name))
            {
                CopyReply = (_, _) => initial.TryDequeue(out var text) ? text : furtherCopy,
            };
            var message = Run(rules, environment, expectSuccess: false);
            using var report = ReadRunReport(environment.DataDirectory);
            var summary = report.RootElement.GetProperty("summary");
            Require((success ? message.StartsWith("匹配成功") : message.Contains("排除词缀")) &&
                    environment.Clicks.Count == 1 && environment.Selections.Count == 1 && !environment.IsShiftHeld &&
                    summary.GetProperty("confirmedTransitions").GetInt32() == (success ? 1 : 0),
                $"{name}：证据不足时只复读，不能提前成功或补点。实际结果：{message}");
        }
    }

    public static void RecheckUsesFullCopy(string directory)
    {
        foreach (var currency in new[] { Currency.Alteration, Currency.Custom })
        {
            var rules = Rules(CraftMode.Single, "最大生命");
            rules.SingleCurrency = currency;
            rules.ExcludeAffixes.Add(new AffixRule { Text = "禁用词名" });
            var environment = new CraftTestEnvironment(Path.Combine(directory, currency));
            environment.CopyReply = (_, alternate) => environment.Clicks.Count >= 2 ? Item("魔法", "+20 最大生命") :
                environment.Selections.Count == 2 && !alternate ? PartialHit : ExcludedItem;
            var message = Run(rules, environment, expectSuccess: false);
            using var report = ReadRunReport(environment.DataDirectory);
            var summary = report.RootElement.GetProperty("summary");
            Require(message.StartsWith("匹配成功") && environment.Clicks.Count == 2 &&
                    environment.Selections.Count == 2 && summary.GetProperty("confirmedTransitions").GetInt32() == 1 &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == 1 && !environment.IsShiftHeld,
                $"{currency} 的复查须保留完整原文的排除，直至下一击取得实际命中。实际结果：{message}");
        }

        var custom = Rules(CraftMode.Single, "最大生命");
        custom.SingleCurrency = Currency.Custom;
        custom.ExcludeAffixes.Add(new AffixRule { Text = "禁用词名" });
        var partial = new CraftTestEnvironment(Path.Combine(directory, "partial-recheck"));
        partial.CopyReply = (_, alternate) => partial.Selections.Count == 1 ? ExcludedItem :
            alternate ? Item("魔法") + "+11 最大魔力" : PartialHit;
        var stopped = Run(custom, partial, expectSuccess: false);
        Require(stopped.Contains("排除词缀") && partial.Clicks.Count == 1 && !partial.IsShiftHeld,
            "复查中的两份简略文本相互矛盾时不得补点或报成功：" + stopped);
    }

    public static void AffixStopReportStoresBoundedOriginalTextAndHeaderCounts(string directory)
    {
        var raw = Item("魔法") + "  { 基底属性 }\r\n" + string.Concat(Enumerable.Repeat("词😀", 400)) +
                  "\n{ 附魔 }\n后面的头也要计数";
        var environment = CreateAugmentationFailure(directory);
        Run(Rules(CraftMode.AltAug, "最大生命"), environment, expectSuccess: false, exhaustionThreshold: 1);
        AssertSavedAffixEvidence(directory, "NoRecognizedExplicitAffixHeaders", 2, raw);

        var occupied = Path.Combine(directory, "不能作为报告目录");
        File.WriteAllText(occupied, "占用路径");
        var failing = CreateAugmentationFailure(occupied);
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), failing, expectSuccess: false, exhaustionThreshold: 1);
        Require(message.Contains("属性标题里认不出前缀或后缀", StringComparison.Ordinal) &&
                message.Contains("可能是客户端打了修改物品文本的补丁", StringComparison.Ordinal) &&
                failing.Clicks.SequenceEqual([(20, false), (20, true)]) && !failing.IsShiftHeld &&
                failing.LogMessages.Any(message => message.Contains("报告未保存", StringComparison.Ordinal)),
            "报告写入失败时仍完成原本的安全停机");

        CraftTestEnvironment CreateAugmentationFailure(string path)
        {
            var fixture = new CraftTestEnvironment(path);
            fixture.CopyReply = (_, _) => fixture.Clicks.Count switch
            {
                0 => Item("魔法", "+50 最大生命"),
                1 => Item("魔法", "+51 最大生命"),
                _ => raw,
            };
            return fixture;
        }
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
        AssertBoundedAffixText(evidence, raw);
    }

    private static void AssertBoundedAffixText(JsonElement evidence, string raw)
    {
        var saved = evidence.GetProperty("itemText").GetString()!;
        const int maxBytes = 2048;
        Require(raw.StartsWith(saved, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(saved) <= maxBytes &&
                (saved.Length == raw.Length || Encoding.UTF8.GetByteCount(raw[..saved.Length] +
                     Rune.GetRuneAt(raw, saved.Length)) > maxBytes),
            "报告应逐字符保留原文前缀，UTF-8 最多 2 KB");
    }

    public static void FracturedReportCountsConsecutiveUnchangedClicks(string directory)
    {
        var baseline = CraftLoopChecks.FracturedAmulet;
        const string lockedMod = "+62(60-64) 最大魔力";
        var changed = baseline.Replace(lockedMod,
            lockedMod + "\n{ 后缀属性 \"样本\" }\n+12 力量", StringComparison.Ordinal);
        var hit = changed.Replace("+12 力量", "+20% 冰霜抗性", StringComparison.Ordinal);
        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug })
        {
            var dataDirectory = Path.Combine(directory, mode.ToString());
            var environment = new CraftTestEnvironment(dataDirectory);
            environment.CopyReply = (_, _) => environment.Clicks.Count switch
            {
                <= 2 => baseline, <= 4 => changed, _ => hit,
            };
            Run(Rules(mode, "冰霜抗性"), environment);

            var reportPath = Directory.GetFiles(Path.Combine(dataDirectory, "craft-runs"), "run-*.json").Single();
            using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
            var summary = report.RootElement.GetProperty("summary");
            Require(summary.GetProperty("sentClicks").GetInt32() == 5 &&
                    summary.GetProperty("confirmedTransitions").GetInt32() == 2 &&
                    summary.GetProperty("unchangedWindows").GetInt32() == 3 &&
                    summary.GetProperty("longestUnchangedWindowStreak").GetInt32() == 2 &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == 3 &&
                    summary.GetProperty("reselectionsCompleted").GetInt32() == 2 &&
                    report.RootElement.GetProperty("recentStall").GetProperty("firstClickNumber").GetInt32() == 4 &&
                    environment.Selections.SequenceEqual([20, 20, 20]) &&
                    !Directory.Exists(Path.Combine(dataDirectory, "diag")),
                $"{mode} 连续两窗只重选一次，确认变化后再停滞可重选，成功恢复不另存停机诊断");
        }
    }

    public static void FracturedAlterationAcceptsFirstChangedCopy(string directory)
    {
        var baseline = CraftLoopChecks.FracturedAmulet;
        var hit = baseline.Replace("+62(60-64) 最大魔力",
            "+62(60-64) 最大魔力\n{ 后缀属性 \"样本\" }\n+20% 冰霜抗性", StringComparison.Ordinal);
        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug })
        {
            var copies = new Queue<string>([baseline, hit]);
            var environment = new CraftTestEnvironment(Path.Combine(directory, mode.ToString())) { CopyReply = (_, _) => copies.Dequeue() };
            Run(Rules(mode, "冰霜抗性"), environment);
            Require(copies.Count == 0 && environment.Clicks.SequenceEqual([(20, false)]) && environment.Selections.SequenceEqual([20]),
                $"{mode} 首份有效变化直接采用，破碎词缀占位不变");
        }
    }

    public static void AllModesCountFracturedAffixes()
    {
        const string cluster = """
            物品类别: 珠宝
            稀 有 度: 魔法
            泛光的野蛮之大型星团珠宝
            --------
            增加 12 个天赋技能 (enchant)
            增加的小天赋获得：法术伤害提高 10% (enchant)
            --------
            { 前缀属性 "泛光的" (等阶：1) — 防御, 能量护盾 }
            增加的小天赋还获得：+10(10-12) 最大能量护盾
            { 破碎的 后缀属性 "野蛮之" (等阶：3) — 属性 }
            增加的小天赋还获得：+3(2-3) 力量
            --------
            分裂之物
            """;
        var snapshot = CraftRun.CreateItemSnapshot(cluster);
        Require(snapshot.State.Rarity == ItemRarity.Magic, "破碎星团仍按魔法处理");
        Require(snapshot.State.ExplicitAffixCount == 2, "所有模式都必须把破碎词缀计入真实词缀位");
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
        Require(environment.CopyShortcuts.SequenceEqual(new[] { (false, false), (true, false), (true, true) }
                    .Concat(Enumerable.Repeat((true, false), 6))) &&
                environment.SentActions.SequenceEqual(["copy", "right", "shift", "left", "copy", "copy",
                    "right", "shift", "left", "copy", "right", "shift", "left", "copy", "left", "copy",
                    "right", "shift", "left", "copy", "right", "shift", "left", "copy", "right", "shift", "left", "copy"]),
            "常规轨迹保持选币、Shift、点击及两种复制键的事件顺序");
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
        bool expectSuccess = true, int exhaustionThreshold = 10, int? expectedUseCount = null, Action? onError = null,
        bool mode2ScourAlch = false, Action<CraftEngine>? configure = null, Dictionary<string, Point>? coordinates = null)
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
            configure?.Invoke(engine);
            engine.Start(rules, coordinates ?? Coordinates, 10, false, false, "", exhaustionThreshold, mode2ScourAlch, useExalt);
            Await(stopped.Task);
            Require(error is null || error == stopped.Task.Result, $"弹窗与结束状态应使用同一句提示。实际：{error} / {stopped.Task.Result}");
            if (expectedUseCount is { } count)
                Require(engine.UseCount == count, $"预期 UseCount={count}，实际 {engine.UseCount}");
            if (expectSuccess)
            {
                Require(stopped.Task.Result.StartsWith("匹配成功", StringComparison.Ordinal), stopped.Task.Result);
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

    private static void Await(Task task) => task.WaitAsync(TimeSpan.FromSeconds(40)).GetAwaiter().GetResult();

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
    internal nint ForegroundHandle { get; set; } = (nint)1;
    internal uint ForegroundPid { get; set; } = 1;
    internal Action? ResumeForeground { get; set; }
    internal Func<string, bool, CancellationToken, Task>? BeforeSend { get; set; }
    internal Action<string, bool>? AfterSend { get; set; }
    internal Func<ushort, bool>? KeyIsDown { get; set; }
    internal bool KeepCopySequence { get; set; }
    internal bool CanClearClipboard { get; set; } = true;
    internal Action? BeforeClipboardRead { get; set; }
    internal ConcurrentQueue<string> LogMessages { get; } = new();
    internal List<string> CompletionMessages { get; } = [];
    internal List<string> CompletionSounds { get; } = [];
    internal List<(bool Shift, bool Alt)> CopyShortcuts { get; } = [];
    internal List<(int Before, int After)> CopyTimings { get; } = [];
    internal List<string> SentActions { get; } = [];
    internal List<string> TraceActions { get; } = [];
    internal int MouseReleases { get; private set; }
    internal int AltHolds { get; private set; }
    internal int AltReleases { get; private set; }
    internal int ForegroundWaits { get; private set; }
    internal List<(int X, int Y)> CopyPositions { get; } = [];
    internal List<int> CopyMovementWaits { get; } = [];
    internal List<(int X, int Y)> BenchClicks { get; } = [];
    internal List<bool> SequenceChecks { get; } = [];
    internal List<int> Selections { get; } = [];
    internal List<(int Selected, bool Paired)> Clicks { get; } = [];
    internal List<(int X, int Y, bool Exact)> ClickTargets { get; } = [];
    internal List<(int X, int Y)> StashTargets { get; } = [];
    internal int ShiftHolds { get; private set; }
    internal int ShiftReleases { get; private set; }

    public string DataDirectory => dataDirectory;
    public string TargetProcess => "fixture";
    public CancellationToken EmergencyToken => CancellationToken.None;
    public bool IsShiftHeld { get; private set; }

    public bool IsTargetForeground(CraftInputWindow? window = null) => CheckForeground(window);

    private bool CheckForeground(CraftInputWindow? window, bool startingClick = false)
        => window?.Check(TargetInForeground ? new(ForegroundHandle, ForegroundPid) : null, startingClick)
           ?? TargetInForeground;
    public bool IsKeyDown(ushort virtualKey) => KeyIsDown?.Invoke(virtualKey) == true;
    public void ResetEmergencyStop() { }
    public void ResetCraftClickInterval() { }
    public void Log(string message) => LogMessages.Enqueue(message);
    public void PlayCompletionSound(string name) => CompletionSounds.Add(name);
    public void ShowCompletionNotification(string message) => CompletionMessages.Add(message);
    public async Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token,
        CraftInputWindow? window = null)
    {
        if (CheckForeground(window)) return default;
        ForegroundWaits++;
        var shiftWasHeld = IsShiftHeld;
        if (shiftWasHeld) await ReleaseShiftAsync(CancellationToken.None);
        ResumeForeground?.Invoke();
        while (!CheckForeground(window)) await Task.Delay(10, token);
        return new(true, shiftWasHeld);
    }

    public Task MoveToAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null)
    {
        token.ThrowIfCancellationRequested();
        if (window is { StopOnForegroundLoss: true } && !CheckForeground(window))
            throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
        CopyPositions.Add((x, y));
        CopyMovementWaits.Add(settleMs);
        return Task.CompletedTask;
    }

    public Task ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null)
        => ClickAsync(window, token, () => BenchClicks.Add((x, y)));

    public Task ReleaseAllKeysAsync(CancellationToken token)
    {
        TraceActions.Add("release-all");
        IsShiftHeld = false;
        return Task.CompletedTask;
    }

    public Task HoldShiftAsync(CancellationToken token, CraftInputWindow? window = null)
        => SendAsync("shift", window, token, () =>
        {
            ShiftHolds++;
            TraceActions.Add("shift-down");
            IsShiftHeld = true;
        });

    public Task ReleaseShiftAsync(CancellationToken token)
    {
        ShiftReleases++;
        TraceActions.Add("shift-up");
        IsShiftHeld = false;
        return Task.CompletedTask;
    }

    public async Task RightClickAsync(int x, int y, CancellationToken token, CraftInputWindow? window = null)
    {
        await SendAsync("right", window, token, () =>
        {
            _selected = x;
            Selections.Add(x);
            TraceActions.Add($"select:{x}");
        });
        MouseReleases++;
    }

    public Task ShiftClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null, bool exactPosition = false)
        => ClickAsync(window, token, () => RecordClick(x, y, exactPosition, paired: false));

    public Task ShiftAltClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null, bool exactPosition = false)
        => CraftAltClick.RunAsync(
            () => InputSendBoundary.SendWhenForeground(() => CheckForeground(window), () => { },
                () => { AltHolds++; TraceActions.Add("alt-down"); }, token),
            () => { AltReleases++; TraceActions.Add("alt-up"); },
            clickToken => ClickAsync(window, clickToken, () => RecordClick(x, y, exactPosition, paired: true)),
            (_, _) => Task.CompletedTask, token);

    public Task ControlClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow window)
        => SendAsync("stash", window, token, () =>
        {
            if (IsShiftHeld) throw new InvalidOperationException("存仓前必须松开 Shift");
            StashTargets.Add((x, y));
        });

    private async Task ClickAsync(CraftInputWindow? window, CancellationToken token, Action click)
    {
        await SendAsync("left", window, token, () =>
        {
            click();
            TraceActions.Add("click");
            window?.ClickSent();
        }, startingClick: true);
        MouseReleases++;
    }

    private void RecordClick(int x, int y, bool exactPosition, bool paired)
    {
        if (!IsShiftHeld) throw new InvalidOperationException("通货点击前必须保持 Shift");
        Clicks.Add((_selected, paired));
        ClickTargets.Add((x, y, exactPosition));
    }

    private Task SendAsync(string action, CraftInputWindow? window, CancellationToken token, Action send,
        bool startingClick = false)
    {
        var recovery = window?.Recovery == true;
        return InputSendBoundary.WaitThenSendAsync(BeforeSend?.Invoke(action, recovery, token) ?? Task.CompletedTask,
            () => CheckForeground(window, startingClick), () => { }, () =>
            {
                send();
                SentActions.Add(action);
                AfterSend?.Invoke(action, recovery);
            }, token);
    }

    public bool TryClearClipboard(CancellationToken token)
    {
        if (!CanClearClipboard) return false;
        _clipboard = null;
        _sequence++;
        return true;
    }

    public async Task<uint> CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt, bool captureClipboardSequence,
        CancellationToken token, CraftInputWindow? window = null)
    {
        var sequence = 0u;
        await SendAsync("copy", window, token, () =>
        {
            sequence = _sequence;
            CopyShortcuts.Add((IsShiftHeld, withAlt));
            TraceActions.Add($"copy:{IsShiftHeld}:{withAlt}");
            CopyTimings.Add((beforeMs, afterMs));
            _clipboard = CopyReply(IsShiftHeld, withAlt);
            if (_clipboard is not null && !KeepCopySequence) _sequence++;
            KeepCopySequence = false;
        });
        return captureClipboardSequence ? sequence : 0;
    }

    public string ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token)
    {
        BeforeClipboardRead?.Invoke();
        SequenceChecks.Add(sequenceBeforeCopy.HasValue);
        return sequenceBeforeCopy is { } before
            ? ClipboardHelper.ReadOpenedTextWrittenAfter(before, () => _clipboard ?? string.Empty, () => _sequence)
            : _clipboard ?? string.Empty;
    }

    public uint ReadClipboardSequenceNumber() => _sequence;
}
