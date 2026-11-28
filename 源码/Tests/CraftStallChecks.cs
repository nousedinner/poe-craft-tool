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
        Require(result.StartsWith("匹配成功!", StringComparison.Ordinal) && reads == 11 &&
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
        Require(result.StartsWith("匹配成功!", StringComparison.Ordinal) && reads == 11 &&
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
            environment.CopyReply = (_, _) =>
            {
                var clicks = environment.Clicks.Count + environment.BenchClicks.Count;
                if (clicks == stalledClick) return ++copiesOnStall == 2 ? null : before;
                var index = clicks - (clicks > stalledClick ? 2 : 1);
                if (index < 0) return initial;
                return index < steps.Length ? steps[index].After : throw new InvalidOperationException("多点了一次");
            };
            var result = Run(rules, environment, expectSuccess: false, useExalt: exalt, mode2ScourAlch: scourAlch,
                configure: engine => engine.StatusUpdated += status =>
                {
                    if (status.Text.Contains("未观察到变化，正在", StringComparison.Ordinal)) notices++;
                });
            var harvest = rules.Mode == CraftMode.Harvest;
            var expectedClicks = steps.Select(step => (step.Position, step.Paired)).ToList();
            expectedClicks.Insert(stallAt, expectedClicks[stallAt]);
            var expectedSelections = selections.ToList();
            if (!harvest) expectedSelections.Insert(selectedIndex, expectedSelections[selectedIndex]);
            if (!result.StartsWith("匹配成功!", StringComparison.Ordinal) || notices != 1 ||
                !environment.Selections.SequenceEqual(expectedSelections) ||
                !(harvest ? environment.BenchClicks.SequenceEqual(Enumerable.Repeat((300, 300), expectedClicks.Count)) &&
                             environment.CopyPositions.All(point => point == (200, 200))
                          : environment.Clicks.SequenceEqual(expectedClicks)))
                failures.Add($"{name} → {result}，恢复提示 {notices} 次，选币 {string.Join(',', environment.Selections)}");
        }
    }

    public static void ConstantTextStopsOnTheTwentiethWindow(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var environment = new CraftTestEnvironment(directory) { CopyReply = (_, _) => baseline };
        var result = Run(Rules(CraftMode.Single, "最大生命"), environment, expectSuccess: false);
        Require(environment.Clicks.Count == 20 && environment.Selections.Count == 2 &&
                result.Contains("连续 20 次点击均未观察到物品变化", StringComparison.Ordinal),
            $"应停在第 20 个窗口，实际 {environment.Clicks.Count} 击，{result}");
    }

    public static void RecoveryRecheckPreventsAnExtraClick(string directory)
    {
        var baseline = Item("魔法", "+9 最大魔力");
        var hit = Item("魔法", "+51 最大生命");
        var failures = new List<string>();
        Check("late", baseline, hit, "匹配成功!");
        Check("already-hit", hit, hit, "匹配成功!");
        Check("old-sequence", baseline, hit, "复查", keepSequence: true);
        Check("empty", baseline, null, "复查");
        Check("headerless", baseline, Item("魔法") + "+51 最大生命", "未获取到高级词缀头");
        Check("unrecognized", baseline, Item("魔法") + "{ 基底属性 }\n+51 最大生命", "有属性头但未识别");
        Require(failures.Count == 0, string.Join(" | ", failures));

        void Check(string name, string start, string? atRecheck, string expected, bool keepSequence = false)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            environment.CopyReply = (_, _) =>
            {
                if (environment.Selections.Count < 2) return start;
                environment.KeepCopySequence = keepSequence;
                return atRecheck;
            };
            var result = Run(Rules(name is "headerless" or "unrecognized" ? CraftMode.AltAug : CraftMode.Single,
                "最大生命"), environment, expectSuccess: false);
            if (environment.Clicks.Count != 1 || environment.Selections.Count != (name == "already-hit" ? 1 : 2) ||
                !result.Contains(expected, StringComparison.Ordinal))
                failures.Add($"{name} → {result}，实际 {environment.Clicks.Count} 击、{environment.Selections.Count} 次选币");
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
        }
    }

    public static void FirstReadAndReportWriteFailureKeepActionCounts(string directory)
    {
        var occupied = Path.Combine(directory, "文件占用报告路径");
        File.WriteAllText(occupied, "原内容");
        foreach (var path in new[] { directory, occupied })
        {
            var baseline = Item("魔法", "+9 最大魔力");
            var hit = Item("魔法", "+51 最大生命");
            var environment = new CraftTestEnvironment(path);
            environment.CopyReply = (_, _) => environment.Clicks.Count == 0 ? baseline : hit;
            Run(Rules(CraftMode.Single, "最大生命"), environment);
            Require(environment.Selections.SequenceEqual([20]) && environment.Clicks.SequenceEqual([(20, false)]) &&
                    environment.CopyPositions.SequenceEqual([(100, 100), (100, 100)]) &&
                    environment.CopyShortcuts.SequenceEqual([(true, false), (true, false)]) &&
                    environment.ShiftHolds == 1 && environment.ShiftReleases == 1,
                "首读确认只选币一次、点击一次、读取基线与结果各一次，写入失败仍正确收尾");
            if (path == occupied)
                Require(environment.LogMessages.Any(log => log.Contains("报告未保存", StringComparison.Ordinal)) &&
                        File.ReadAllText(occupied) == "原内容", "报告保存失败须保留原文件和成功结果");
        }
    }
}
