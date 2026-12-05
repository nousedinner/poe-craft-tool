using System.Text.Json;
using System.Windows;
using ShiKe.Tools.Craft;

internal static class MapFlowChecks
{
    private const string Nightmare = "只能使用混沌石、瓦尔宝珠、雾魇宝珠和钉子修改";
    private static readonly Dictionary<string, Point> Coordinates = new()
    {
        [CraftSlot.Item] = new(100, 100), [Currency.Alchemy] = new(25, 20),
        [Currency.Scouring] = new(50, 20), [Currency.Chaos] = new(80, 20), [Currency.Exalted] = new(70, 20),
    };

    public static void MapStartupStopsInOrderWithoutSelectingOrClicking(string directory)
    {
        var cases = new[]
        {
            ("非地图", MapGoalChecks.MapText("稀有", 4, extra: "已腐化\n未鉴定", itemClass: "手套"), "请放入地图"),
            ("已腐化", Map("稀有", 4, extra: "已腐化\n未鉴定"), "地图已腐化，无法修改"),
            ("已污染", Map("稀有", 4, extra: "已污染"), "地图已腐化，无法修改"),
            ("Corrupted", Map("稀有", 4, extra: "Corrupted"), "地图已腐化，无法修改"),
            ("未鉴定", Map("魔法", 2, extra: "未鉴定\n" + Nightmare), "请先鉴定地图"),
            ("Unidentified", Map("稀有", 4, extra: "Unidentified"), "请先鉴定地图"),
            ("魔法", Map("魔法", 2, extra: Nightmare), "仅适用于普通及稀有地图"),
            ("传奇", Map("传奇", 6, extra: Nightmare), "仅适用于普通及稀有地图"),
            ("未知稀有度", Map("未知", 0), "仅适用于普通及稀有地图"),
        };
        foreach (var (name, text, message) in cases)
        foreach (var strategy in Enum.GetValues<MapStrategy>())
            Run(directory, "启动-" + name + "-" + strategy, Rules(strategy), [text], [], error: message,
                expectedFallbackReads: name == "未知稀有度" ? [0] : []);
    }

    public static void MapNightmareRejectsAlchAndNormalChaosAtStartup(string directory)
    {
        foreach (var rarity in new[] { "普通", "稀有" })
            Run(directory, "梦魇点金-" + rarity, Rules(), [Map(rarity, rarity == "普通" ? 0 : 4, extra: Nightmare)], [],
                error: "该地图只能使用混沌石修改，请切换策略", expectedFallbackReads: rarity == "普通" ? [0] : []);
        Run(directory, "梦魇白图混沌", Rules(MapStrategy.ChaosExalt), [Map("普通", 0, extra: Nightmare)], [],
            error: "该地图只能使用混沌石修改，请切换策略", expectedFallbackReads: [0]);
    }

    public static void MapReadFailuresExplainTheFieldAndStopFurtherInput(string directory)
    {
        var map = Map("稀有", 4);
        Run(directory, "地图类别字段缺失", Rules(), [map.Replace("物品类别: 地图", "物品类别:")], [],
            error: "无法识别地图类别");
        Run(directory, "地图词缀头缺失", Rules(), [Map("稀有", 0)], [],
            error: "无法识别显式词缀", expectedFallbackReads: [0]);
        Run(directory, "地图属性数值损坏", Rules(), [Map("稀有", 4, extra: "物品數量：未知")], [],
            error: "无法识别「物品數量」的数值");
        Run(directory, "地图通货限制损坏", Rules(), [Map("稀有", 4, extra: "Modifiable only with unknown currency")], [],
            error: "无法确认可用通货");
        Run(directory, "洗图途中读到装备", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4, 80), map.Replace("物品类别: 地图", "物品種類: 手套")], [Currency.Chaos],
            error: "读到的物品类别为「手套」");
    }

    public static void TraditionalDecoratedFullMapUsesSharedAffixCounts(string directory)
    {
        var fullMap = Map("稀有", 6).Replace("物品类别: 地图", "物品種類：地圖", StringComparison.Ordinal)
            .Replace("更多通货", "更多通貨", StringComparison.Ordinal)
            .Replace("前缀属性", "▲ 前綴詞綴", StringComparison.Ordinal)
            .Replace("后缀属性", "▽ 後綴詞綴", StringComparison.Ordinal);
        Run(directory, "繁体带符号满词缀地图", Rules(), [fullMap], []);
    }

    public static void MapAlchWhiteFillsTwoExalts(string directory)
        => Run(directory, "A-白图补满", Rules(),
            [Map("普通", 0), Map("稀有", 4), Map("稀有", 5), Map("稀有", 6)],
            [Currency.Alchemy, Currency.Exalted, Currency.Exalted], expectedFallbackReads: [0]);

    public static void MapAlchMissUsesOnlyScourAndAlch(string directory)
        => Run(directory, "A-点金未达标", Rules(),
            [Map("普通", 0), Map("稀有", 4, 30), Map("普通", 0), Map("稀有", 6)],
            [Currency.Alchemy, Currency.Scouring, Currency.Alchemy], expectedFallbackReads: [0, 2]);

    public static void MapAlchFirstExaltBreakRollsBack(string directory)
    {
        var rules = Rules();
        rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "反射" });
        Run(directory, "A-首次崇高破坏目标", rules,
            [Map("稀有", 4), Map("稀有", 5, extra: "反射"), Map("普通", 0), Map("稀有", 6)],
            [Currency.Exalted, Currency.Scouring, Currency.Alchemy], expectedFallbackReads: [2]);
    }

    public static void MapAlchSecondExaltBreakRollsBack(string directory)
        => Run(directory, "A-第二次崇高破坏目标", Rules(),
            [Map("稀有", 4), Map("稀有", 5), Map("稀有", 6, 30), Map("普通", 0), Map("稀有", 6)],
            [Currency.Exalted, Currency.Exalted, Currency.Scouring, Currency.Alchemy], expectedFallbackReads: [3]);

    public static void MapFullMapsSkipExaltForBothStrategies(string directory)
    {
        foreach (var strategy in Enum.GetValues<MapStrategy>())
            Run(directory, "满6条-" + strategy, Rules(strategy), [Map("稀有", 6)], []);
    }

    public static void MapExaltConfirmsAnAddedRareOnlySuffix(string directory)
    {
        var sixAffixes = ItemParsingChecks.ReadMapFixtureText("rare-only-t16-ghorr");
        var suffixStart = sixAffixes.IndexOf("{ 仅限稀有", StringComparison.Ordinal);
        var nextSection = sixAffixes.IndexOf("--------", suffixStart, StringComparison.Ordinal);
        var fiveAffixes = sixAffixes.Remove(suffixStart, nextSection - suffixStart);

        foreach (var strategy in Enum.GetValues<MapStrategy>())
            Run(directory, "新增特殊后缀-" + strategy, Rules(strategy, "more_maps", 35),
                [fiveAffixes, sixAffixes], [Currency.Exalted], expectedCopies: 2);
    }

    public static void MapUseExaltFalseCompletesAtFourAffixes(string directory)
    {
        foreach (var strategy in Enum.GetValues<MapStrategy>())
            Run(directory, "关闭崇高-" + strategy, Rules(strategy), [Map("普通", 0), Map("稀有", 4)],
                [Currency.Alchemy], useExalt: false, expectedFallbackReads: [0]);
        Run(directory, "阶段3-B-白图点金同文保护已有命中", Rules(MapStrategy.ChaosExalt), [Map("普通", 0)],
            [Currency.Alchemy], useExalt: false, expectedCopies: 4, expectedFallbackReads: [0, 1], configure: environment =>
            {
                var reads = 0;
                environment.BeforeClipboardRead = () =>
                {
                    if (environment.Clicks.Count > 0 && ++reads == 2) Thread.Sleep(1000);
                };
            });
    }

    public static void MapChaosWhiteLoopsAndFillsWithoutScouring(string directory)
    {
        Run(directory, "B-白图连续混沌再补满", Rules(MapStrategy.ChaosExalt),
            [Map("普通", 0), Map("稀有", 4, 30), Map("稀有", 4, 31), Map("稀有", 4), Map("稀有", 5), Map("稀有", 6)],
            [Currency.Alchemy, Currency.Chaos, Currency.Chaos, Currency.Exalted, Currency.Exalted], expectedFallbackReads: [0]);
        Run(directory, "阶段3-B-白图点金已达标直接崇高", Rules(MapStrategy.ChaosExalt),
            [Map("普通", 0), Map("稀有", 4), Map("稀有", 5), Map("稀有", 6)],
            [Currency.Alchemy, Currency.Exalted, Currency.Exalted], expectedFallbackReads: [0]);
    }

    public static void MapChaosBrokenExaltAlwaysReturnsToChaos(string directory)
    {
        Run(directory, "B-首次崇高破坏目标", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4), Map("稀有", 5, 30), Map("稀有", 6)], [Currency.Exalted, Currency.Chaos]);
        Run(directory, "B-第二次崇高破坏目标", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4), Map("稀有", 5), Map("稀有", 6, 30), Map("稀有", 6)],
            [Currency.Exalted, Currency.Exalted, Currency.Chaos]);
    }

    public static void MapNightmareChaosCompletesWithoutAnyExalt(string directory)
    {
        Run(directory, "梦魇混沌达标", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4, 30, Nightmare), Map("稀有", 4, extra: Nightmare)], [Currency.Chaos]);
        Run(directory, "梦魇已达标", Rules(MapStrategy.ChaosExalt), [Map("稀有", 4, extra: Nightmare)], []);
    }

    public static void MapNewNightmareRestrictionKeepsCurrencyRules(string directory)
    {
        var map = ItemParsingChecks.ReadMapFixtureText("nightmare-generic-restriction");
        var rerolled = map.Replace("异界掉落: +102%", "异界掉落: +111%", StringComparison.Ordinal)
            .Replace("{ 后缀属性 \"标记之\" (等阶：1) }\n区域内有移动的印记地面，施加随机印记\n", "", StringComparison.Ordinal);
        Require(AffixEngine.GetAffixCount(rerolled) == 5, "洗后合成样本应留一个词缀空位");
        Run(directory, "新版梦魇混沌达标跳过崇高", Rules(MapStrategy.ChaosExalt, "quantity", 110),
            [map, rerolled], [Currency.Chaos]);
        Run(directory, "新版梦魇已达标", Rules(MapStrategy.ChaosExalt, "quantity", 100), [map], []);
        Run(directory, "新版梦魇点金策略拦截", Rules(), [map], [],
            error: "该地图只能使用混沌石修改，请切换策略");

        var traditional = ItemParsingChecks.UseTraditionalNightmareFields(map);
        var traditionalRerolled = ItemParsingChecks.UseTraditionalNightmareFields(rerolled)
            .Replace(ItemParsingChecks.TraditionalNightmareFooter, "", StringComparison.Ordinal);
        Run(directory, "繁中梦魇使用混沌且洗后无需尾注", Rules(MapStrategy.ChaosExalt, "quantity", 110),
            [traditional, traditionalRerolled], [Currency.Chaos]);
        Run(directory, "繁中梦魇无尾注仍拦截点金", Rules(), [traditionalRerolled], [],
            error: "该地图只能使用混沌石修改，请切换策略");
        Run(directory, "繁中梦魇已汙染仍先拦截", Rules(MapStrategy.ChaosExalt),
            [traditionalRerolled + "\n--------\n已汙染"], [], error: "地图已腐化，无法修改");
        Run(directory, "繁中梦魇未鑑定仍先拦截", Rules(MapStrategy.ChaosExalt),
            [traditionalRerolled + "\n--------\n未鑑定"], [], error: "请先鉴定地图");
    }

    public static void MapGroupedGoalsAndMissingPropertiesControlFlow(string directory)
    {
        var rules = Rules(MapStrategy.ChaosExalt);
        rules.Map.Groups.Clear();
        rules.Map.Groups.AddRange(MapGoalChecks.GroupedGoal().Groups);
        Run(directory, "属性组达标", rules, [MapGoalChecks.MapText("稀有", 4)], [], useExalt: false);
        Run(directory, "词缀组达标", rules,
            [MapGoalChecks.MapText("稀有", 4, null, null, affixGoal: true)], [], useExalt: false);
        Run(directory, "缺失属性先混沌", rules,
            [MapGoalChecks.MapText("稀有", 4, null), MapGoalChecks.MapText("稀有", 4)],
            [Currency.Chaos], useExalt: false);
        Run(directory, "属性组AND不满足先混沌", rules,
            [MapGoalChecks.MapText("稀有", 4, 89), MapGoalChecks.MapText("稀有", 4)],
            [Currency.Chaos], useExalt: false);
    }

    // 审查复现：地图首组词缀目标必须由地图规则判定，装备池为空时也应达标即停。
    public static void MapFirstGroupAffixGoalStopsAfterAlch(string directory)
    {
        var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = MapStrategy.AlchScourExalt } };
        rules.Map.Groups.Clear();
        var group = new GoalGroup { RequiredPrimaryHits = 1 };
        group.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
        rules.Map.Groups.Add(group);
        Require(rules.Validate().Ok, "首组词缀地图目标必须合法");
        Run(directory, "地图首组词缀达标即停", rules,
            [Map("普通", 0), MapGoalChecks.MapText("稀有", 4, null, null, affixGoal: true)],
            [Currency.Alchemy], useExalt: false, expectedFallbackReads: [0]);
    }

    // 审查复现：地图终检只看地图目标，装备排除词不参与。
    public static void MapIgnoresEquipmentExclusions(string directory)
    {
        var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = MapStrategy.AlchScourExalt } };
        rules.Map.Groups.Clear();
        var group = new GoalGroup { RequiredPrimaryHits = 1 };
        group.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
        rules.Map.Groups.Add(group);
        rules.ExcludeAffixes.Add(new AffixRule { Text = "反射" });
        Require(rules.Validate().Ok, "地图目标加装备排除必须合法");
        Run(directory, "装备排除不影响地图", rules,
            [Map("普通", 0), MapGoalChecks.MapText("稀有", 4, null, null, affixGoal: true, extra: "反射")],
            [Currency.Alchemy], useExalt: false, expectedFallbackReads: [0]);
    }

    public static void MapGlobalExclusionForcesTheSelectedRollback(string directory)
    {
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        {
            var rules = Rules(strategy);
            rules.Map.Groups.Clear();
            rules.Map.Groups.AddRange(MapGoalChecks.GroupedGoal().Groups);
            rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "反射" });
            var excluded = MapGoalChecks.MapText("稀有", 4, affixGoal: true, extra: "反射");
            var replies = strategy == MapStrategy.ChaosExalt
                ? new[] { excluded, Map("稀有", 6) } : new[] { excluded, Map("普通", 0), Map("稀有", 6) };
            Run(directory, "全局排除-" + strategy, rules, replies, strategy == MapStrategy.ChaosExalt
                ? [Currency.Chaos] : [Currency.Scouring, Currency.Alchemy],
                expectedFallbackReads: strategy == MapStrategy.ChaosExalt ? [] : [1]);
        }
    }

    public static void MapEveryCurrencyChecksCurrentPermissionsBeforeSelecting(string directory)
    {
        Run(directory, "点金后限制重铸", Rules(), [Map("普通", 0), Map("稀有", 4, 30, Nightmare)],
            [Currency.Alchemy], error: "无法使用重铸石", expectedFallbackReads: [0]);
        Run(directory, "重铸后限制点金", Rules(), [Map("稀有", 4, 30), Map("普通", 0, extra: Nightmare)],
            [Currency.Scouring], error: "无法使用点金石", expectedFallbackReads: [1]);
        Run(directory, "混沌被禁止", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4, 30, "只能使用瓦尔宝珠修改")], [], error: "无法使用混沌石");
        Run(directory, "阶段3-混沌后禁止继续混沌", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4, 30), Map("稀有", 4, 31, "只能使用瓦尔宝珠修改")],
            [Currency.Chaos], error: "无法使用混沌石");
        Run(directory, "崇高后限制回滚", Rules(), [Map("稀有", 4), Map("稀有", 5, 30, Nightmare)],
            [Currency.Exalted], error: "无法使用重铸石");
        Run(directory, "首次崇高后禁止继续崇高", Rules(),
            [Map("稀有", 4), Map("稀有", 5, extra: Nightmare)], [Currency.Exalted]);
    }

    public static void MapExaltUnchangedPreservesMatchAndStopsWithoutReclick(string directory)
    {
        Run(directory, "崇高同文保护", Rules(), [Map("稀有", 4)], [Currency.Exalted],
            error: "当前地图状态仍可手动取用", expectedCopies: 3, configure: environment =>
            {
                var reads = 0;
                environment.BeforeClipboardRead = () =>
                {
                    if (environment.Clicks.Count > 0 && ++reads == 2) Thread.Sleep(1000);
                };
            });
    }

    public static void MapExaltEmptyReadStopsWithManualTakeHint(string directory)
        => Run(directory, "崇高空读停止", Rules(), [Map("稀有", 4), null], [Currency.Exalted],
            error: "当前地图状态仍可手动取用", expectedCopies: 2, configure: environment =>
                environment.BeforeClipboardRead = () => { if (environment.Clicks.Count > 0) Thread.Sleep(1000); });

    public static void MapExaltRejectedTransitionStopsWithoutRollback(string directory)
        => Run(directory, "崇高转换拒绝", Rules(), [Map("稀有", 4), Map("稀有", 6)], [Currency.Exalted],
            error: "当前地图状态仍可手动取用");

    public static void MapGoalLogsContainEvidenceWithoutLoggingEveryMiss(string directory)
    {
        var environment = Run(directory, "目标日志限频", Rules(MapStrategy.ChaosExalt),
            [Map("稀有", 4, 30), Map("稀有", 4, 31), Map("稀有", 4, 32), Map("稀有", 4)],
            [Currency.Chaos, Currency.Chaos, Currency.Chaos], useExalt: false);
        var logs = environment.LogMessages.Where(message => message.StartsWith("[洗地图] 策略=", StringComparison.Ordinal)).ToArray();
        Require(logs.Length == 2 && logs[0].Contains("属性缺[more_currency]", StringComparison.Ordinal) &&
                logs[0].Contains("more_currency=30", StringComparison.Ordinal) &&
                logs[^1].Contains("命中组=[1]", StringComparison.Ordinal) &&
                logs[^1].Contains("prefix=2, suffix=2", StringComparison.Ordinal),
            "仅记录首个缺口和最终命中，保留策略、命中组、各组缺口、属性实际值及前后缀");
    }

    private static CraftRules Rules(MapStrategy strategy = MapStrategy.AlchScourExalt,
        string property = "more_currency", decimal minimum = 90)
    {
        var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = strategy } };
        rules.Map.Groups.Clear();
        var group = new GoalGroup();
        group.Properties.Add(new PropertyRequirement { Key = property, Min = minimum });
        rules.Map.Groups.Add(group);
        return rules;
    }

    private static string Map(string rarity, int count, decimal? quantity = 90, string extra = "")
        => MapGoalChecks.MapText(rarity, count, quantity, extra: extra);

    private static CraftTestEnvironment Run(string directory, string name, CraftRules rules, string?[] replies,
        string[] expectedCurrencies, bool useExalt = true, string? error = null, int? expectedCopies = null,
        Action<CraftTestEnvironment>? configure = null, int? expectedSelections = null, int[]? expectedFallbackReads = null)
    {
        Require(rules.Validate().Ok, "测试必须使用合法地图目标");
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => replies[Math.Min(environment.Clicks.Count, replies.Length - 1)];
        environment.BeforeSend = (action, _, _) =>
        {
            if (action == "left")
            {
                var index = environment.Clicks.Count;
                // 重铸用 Alt 临时切换，常驻选择的是点金石，不是重铸石。
                var resident = index < expectedCurrencies.Length && expectedCurrencies[index] == Currency.Scouring
                    ? Currency.Alchemy : index < expectedCurrencies.Length ? expectedCurrencies[index] : null;
                Require(index < expectedCurrencies.Length && resident is not null &&
                        environment.Selections[^1] == (int)Coordinates[resident].X,
                    name + " 提前出现非预期通货或多余点击");
            }
            return Task.CompletedTask;
        };
        configure?.Invoke(environment);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var request = new CraftRunRequest(1, rules.CreateSnapshot(), Coordinates, 10, false, false, "", 1, false,
            useExalt, null, CancellationToken.None, cancellation);
        var succeeded = false;
        var statuses = new List<string>();
        var run = new CraftRun(environment, request, (_, text, _) => statuses.Add(text),
            (_, _) => succeeded = true, _ => throw new InvalidOperationException("地图不应写Mode3诊断"));
        var reportContext = JsonSerializer.SerializeToElement(run.CreateReportContext());
        Require(reportContext.GetProperty("copyShortcutFallback").GetString() == "Ctrl+Alt+C",
            name + " 地图报告应声明 Ctrl+Alt+C 备用复制");
        Exception? failure = null;
        try { run.ExecuteAsync(cancellation.Token).GetAwaiter().GetResult(); }
        catch (Exception exception) { failure = exception; }
        Require(error is null ? succeeded && failure is null : !succeeded && failure is CraftRunException &&
                failure.Message.Contains(error, StringComparison.Ordinal),
            $"{name}: 预期 {(error ?? "成功")}，实际 {failure?.ToString() ?? (succeeded ? "成功" : "未完成")}");
        // 重铸点击的选中坐标是常驻点金；Alt 只临时切换实际使用的通货。
        var expectedClicks = expectedCurrencies.Select(currency =>
            (int)Coordinates[currency == Currency.Scouring ? Currency.Alchemy : currency].X).ToArray();
        var expectedPaired = expectedCurrencies.Select(currency => currency == Currency.Scouring).ToArray();
        // 常驻通货：重铸点击的常驻是点金；会话数 = 常驻序列的连续段数。
        var residents = expectedCurrencies.Select(currency => currency == Currency.Scouring ? Currency.Alchemy : currency).ToArray();
        var sessionCoords = residents.Where((resident, index) => index == 0 || resident != residents[index - 1])
            .Select(resident => (int)Coordinates[resident].X).ToArray();
        var derivedSessions = sessionCoords.Length;
        var actualSessions = expectedSelections ?? derivedSessions;
        Require(actualSessions >= derivedSessions, name + " 预期会话数不能少于常驻切换数");
        Require(environment.Selections.Count == actualSessions, name + $" 会话数不符：预期 {actualSessions}，实际 {environment.Selections.Count}");
        if (expectedSelections is null)
            Require(environment.Selections.SequenceEqual(sessionCoords), name + " 选币会话轨迹不符");
        Require(environment.Clicks.Select(click => click.Selected).SequenceEqual(expectedClicks) &&
                environment.Clicks.Select(click => click.Paired).SequenceEqual(expectedPaired),
            name + " 点击/Alt配对轨迹不符：实际[" +
            string.Join(",", environment.Clicks.Select(click => $"{click.Selected}:{click.Paired}")) + "] 预期[" +
            string.Join(",", expectedClicks.Zip(expectedPaired, (click, paired) => $"{click}:{paired}")) + "]");
        Require(run.UseCount == expectedCurrencies.Length && environment.ShiftHolds == actualSessions &&
                environment.ShiftReleases == actualSessions && !environment.IsShiftHeld &&
                environment.AltHolds == expectedPaired.Count(paired => paired) &&
                environment.AltReleases == expectedPaired.Count(paired => paired),
            name + " 点击统计及Shift会话不符：同一常驻通货应只选一次并保持Shift，重铸才用Alt");
        // 下标按未插入备用复制的预期序列计，0 为启动基线；每个指定读取只试一次备用键。
        var fallbackReads = expectedFallbackReads ?? [];
        var copies = expectedCopies ?? expectedCurrencies.Length + 1 + fallbackReads.Length;
        var expectedShortcuts = new List<(bool Shift, bool Alt)>();
        for (var read = 0; read < copies - fallbackReads.Length; read++)
        {
            expectedShortcuts.Add((read > 0, false));
            if (fallbackReads.Contains(read)) expectedShortcuts.Add((read > 0, true));
        }
        Require(environment.CopyShortcuts.SequenceEqual(expectedShortcuts),
            $"{name} 复制序列不符：预期 {string.Join(",", expectedShortcuts)}，实际 {string.Join(",", environment.CopyShortcuts)}");
        var summary = run.Measurement.Stop(failure?.Message ?? "匹配成功");
        Require(summary.SentClicks == run.UseCount && summary.CopyAttempts == copies, name + " 报告次数必须与实际输入一致");
        if (succeeded)
            Require(statuses.Any(status => status.Contains("前:", StringComparison.Ordinal) &&
                status.Contains("后:", StringComparison.Ordinal) && status.Contains("目标组:", StringComparison.Ordinal)), "地图状态应包含前后缀数和目标组");
        Console.WriteLine("INFO B1_MAP_TRACE " + JsonSerializer.Serialize(new
        {
            name, strategy = rules.Map.Strategy.ToString(), currencies = expectedCurrencies,
            clicks = run.UseCount, selections = environment.Selections.Count, copies,
            environment.ShiftHolds, environment.ShiftReleases, succeeded, result = failure?.Message ?? "匹配成功",
            environment.Selections,
            clickTrace = environment.Clicks.Select(click => new { click.Selected, click.Paired }),
            copyTrace = environment.CopyShortcuts.Select(copy => new { copy.Shift, copy.Alt }),
            environment.AltHolds, environment.AltReleases, environment.SentActions, environment.TraceActions,
        }));
        return environment;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
