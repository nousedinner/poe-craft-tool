using System.Text;
using System.Text.Json;
using ShiKe.Services;
using ShiKe.Tools.Craft;

internal static partial class CraftFlowChecks
{
    public static void EleventhReadConfirmsWithoutReclick(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var hit = Item("魔法", "+51 最大生命");
        var environment = new CraftTestEnvironment(directory);
        var reads = 0;
        environment.CopyReply = (_, _) => environment.Clicks.Count == 0 || ++reads <= 10 ? baseline : hit;
        var result = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: false);
        Require(result.StartsWith("匹配成功", StringComparison.Ordinal) && reads == 11 &&
                environment.Clicks.SequenceEqual([(20, false)]) && environment.Selections.SequenceEqual([20]),
            $"第 11 读应以原击命中，实际 {result}，点击 {environment.Clicks.Count}，选币 {environment.Selections.Count}");

        var magic = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var rare = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var exaltHit = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量", "+10% 移动速度");
        var exalted = new CraftTestEnvironment(Path.Combine(directory, "exalted"));
        reads = 0;
        exalted.CopyReply = (_, _) => exalted.Clicks.Count switch
        {
            0 => Item("普通"), 1 => magic, 2 => rare, _ => ++reads <= 10 ? rare : exaltHit,
        };
        result = Run(Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"), exalted,
            useExalt: true, expectSuccess: false);
        Require(result.StartsWith("匹配成功", StringComparison.Ordinal) && reads == 11 &&
                exalted.Clicks.SequenceEqual([(60, false), (40, false), (70, false)]) &&
                exalted.Selections.SequenceEqual([60, 40, 70]),
            $"崇高第 11 读应以原击命中，实际 {result}，点击 {exalted.Clicks.Count}，选币 {exalted.Selections.Count}");
    }

    public static void EveryStepRecoversWithItsOwnInput(string directory)
    {
        var normal = Item("普通");
        var magic = Item("魔法", "+9 最大魔力");
        var magicHit = Item("魔法", "+51 最大生命");
        var magicTwo = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var rare = Item("稀有", "+9 最大魔力", "+7 力量", "+8 敏捷");
        var rareHit = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+10% 移动速度");
        var regalMiss = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var exaltMiss = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量", "+8 敏捷");
        var mode3 = Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度");
        var failures = new List<string>();

        foreach (var (currency, position, before, after) in new[]
                 { (Currency.Alteration, 20, magic, magicHit), (Currency.Chaos, 80, rare, rareHit),
                   (Currency.Custom, 90, magic, magicHit) })
        {
            var rules = Rules(CraftMode.Single, "最大生命");
            rules.SingleCurrency = currency;
            Check(currency, rules, before, [(position, false, after)], [position], 0, 0);
        }

        var alterationAugmentation = Rules(CraftMode.AltAug, "最大生命", "冰霜抗性");
        Check("mode2-alt", alterationAugmentation, magic, [(20, false, magicHit), (20, true, magicTwo)], [20], 0, 0);
        Check("mode2-aug", alterationAugmentation, magic, [(20, false, magicHit), (20, true, magicTwo)], [20], 1, 0);
        var scourAlchemy = Rules(CraftMode.AltAug, "最大生命");
        Check("mode2-scour", scourAlchemy, rare, [(25, true, normal), (25, false, rareHit)], [25], 0, 0, scourAlch: true);
        Check("mode2-alch", scourAlchemy, rare, [(25, true, normal), (25, false, rareHit)], [25], 1, 0, scourAlch: true);

        var mode3Steps = new (int, bool, string)[]
        {
            (50, false, normal), (60, false, magic), (20, false, magicHit), (30, false, magicTwo),
            (40, false, regalMiss), (70, false, exaltMiss), (50, false, normal), (60, false, magicTwo), (40, false, rareHit),
        };
        for (var index = 0; index <= 6; index++)
            Check($"mode3-{index}", mode3, rare, mode3Steps, [50, 60, 20, 30, 40, 70, 50, 60, 40], index, index, exalt: true);
        Check("harvest", Rules(CraftMode.Harvest, "最大生命"), "", [(0, false, rare), (0, false, rareHit)], [], 1, 0);
        Require(failures.Count == 0, string.Join(" | ", failures));

        void Check(string name, CraftRules rules, string initial, (int Position, bool Paired, string After)[] steps,
            int[] selections, int stallAt, int selectedIndex, bool scourAlch = false, bool exalt = false)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            var stalledClick = stallAt + 1;
            var before = stallAt == 0 ? initial : steps[stallAt - 1].After;
            var copiesOnStall = 0;
            var notices = 0;
            var recoveryActions = new List<string>();
            environment.AfterSend = (action, recovery) => { if (recovery) recoveryActions.Add(action); };
            environment.CopyReply = (_, _) =>
            {
                var clicks = environment.Clicks.Count + environment.BenchClicks.Count;
                if (clicks == stalledClick) return ++copiesOnStall == 2 ? null : before;
                var index = clicks - (clicks > stalledClick ? 2 : 1);
                if (index < 0) return initial;
                return index < steps.Length ? steps[index].After : throw new InvalidOperationException("多点了一次");
            };
            var result = Run(rules, environment, expectSuccess: false, useExalt: exalt, mode2ScourAlch: scourAlch,
                expectedUseCount: steps.Length + 1,
                configure: engine => engine.StatusUpdated += status =>
                {
                    if (status.Text.Contains("未观察到变化，正在", StringComparison.Ordinal)) notices++;
                });
            var harvest = rules.Mode == CraftMode.Harvest;
            var expectedClicks = steps.Select(step => (step.Position, step.Paired)).ToList();
            expectedClicks.Insert(stallAt, expectedClicks[stallAt]);
            var expectedSelections = selections.ToList();
            if (!harvest) expectedSelections.Insert(selectedIndex, expectedSelections[selectedIndex]);
            if (!result.StartsWith("匹配成功", StringComparison.Ordinal) || notices != 1 ||
                !environment.Selections.SequenceEqual(expectedSelections) ||
                !(harvest ? environment.BenchClicks.SequenceEqual(Enumerable.Repeat((300, 300), expectedClicks.Count)) &&
                             environment.CopyPositions.All(point => point == (200, 200))
                          : environment.Clicks.SequenceEqual(expectedClicks)))
            {
                failures.Add($"{name} → {result}，恢复提示 {notices} 次，选币 {string.Join(',', environment.Selections)}");
                return;
            }
            using var report = ReadRunReport(environment.DataDirectory);
            var summary = report.RootElement.GetProperty("summary");
            var segment = report.RootElement.GetProperty("recentStall");
            var observation = segment.GetProperty("windows")[0];
            var recheck = segment.GetProperty("rechecks")[0];
            var recoveryClick = recoveryActions.IndexOf("left");
            Require(observation.GetProperty("clickNumber").GetInt32() == stalledClick &&
                    observation.GetProperty("phase").GetString()!.Length > 0 &&
                    observation.GetProperty("same").GetInt32() >= 2 && observation.GetProperty("empty").GetInt32() == 1 &&
                    observation.GetProperty("different").GetInt32() == 0 && observation.GetProperty("budgetMs").GetInt32() == 900 &&
                    observation.GetProperty("elapsedMs").GetInt64() >= 900 && observation.GetProperty("rejectionLimit").GetInt32() == 10 &&
                    observation.GetProperty("stopTrigger").GetString() == "ObservationBudget" &&
                    recheck.GetProperty("outcome").GetString() == "Unchanged" && recoveryClick > 0 && recoveryActions[recoveryClick - 1] == "copy" &&
                    summary.GetProperty("unchangedWindows").GetInt32() == 1 && summary.GetProperty("syncFailures").GetInt32() == 1 &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == 1 &&
                    summary.GetProperty("reselectionAttempts").GetInt32() == (harvest ? 0 : 1) &&
                    summary.GetProperty("reselectionsCompleted").GetInt32() == (harvest ? 0 : 1) &&
                    !Directory.Exists(Path.Combine(environment.DataDirectory, "diag")),
                $"{name} 恢复动作和报告不一致，窗口 {observation}；复查 {recheck}");
        }
    }

    public static void ConstantTextStopsOnTheTenthWindow(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        foreach (var mode in new[] { CraftMode.Single, CraftMode.Harvest })
        {
            var harvest = mode == CraftMode.Harvest;
            var path = Path.Combine(directory, mode.ToString());
            var environment = new CraftTestEnvironment(path) { CopyReply = (_, _) => baseline };
            var result = Run(Rules(mode, "最大生命"), environment, expectSuccess: false, expectedUseCount: harvest ? 11 : 10);
            Require(environment.Clicks.Count == (harvest ? 0 : 10) && environment.BenchClicks.Count == (harvest ? 11 : 0) &&
                    environment.Selections.Count == (harvest ? 0 : 2) &&
                    result.Contains("连续 10 次点击均未观察到物品变化", StringComparison.Ordinal) &&
                    result.Contains(harvest ? "核对工艺按钮、工艺区域" : "核对通货余量、录制位置", StringComparison.Ordinal),
                $"{mode} 应停在第 10 个窗口，实际 {environment.Clicks.Count + environment.BenchClicks.Count} 击，{result}");
            Console.WriteLine($"INFO 第 10 窗同文 {mode} {result}");
            using var report = ReadRunReport(path);
            var summary = report.RootElement.GetProperty("summary");
            var segment = report.RootElement.GetProperty("recentStall");
            var windows = segment.GetProperty("windows");
            Require(summary.GetProperty("sentClicks").GetInt32() == (harvest ? 11 : 10) &&
                    summary.GetProperty("confirmedTransitions").GetInt32() == 0 && summary.GetProperty("syncFailures").GetInt32() == 10 &&
                    summary.GetProperty("unchangedWindows").GetInt32() == 10 && summary.GetProperty("longestUnchangedWindowStreak").GetInt32() == 10 &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == 9 && segment.GetProperty("stopTrigger").GetString() == "StallLimit" &&
                    windows.GetArrayLength() == 10 && segment.GetProperty("rechecks").GetArrayLength() == 9 &&
                    windows[0].GetProperty("clickNumber").GetInt32() == (harvest ? 2 : 1) &&
                    windows[9].GetProperty("clickNumber").GetInt32() == (harvest ? 11 : 10),
                $"{mode} 报告须按实际发送计数，庄园首份观察单独保留。实际 {summary}");
            using var diagnostic = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(Path.Combine(path, "diag"), "*.json").Single()));
            var details = diagnostic.RootElement;
            Require(details.GetProperty("segmentStopTrigger").GetString() == "StallLimit" &&
                    details.GetProperty("copySlot").GetString() == (harvest ? CraftSlot.HarvestArea : CraftSlot.Item) &&
                    details.GetProperty("recheck").GetString() == "ok" &&
                    environment.CopyPositions[^1] == (harvest ? (200, 200) : (100, 100)),
                "整段仅保存一次终停诊断，2 秒复查使用本步原复制槽");
        }
    }

    public static void ExaltWithUnknownCapacityKeepsRecovery(string directory)
    {
        var magic = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var rare = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var hit = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量", "移动速度提高 10%");
        var rules = Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度");
        foreach (var late in new[] { true, false })
        {
            var path = Path.Combine(directory, late ? "late" : "same");
            var environment = new CraftTestEnvironment(path);
            environment.CopyReply = (_, _) => environment.Clicks.Count switch
            {
                0 => Item("普通"), 1 => magic, 2 => rare, _ => late && environment.Selections.Count == 4 ? hit : rare,
            };
            var message = Run(rules, environment, expectSuccess: false, useExalt: true);
            var expectedExaltClicks = late ? 1 : 10;
            Require(environment.Selections.SequenceEqual([60, 40, 70, 70]) &&
                    environment.Clicks.SequenceEqual(new[] { (60, false), (40, false) }
                        .Concat(Enumerable.Repeat((70, false), expectedExaltClicks))) && !environment.IsShiftHeld,
                $"崇高选币、点击和 Shift 应保持原行为，实际：{message}，总点击 {environment.Clicks.Count}");

            using var report = ReadRunReport(path);
            var summary = report.RootElement.GetProperty("summary");
            var segment = report.RootElement.GetProperty("recentStall");
            Require(summary.GetProperty("confirmedTransitions").GetInt32() == (late ? 3 : 2) &&
                    summary.GetProperty("unchangedWindows").GetInt32() == expectedExaltClicks &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == expectedExaltClicks - 1,
                "晚到的 +1 必须归原击，持续同文必须维持原 10 窗上限");
            if (late)
                Require(message.StartsWith("匹配成功", StringComparison.Ordinal) &&
                        segment.GetProperty("stopTrigger").GetString() == "TransitionAccepted" &&
                        segment.GetProperty("rechecks")[0].GetProperty("outcome").GetString() == "Accepted",
                    "补点前读到 Rare/4 应正常进入终检");
            else
                Require(segment.GetProperty("stopTrigger").GetString() == "StallLimit" &&
                        message.Contains("崇高石连续 10 次点击后未观察到新增词缀", StringComparison.Ordinal) &&
                        message.Contains("识别到 3 条显式词缀", StringComparison.Ordinal) &&
                        message.Contains("核对通货余量、录制位置和前后缀空位", StringComparison.Ordinal),
                    $"崇高同文停机应给出占位数和排查方向，实际：{message}");
        }
    }

    public static void LastPermittedWindowCanStillMatch(string directory)
    {
        var baseline = CraftLoopChecks.FracturedAmulet;
        var hit = baseline.Replace("+62(60-64) 最大魔力",
            "+62(60-64) 最大魔力\n{ 后缀属性 \"样本\" }\n+20% 冰霜抗性", StringComparison.Ordinal);
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count < 10 ? baseline : hit;
        Run(Rules(CraftMode.AltAug, "冰霜抗性"), environment, expectedUseCount: 10);
        using var report = ReadRunReport(directory);
        var summary = report.RootElement.GetProperty("summary");
        Require(environment.Clicks.Count == 10 && environment.Selections.SequenceEqual([20, 20]) &&
                summary.GetProperty("confirmedTransitions").GetInt32() == 1 && summary.GetProperty("unchangedWindows").GetInt32() == 9 &&
                report.RootElement.GetProperty("recentStall").GetProperty("stopTrigger").GetString() == "TransitionAccepted",
            "第 10 击有合格变化时应继续原终检，破碎位照常参与二词缀命中");
    }

    public static void AlterationStopsAfterThreeZeroResults(string directory, CraftMode mode, bool hasImplicitHeaders = false)
    {
        var mode3 = mode == CraftMode.AltAugRegal;
        var (headers, headerCount, recognized) = (mode3, hasImplicitHeaders) switch
        {
            (true, _) => (ImplicitAffixHeaders, 2, 0),
            (_, true) => (ImplicitAffixHeaders, 2, 0),
            _ => ("", 0, 0),
        };
        var last = MagicZero("三", headers + "\n" + string.Concat(Enumerable.Repeat("词😀", 400)));
        var rolls = new[] { MagicZero("一", headers), MagicZero("二", headers), last };
        var initial = mode3 ? new[] { Item("普通"), MagicZero("蜕变", ImplicitAffixHeaders) }
            : new[] { Item("魔法", "+9 最大魔力") };
        var replies = initial.Concat(rolls).ToArray();
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count < replies.Length
            ? replies[environment.Clicks.Count] : throw new InvalidOperationException("多点了一次");
        var message = Run(Rules(mode, "最大生命"), environment, expectSuccess: false);
        var expectedClicks = mode3 ? new[] { (60, false), (20, false), (20, false), (20, false) }
            : new[] { (20, false), (20, false), (20, false) };
        Require(message.Contains("连续 3 次改造后的文本有变化，但没认出词缀", StringComparison.Ordinal) &&
                message.Contains("可能是客户端打了修改物品文本的补丁", StringComparison.Ordinal) &&
                environment.Clicks.SequenceEqual(expectedClicks) &&
                environment.Selections.SequenceEqual(mode3 ? new[] { 60, 20 } : new[] { 20 }) &&
                environment.ShiftReleases == (mode3 ? 2 : 1) && !environment.IsShiftHeld,
            $"第 3 个已确认零词缀应立即停止并释放 Shift，实际：{message}，点击 {environment.Clicks.Count}");
        Console.WriteLine($"INFO 零词缀护栏 {message}");
        using var report = ReadRunReport(directory);
        var root = report.RootElement;
        var summary = root.GetProperty("summary");
        var evidence = root.GetProperty("affixFailureEvidence");
        Require(summary.GetProperty("confirmedTransitions").GetInt32() == expectedClicks.Length &&
                summary.GetProperty("sentClicks").GetInt32() == expectedClicks.Length &&
                summary.GetProperty("unchangedWindows").GetInt32() == 0 &&
                root.GetProperty("samples")[expectedClicks.Length - 1].GetProperty("confirmed").GetBoolean() &&
                evidence.GetProperty("reasonCode").GetString() == "ConsecutiveZeroAffixAlterations" &&
                evidence.GetProperty("phase").GetString() == "改造石" &&
                evidence.GetProperty("consecutiveZeroAffixAlterations").GetInt32() == 3 &&
                evidence.GetProperty("headerLineCount").GetInt32() == headerCount &&
                evidence.GetProperty("recognizedExplicitHeaderCount").GetInt32() == recognized &&
                evidence.GetProperty("explicitAffixCount").GetInt32() == 0 &&
                root.GetProperty("recentItemStates")[expectedClicks.Length - 1].GetProperty("afterText").ValueKind == JsonValueKind.Null,
            $"报告应保存第三次已确认转换和限长原文，实际：{summary}，{evidence}");
        AssertBoundedAffixText(evidence, last);
    }

    public static void ZeroAffixStreakCountsOnlyConfirmedChanges(string directory, CraftMode mode)
    {
        var mode3 = mode == CraftMode.AltAugRegal;
        var transmutationClicks = mode3 ? 1 : 0;
        var zero = MagicZero("零");
        var results = new[]
        {
            zero, MagicZero("二", ImplicitAffixHeaders), Item("魔法", "+9 最大魔力"),
            MagicZero("四"), MagicZero("五"), MagicZero("排除目标", ImplicitAffixHeaders),
            MagicZero("七"), MagicZero("七"), MagicZero("九", ImplicitAffixHeaders), MagicZero("迟到"),
        };
        var environment = new CraftTestEnvironment(directory);
        var emptyRead = false;
        var atLateRecheck = false;
        environment.ResumeForeground = () => environment.TargetInForeground = true;
        environment.AfterSend = (action, recovery) =>
        {
            if (action == "right" && recovery && environment.Clicks.Count == 10 + transmutationClicks)
                atLateRecheck = true;
        };
        environment.CopyReply = (_, _) =>
        {
            var click = environment.Clicks.Count - transmutationClicks;
            if (click < 0) return Item("普通");
            if (click == 0) return mode3 ? MagicZero("蜕变", ImplicitAffixHeaders) : Item("魔法", "+8 最大魔力");
            if (click == 2 && !emptyRead)
            {
                emptyRead = true;
                return null;
            }
            if (click == 9) environment.TargetInForeground = false;
            if (click == 10 && !atLateRecheck) return results[8];
            return click <= results.Length ? results[click - 1] : throw new InvalidOperationException("多点了一次");
        };
        var rules = Rules(mode, "最大生命");
        rules.ExcludeAffixes.Add(new AffixRule { Text = "排除目标" });
        var message = Run(rules, environment, expectSuccess: false);
        Require(message.Contains("连续 3 次改造后的文本有变化，但没认出词缀", StringComparison.Ordinal) &&
                message.Contains("可能是客户端打了修改物品文本的补丁", StringComparison.Ordinal) &&
                environment.Clicks.Count == 10 + transmutationClicks && environment.ForegroundWaits == 1 &&
                environment.CopyShortcuts.Any(copy => copy == (true, true)) && !environment.IsShiftHeld,
            $"非零和排除重置计数，空读、备用复制、前台恢复和同文补点不计数，实际：{message}，点击 {environment.Clicks.Count}");
        using var report = ReadRunReport(directory);
        var summary = report.RootElement.GetProperty("summary");
        var segment = report.RootElement.GetProperty("recentStall");
        Require(summary.GetProperty("confirmedTransitions").GetInt32() == 9 + transmutationClicks &&
                summary.GetProperty("emptyCopies").GetInt32() == 1 &&
                summary.GetProperty("supplementClicksSent").GetInt32() == 1 &&
                summary.GetProperty("unchangedWindows").GetInt32() == 2 &&
                segment.GetProperty("firstClickNumber").GetInt32() == 10 + transmutationClicks &&
                segment.GetProperty("rechecks")[0].GetProperty("outcome").GetString() == "Accepted",
            "第 3 个零条结果在补点前晚到，须归原击，软停窗口单独记账");
    }

    public static void ScouringRechecksMagicZeroBaseline(string directory)
    {
        var zero = MagicZero("重铸前");
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count switch
        {
            <= 1 => zero, 2 => Item("普通"), _ => Item("稀有", "+51 最大生命"),
        };
        var message = Run(Rules(CraftMode.AltAug, "最大生命"), environment, mode2ScourAlch: true, expectSuccess: false);
        Require(message.StartsWith("匹配成功", StringComparison.Ordinal) &&
                environment.Clicks.SequenceEqual([(25, true), (25, true), (25, false)]) &&
                environment.Selections.SequenceEqual([25, 25]),
            $"Magic/0 同文可复查，重铸后必须是 Normal/0 才点金，实际：{message}");
        using var report = ReadRunReport(directory);
        Require(report.RootElement.GetProperty("summary").GetProperty("confirmedTransitions").GetInt32() == 2 &&
                report.RootElement.GetProperty("recentStall").GetProperty("rechecks")[0].GetProperty("outcome").GetString() == "Unchanged",
            "重铸复查只确认基线，补点后的真实变化独立确认");
    }

    public static void FracturedAlterationClosesWindowEarlyButKeepsTenWindowStop(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => CraftLoopChecks.FracturedAmulet;
        var rules = Rules(CraftMode.Single, "最大生命");
        rules.SingleCurrency = Currency.Alteration;
        var message = Run(rules, environment, expectSuccess: false);
        Require(message.Contains("连续 10 次点击均未观察到物品变化", StringComparison.Ordinal) &&
                environment.Clicks.Count == 10 && environment.CopyShortcuts.Count <= 40,
            $"破碎改造同文应提前收窗，但仍按 10 窗停止；实际：{message}，点击 {environment.Clicks.Count}，复制 {environment.CopyShortcuts.Count}");
        using var report = ReadRunReport(directory);
        var windows = report.RootElement.GetProperty("recentStall").GetProperty("windows");
        Console.WriteLine($"INFO 破碎同文快速判定: {environment.Clicks.Count} 击 / {environment.CopyShortcuts.Count} 次复制 / {windows.GetArrayLength()} 个窗口");
        Require(windows.GetArrayLength() == 10 &&
                windows.EnumerateArray().All(window =>
                    window.GetProperty("stopTrigger").GetString() == "LegalUnchanged" &&
                    window.GetProperty("same").GetInt32() == 2),
            "每个合法同文窗应在第二次相同复制后收窗");
    }

    public static void FracturedAlterationRecheckAcceptsLateChange(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        var changed = CraftLoopChecks.FracturedAmulet.Replace("+62(60-64) 最大魔力",
            "+62(60-64) 最大魔力\n{ 前缀属性 \"测试\" (等阶: 1) }\n+10 力量", StringComparison.Ordinal);
        var reads = 0;
        environment.CopyReply = (_, _) => ++reads <= 3 ? CraftLoopChecks.FracturedAmulet : changed;
        var rules = Rules(CraftMode.Single, "力量");
        rules.SingleCurrency = Currency.Alteration;
        var message = Run(rules, environment);
        Require(message.StartsWith("匹配成功", StringComparison.Ordinal) && environment.Clicks.Count == 1 && reads <= 6,
            $"同文收窗后补点前复查应接住晚到变化；实际：{message}，点击 {environment.Clicks.Count}，读取 {reads}");
    }

    public static void Mode1FracturedAlterationStopsAfterThreeZeroResults(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count switch
        {
            0 => CraftLoopChecks.FracturedAmulet,
            <= 3 => MagicZero("改造" + environment.Clicks.Count),
            _ => throw new InvalidOperationException("多点了一次"),
        };
        var rules = Rules(CraftMode.Single, "最大生命");
        rules.SingleCurrency = Currency.Alteration;
        var message = Run(rules, environment, expectSuccess: false);
        Require(message.Contains("连续 3 次改造后的文本有变化，但没认出词缀", StringComparison.Ordinal) &&
                environment.Clicks.Count == 3,
            $"Mode1 破碎改造读不到词缀时应在第 3 次停止，实际：{message}，点击 {environment.Clicks.Count}");
    }

    public static void MagicZeroKeepsStrictCurrencyGates(string directory)
    {
        var normal = Item("普通");
        var oneAffix = Item("魔法", "+51 最大生命");
        var magic = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var threeAffixes = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var rare = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量", "+8 智慧");
        var legendary = Item("传奇");
        var cases = new (string Name, CraftMode Mode, bool ScourAlch, string[] Copies, int[] Selections, string[] MessagePoints)[]
        {
            ("改造启动稀有度", CraftMode.AltAug, false, [normal], [], ["改造＋增幅", "仅适用于魔法物品"]),
            ("重铸启动稀有度", CraftMode.AltAug, true, [legendary], [], ["重铸＋点金", "仅适用于普通、魔法及稀有物品"]),
            ("富豪启动稀有度", CraftMode.AltAugRegal, false, [legendary], [], ["改造＋增幅＋富豪", "仅适用于普通、魔法及稀有物品"]),
            ("启动污染", CraftMode.AltAug, false, [MagicZero("启动") + "\n已污染"], [], ["已污染", "无法重塑词缀"]),
            ("改造稀有度", CraftMode.AltAug, false, [magic, rare], [20], ["改造石后应读到魔法物品，实际为稀有", "核对物品与通货"]),
            ("改造污染", CraftMode.AltAug, false, [magic, MagicZero("改造") + "\n已污染"], [20], ["已污染", "无法重塑词缀"]),
            ("改造超过两条", CraftMode.AltAug, false, [magic, Item("魔法", "+51 最大生命", "+5 力量", "+8 智慧")], [20],
                ["改造后识别到 3 条显式词缀", "超出本玩法支持的 2 条", "按 Ctrl+C 反馈完整文本"]),
            ("增幅稀有度", CraftMode.AltAug, false, [magic, oneAffix, rare], [20], ["增幅石后应读到魔法物品，实际为稀有", "核对物品与通货"]),
            ("增幅仍一条", CraftMode.AltAug, false, [magic, oneAffix, Item("魔法", "+52 最大生命")], [20],
                ["增幅石前后识别到 1/1 条显式词缀", "从 1 条增至 2 条", "核对物品与通货"]),
            ("蜕变稀有度", CraftMode.AltAugRegal, false, [normal, normal + "品质: +5%"], [60], ["蜕变石后应读到魔法物品，实际为普通", "核对物品与通货"]),
            ("蜕变污染", CraftMode.AltAugRegal, false, [normal, MagicZero("蜕变") + "\n已污染"], [60], ["已污染", "无法重塑词缀"]),
            ("重铸稀有度", CraftMode.AltAug, true, [magic, rare], [25], ["重铸石后应读到普通物品，实际为稀有", "核对物品与通货"]),
            ("重铸留词缀", CraftMode.AltAug, true, [magic, Item("普通", "+7 力量")], [25], ["重铸石前后识别到 2/1 条显式词缀", "预期为 0 条", "核对物品与通货"]),
            ("点金稀有度", CraftMode.AltAug, true, [normal, magic], [25], ["点金石后应读到稀有物品，实际为魔法", "核对物品与通货"]),
            ("点金零词缀", CraftMode.AltAug, true, [normal, Item("稀有")], [25], ["点金石前后识别到 0/0 条显式词缀", "预期非 0 条", "核对物品与通货"]),
            ("富豪稀有度", CraftMode.AltAugRegal, false, [normal, magic, oneAffix], [60, 40], ["富豪石后应读到稀有物品，实际为魔法", "核对物品与通货"]),
            ("富豪加两条", CraftMode.AltAugRegal, false, [normal, magic, rare], [60, 40], ["富豪石前后识别到 2/4 条显式词缀", "预期增加 1 条", "核对物品与通货"]),
            ("崇高稀有度", CraftMode.AltAugRegal, false, [normal, magic, threeAffixes, magic], [60, 40, 70],
                ["崇高石后应读到稀有物品，实际为魔法", "核对物品与通货"]),
        };
        foreach (var (name, mode, scourAlch, copies, selections, messagePoints) in cases)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            environment.CopyReply = (_, _) => copies[Math.Min(environment.Clicks.Count, copies.Length - 1)];
            var useExalt = name == "崇高稀有度";
            var rules = useExalt ? Rules(mode, "最大生命", "冰霜抗性", "移动速度") : Rules(mode, "最大生命");
            var message = Run(rules, environment, useExalt, expectSuccess: false, mode2ScourAlch: scourAlch, exhaustionThreshold: 1);
            Require(messagePoints.All(point => message.Contains(point, StringComparison.Ordinal)) && environment.Selections.SequenceEqual(selections) &&
                    environment.Clicks.Count == copies.Length - 1 && !environment.IsShiftHeld,
                $"{name} 必须保留原稀有度、污染或数量门禁与点击次数，实际：{message}");
        }
    }

    public static void RecoveryRecheckPreventsAnExtraClick(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var hit = Item("魔法", "+51 最大生命");
        var failures = new List<string>();
        Check("late", baseline, hit, ["匹配成功"], "TransitionAccepted", "Accepted");
        Check("already-hit", hit, hit, ["匹配成功"], "ExistingMatch", null);
        Check("old-sequence", baseline, hit, ["复查时未读到新复制的物品信息", "检查复制快捷键是否冲突"],
            "RecheckFailed", "NoFreshText", keepSequence: true);
        Check("empty", baseline, null, ["复查时未读到新复制的物品信息", "检查复制快捷键是否冲突"], "RecheckFailed", "NoFreshText");
        var rare = Item("稀有", "+9 最大魔力");
        Check("headerless", rare, Item("稀有") + "+51 最大生命",
            ["复查时，复制文本里没有词缀标题", "可能是客户端打了修改物品文本的补丁"], "RecheckFailed", "IncompatibleItem",
            reasonCode: "MissingAdvancedAffixHeaders");
        Check("unrecognized", rare, Item("稀有") + "{ 基底属性 }\n+51 最大生命\n" + new string('词', 900),
            ["复查时，属性标题里认不出前缀或后缀", "可能是客户端打了修改物品文本的补丁"], "RecheckFailed", "IncompatibleItem",
            reasonCode: "NoRecognizedExplicitAffixHeaders");
        Check("corrupted", baseline, hit + "\n--------\n已污染", ["已污染", "无法重塑词缀"], "RecheckFailed", "IncompatibleItem", reasonCode: "Corrupted");
        Check("wrong-rarity", baseline, Item("稀有", "+51 最大生命"), ["改造石仅适用于魔法物品", "当前为稀有物品"],
            "RecheckFailed", "IncompatibleItem", reasonCode: "RarityMismatch");
        Check("wrong-alteration-transition", baseline, Item("稀有", "+51 最大生命"),
            ["改造石后应读到魔法物品，实际为稀有", "核对物品与通货"],
            "RecheckFailed", "IncompatibleItem", reasonCode: "RarityMismatch", mode: CraftMode.AltAug);
        Require(failures.Count == 0, string.Join(" | ", failures));

        void Check(string name, string start, string? atRecheck, string[] expected, string stopTrigger,
            string? recheckOutcome, bool keepSequence = false, string? reasonCode = null, CraftMode mode = CraftMode.Single)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            environment.CopyReply = (_, _) =>
            {
                if (environment.Selections.Count < 2) return start;
                environment.KeepCopySequence = keepSequence;
                return atRecheck;
            };
            var rules = Rules(mode, "最大生命");
            if (name is "headerless" or "unrecognized") rules.SingleCurrency = Currency.Chaos;
            var result = Run(rules, environment, expectSuccess: false);
            if (environment.Clicks.Count != 1 || environment.Selections.Count != (name == "already-hit" ? 1 : 2) ||
                !expected.All(point => result.Contains(point, StringComparison.Ordinal)))
                failures.Add($"{name} → {result}，实际 {environment.Clicks.Count} 击、{environment.Selections.Count} 次选币");

            using var report = ReadRunReport(environment.DataDirectory);
            var segment = report.RootElement.GetProperty("recentStall");
            var summary = report.RootElement.GetProperty("summary");
            var rechecks = segment.GetProperty("rechecks");
            Require(segment.GetProperty("stopTrigger").GetString() == stopTrigger &&
                    summary.GetProperty("confirmedTransitions").GetInt32() == (name == "late" ? 1 : 0) &&
                    summary.GetProperty("supplementClicksSent").GetInt32() == 0 &&
                    rechecks.GetArrayLength() == (recheckOutcome is null ? 0 : 1), $"{name} 复查报告有误。实际 {segment}");
            if (recheckOutcome is null) return;
            var recheck = rechecks[0];
            Require(recheck.GetProperty("outcome").GetString() == recheckOutcome &&
                    recheck.GetProperty("reasonCode").GetString() == reasonCode, $"{name} 复查原因有误。实际 {recheck}");
            if (name == "unrecognized")
            {
                var evidence = recheck.GetProperty("itemText").GetString()!;
                Require(Encoding.UTF8.GetByteCount(evidence) is > 2044 and <= 2048 && atRecheck!.StartsWith(evidence, StringComparison.Ordinal) &&
                        report.RootElement.GetProperty("recentItemStates")[0].GetProperty("afterText").ValueKind == JsonValueKind.Null,
                    "A/B 失败原文限 UTF-8 2 KiB，只能留在证据字段");
            }
        }
    }

    public static void StopAtRecoveryNoticeQueuesNoInput(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        foreach (var lostForeground in new[] { false, true })
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, lostForeground ? "foreground" : "stopped"))
            {
                CopyReply = (_, _) => baseline,
            };
            var result = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: false,
                configure: engine => engine.StatusUpdated += status =>
                {
                    if (!status.Text.Contains("未观察到变化，正在", StringComparison.Ordinal)) return;
                    if (lostForeground) environment.TargetInForeground = false;
                    else engine.Stop();
                });
            Require(environment.Clicks.Count == 1 && environment.Selections.Count == 1 && !environment.IsShiftHeld &&
                    (lostForeground ? result.Contains("前台", StringComparison.Ordinal) : result == "已停止"),
                $"{(lostForeground ? "切出窗口" : "手动停止")} 后不得准备补点，实际 {result}");
            using var report = ReadRunReport(environment.DataDirectory);
            Require(report.RootElement.GetProperty("recentStall").GetProperty("stopTrigger").GetString() ==
                    (lostForeground ? "ForegroundLost" : "Cancelled"), "终停应区分失焦和手动停止");
        }
    }

    public static void RecoverySendBoundaryStopsOnF6OrWindowChange(string directory)
    {
        var initial = Item("魔法", "+9 最大魔力");
        var altered = Item("魔法", "+51 最大生命");
        foreach (var boundary in new[] { "right", "shift", "copy", "left" })
        {
            foreach (var interruption in new[] { "F6", "window" })
            {
                var environment = new CraftTestEnvironment(Path.Combine(directory, boundary + "-" + interruption));
                environment.CopyReply = (_, _) => environment.Clicks.Count == 0 ? initial : altered;
                var stoppedKey = 0;
                var attempted = false;
                var sentAtInterruption = 0;
                var errorCount = 0;
                environment.KeyIsDown = vk => vk == KeyCode.Parse("F6") && Volatile.Read(ref stoppedKey) != 0;
                environment.BeforeSend = (action, recovery, token) =>
                {
                    if (!recovery || action != boundary || attempted) return Task.CompletedTask;
                    attempted = true;
                    sentAtInterruption = environment.SentActions.Count;
                    if (interruption == "F6")
                    {
                        Volatile.Write(ref stoppedKey, 1);
                        return Task.Delay(Timeout.Infinite, token);
                    }
                    // Same process name and a different handle, with a separate PID change at the copy boundary.
                    if (boundary == "copy") environment.ForegroundPid++;
                    else environment.ForegroundHandle++;
                    return Task.CompletedTask;
                };
                var result = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), environment, expectSuccess: false,
                    expectedUseCount: 2, onError: () => errorCount++, configure: engine => engine.SetStopKey("F6"));
                using var report = ReadRunReport(environment.DataDirectory);
                var segment = report.RootElement.GetProperty("recentStall");
                var summary = report.RootElement.GetProperty("summary");
                Require(attempted && environment.SentActions.Count == sentAtInterruption && !environment.IsShiftHeld &&
                        environment.AltHolds == environment.AltReleases && environment.MouseReleases == environment.Clicks.Count + environment.Selections.Count &&
                        summary.GetProperty("supplementClicksSent").GetInt32() == 0 &&
                        summary.GetProperty("reselectionAttempts").GetInt32() == 1 &&
                        summary.GetProperty("reselectionsCompleted").GetInt32() == (boundary is "copy" or "left" ? 1 : 0),
                    $"{interruption} 发生在 {boundary} 准备完成前后时，已经按下的输入须释放，准备中的输入须取消");
                var wasF6 = interruption == "F6";
                Require(wasF6 ? result == "已停止" && errorCount == 0 && segment.GetProperty("stopTrigger").GetString() == "Cancelled"
                              : result.Contains("原游戏窗口仍在前台", StringComparison.Ordinal) &&
                                result.Contains("重新启动任务", StringComparison.Ordinal) && errorCount == 1 &&
                                segment.GetProperty("stopTrigger").GetString() == "ForegroundLost",
                    $"{boundary}/{interruption} 应报告真实终点，实际 {result}");
            }
        }

        var afterPress = new CraftTestEnvironment(Path.Combine(directory, "left-down"));
        afterPress.CopyReply = (_, _) => afterPress.Clicks.Count == 0 ? initial : altered;
        var stopped = Run(Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), afterPress, expectSuccess: false, expectedUseCount: 3,
            configure: engine => afterPress.AfterSend = (action, recovery) =>
            {
                if (action == "left" && recovery) engine.Stop();
            });
        using var afterPressReport = ReadRunReport(afterPress.DataDirectory);
        var afterPressSegment = afterPressReport.RootElement.GetProperty("recentStall");
        Require(stopped == "已停止" && !afterPress.IsShiftHeld && afterPress.AltHolds == afterPress.AltReleases &&
                afterPress.MouseReleases == afterPress.Clicks.Count + afterPress.Selections.Count &&
                afterPressReport.RootElement.GetProperty("summary").GetProperty("supplementClicksSent").GetInt32() == 1 &&
                afterPressSegment.GetProperty("windows")[1].GetProperty("stopTrigger").GetString() == "Cancelled",
            "左键按下后才停止时，应计入已经送出的补点，Alt、Shift、鼠标均完成释放");
    }

    public static void OriginalWindowPauseDoesNotAllowSupplement(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var hit = Item("魔法", "+51 最大生命");
        foreach (var lateTransition in new[] { false, true })
        {
            var path = Path.Combine(directory, lateTransition ? "late" : "same");
            var environment = new CraftTestEnvironment(path);
            var observations = 0;
            environment.ResumeForeground = () => environment.TargetInForeground = true;
            environment.CopyReply = (_, _) =>
            {
                if (environment.Clicks.Count == 0) return baseline;
                if (++observations == 1) environment.TargetInForeground = false;
                return lateTransition && observations >= 2 ? hit : baseline;
            };
            var result = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: lateTransition, expectedUseCount: 1);
            Require(environment.ForegroundWaits == 1 && environment.Selections.SequenceEqual([20, 20]) &&
                    (lateTransition ? result.StartsWith("匹配成功", StringComparison.Ordinal) : result.Contains("前台", StringComparison.Ordinal)),
                "原观察窗记录过失焦后仍可接纳合格变化，同文则停止且不补点");
            if (!lateTransition)
            {
                using var report = ReadRunReport(path);
                Require(report.RootElement.GetProperty("recentStall").GetProperty("stopTrigger").GetString() == "ForegroundLost",
                    "原观察窗失焦并返回的记录不可清除");
            }
        }

        var duringCopy = new CraftTestEnvironment(Path.Combine(directory, "during-copy")) { CopyReply = (_, _) => baseline };
        duringCopy.BeforeSend = (action, _, _) =>
        {
            if (action == "copy" && duringCopy.CopyShortcuts.Count == 2) duringCopy.TargetInForeground = false;
            return Task.CompletedTask;
        };
        Run(Rules(CraftMode.Single, "最大生命"), duringCopy, expectSuccess: false, expectedUseCount: 1);
        using var interrupted = ReadRunReport(duringCopy.DataDirectory);
        var failedWindow = interrupted.RootElement.GetProperty("recentStall").GetProperty("windows")[0];
        Require(failedWindow.GetProperty("stopTrigger").GetString() == "ForegroundLost" && failedWindow.GetProperty("same").GetInt32() == 1 &&
                Directory.GetFiles(Path.Combine(duringCopy.DataDirectory, "diag"), "*.json").Length == 1 &&
                duringCopy.CopyShortcuts.Count == 2 && !duringCopy.IsShiftHeld,
            "第一份新同文后在真实复制发送边界失焦应保存诊断并跳过复查输入");
    }

    public static void ExaltRecheckRejectsTwoAddedAffixes(string directory)
    {
        var magic = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var rare = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var extra = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量", "+12 智慧", "+10% 移动速度");
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count switch
        {
            0 => Item("普通"), 1 => magic, 2 => rare, _ => environment.Selections.Count == 4 ? extra : rare,
        };
        var result = Run(Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"), environment,
            expectSuccess: false, useExalt: true, expectedUseCount: 3);
        using var report = ReadRunReport(directory);
        var recheck = report.RootElement.GetProperty("recentStall").GetProperty("rechecks")[0];
        Require(result.Contains("崇高石前后识别到 3/5 条显式词缀", StringComparison.Ordinal) &&
                result.Contains("预期增加 1 条", StringComparison.Ordinal) && result.Contains("核对物品与通货", StringComparison.Ordinal) &&
                recheck.GetProperty("reasonCode").GetString() == "AffixCountMismatch" &&
                environment.Clicks.SequenceEqual([(60, false), (40, false), (70, false)]) &&
                report.RootElement.GetProperty("summary").GetProperty("confirmedTransitions").GetInt32() == 2,
            "崇高复查加两条，即使满足目标也须按原 +1 门禁停机");
    }

    public static void OneFreshSameCopyDoesNotQualify(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var environment = new CraftTestEnvironment(directory);
        var calls = 0;
        environment.CopyReply = (_, _) => ++calls <= 2 ? baseline : null;
        var stopped = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: false, expectedUseCount: 1);
        using var report = ReadRunReport(directory);
        var segment = report.RootElement.GetProperty("recentStall");
        var window = segment.GetProperty("windows")[0];
        Require(stopped.Contains("只读到 1 份有效物品文本", StringComparison.Ordinal) && stopped.Contains("与点击前相同", StringComparison.Ordinal) &&
                stopped.Contains("检查复制快捷键是否冲突", StringComparison.Ordinal) && environment.Selections.SequenceEqual([20]) &&
                report.RootElement.GetProperty("summary").GetProperty("unchangedWindows").GetInt32() == 0 &&
                window.GetProperty("same").GetInt32() == 1 && window.GetProperty("empty").GetInt32() > 0 &&
                window.GetProperty("stopTrigger").GetString() == "ObservationBudget" &&
                Directory.GetFiles(Path.Combine(directory, "diag"), "*.json").Length == 1,
            "一份新写入同文只满足诊断条件，还不足以恢复或补点");
    }

    public static void FirstReadAndReportWriteFailureKeepActionCounts(string directory)
    {
        var occupied = Path.Combine(directory, "文件占用报告路径");
        File.WriteAllText(occupied, "原内容");
        foreach (var path in new[] { directory, occupied })
        {
            var baseline = Item("魔法", "+9 最大魔力");
            var hit = Item("魔法", "+51 最大生命", "Corrupted Blood cannot be inflicted on you");
            var environment = new CraftTestEnvironment(path);
            environment.CopyReply = (_, _) => environment.Clicks.Count == 0 ? baseline : hit;
            Run(Rules(CraftMode.Single, "最大生命"), environment);
            Require(environment.Selections.SequenceEqual([20]) && environment.Clicks.SequenceEqual([(20, false)]) &&
                    environment.CopyPositions.SequenceEqual([(100, 100), (100, 100)]) &&
                    environment.CopyShortcuts.SequenceEqual([(true, false), (true, false)]) &&
                    environment.CopyTimings.SequenceEqual([(20, 10), (20, 10)]) && environment.CopyMovementWaits.SequenceEqual([10, 10]) &&
                    environment.SentActions.SequenceEqual(["right", "shift", "copy", "left", "copy"]) &&
                    environment.ShiftHolds == 1 && environment.ShiftReleases == 1,
                "首读确认只选币一次、点击一次、读取基线与结果各一次，写入失败仍正确收尾");
            if (path == occupied)
                Require(environment.LogMessages.Any(log => log.Contains("报告未保存", StringComparison.Ordinal)) &&
                        File.ReadAllText(occupied) == "原内容", "报告保存失败须保留原文件和成功结果");
            else
            {
                using var report = ReadRunReport(path);
                Require(report.RootElement.GetProperty("recentStall").ValueKind == JsonValueKind.Null &&
                        !Directory.Exists(Path.Combine(path, "diag")), "正常首读确认不写异常记录或独立诊断");
            }
        }

        var harvestPath = Path.Combine(directory, "harvest-first");
        var harvest = new CraftTestEnvironment(harvestPath) { CopyReply = (_, _) => Item("稀有", "+51 最大生命") };
        Run(Rules(CraftMode.Harvest, "最大生命"), harvest, expectedUseCount: 1);
        using var harvestReport = ReadRunReport(harvestPath);
        Require(harvest.SentActions.SequenceEqual(["left", "copy"]) && harvest.CopyPositions.SequenceEqual([(200, 200)]) &&
                harvest.SequenceChecks.All(checkedSequence => !checkedSequence) &&
                harvestReport.RootElement.GetProperty("summary").GetProperty("confirmedTransitions").GetInt32() == 0 &&
                harvestReport.RootElement.GetProperty("recentItemStates")[0].GetProperty("beforeText").ValueKind == JsonValueKind.Null,
            "庄园首击零预读、首读建立基线并立即匹配，读取保持原快捷键路径");
    }

    public static void SingleStartupRejectsInapplicableCurrencyWithoutClick(string directory)
    {
        foreach (var (name, item, actual) in new[]
                 {
                     ("rare", Item("稀有", "+9 最大魔力", "+8 力量", "+7 敏捷"), "稀有"),
                     ("normal", Item("普通"), "普通"),
                 })
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name)) { CopyReply = (_, _) => item };
            var rules = Rules(CraftMode.Single, "最大生命");
            rules.SingleCurrency = Currency.Alteration;
            var message = Run(rules, environment, expectSuccess: false, expectedUseCount: 0);
            Require(environment.Clicks.Count == 0 && environment.Selections.Count == 1 &&
                    environment.ShiftHolds == 1 && environment.ShiftReleases == 1 &&
                    message.Contains("改造石仅适用于魔法物品", StringComparison.Ordinal) &&
                    message.Contains($"当前为{actual}物品", StringComparison.Ordinal),
                $"{name} 应在启动时零点击停止并说明稀有度不适用，实际 clicks={environment.Clicks.Count}, sel={environment.Selections.Count}, hold={environment.ShiftHolds}, rel={environment.ShiftReleases}, msg={message}");
        }
    }

    private static JsonDocument ReadRunReport(string directory)
        => JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(Path.Combine(directory, "craft-runs"), "run-*.json").Single()));
}
