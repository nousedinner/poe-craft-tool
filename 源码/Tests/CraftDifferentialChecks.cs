using System.Text.Json;
using System.Text.Json.Nodes;
using ShiKe.Tools.Craft;

internal static partial class ItemParsingChecks
{
    internal static JsonNode EquipmentProjection(string text, bool includeFractured)
    {
        var parsed = AffixEngine.ParseItem(text, includeFractured);
        var matches = new List<object>();
        // 固定旧四模式，与重构前的八套配置逐项比较；地图另有流程/目标用例。
        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal, CraftMode.Harvest })
        foreach (var secondaryOnly in new[] { false, true })
        {
            var rules = new CraftRules { Mode = mode, PrimaryHitCount = secondaryOnly ? 0 : 2,
                SecondaryHitCount = secondaryOnly ? 1 : 0 };
            rules.PrimaryAffixes.AddRange(new[] { "生命", "最大生命", "闪电", "基础电", "法术", "物理伤害" }
                .Select(word => new AffixRule { Text = word }));
            rules.SecondaryAffixes.AddRange(new[] { "抗性", "施法速度", "力量", "魔力", "技能", "测试装备" }
                .Select(word => new AffixRule { Text = word }));
            rules.ExcludeAffixes.Add(new AffixRule { Text = "无法" });
            var result = AffixEngine.CheckAffixes(parsed, rules);
            matches.Add(new { mode, secondaryOnly, result.PrimaryHits, result.SecondaryHits, result.HasExclude,
                result.MatchedPrimary, result.MatchedSecondary, result.MatchedExclude,
                result.MatchedPrimaryRules, result.MatchedSecondaryRules, result.MatchedExcludeRules,
                meets = result.MeetsFinalRules(rules) });
        }
        return JsonSerializer.SerializeToNode(new
        {
            parsed.Rarity, parsed.ItemName, parsed.MatchLines, parsed.MatchCandidates,
            parsed.ExplicitAffixCount, parsed.HeaderLineCount, parsed.RecognizedExplicitHeaderCount, matches,
        })!;
    }

    public static void EquipmentParsingAndGoalsMatchBaseline()
    {
        var fixture = ReadCraftFixture("equipment");
        var cases = fixture["cases"]!.AsArray();
        Require(cases.Count >= 322, "必须包含从 27 份实机报告提取的 322 段装备文本");
        foreach (var entry in cases)
        {
            var text = entry!["text"]!.GetValue<string>();
            foreach (var includeFractured in new[] { false, true })
                Require(JsonNode.DeepEquals(entry[includeFractured ? "fractured" : "default"],
                        EquipmentProjection(text, includeFractured)),
                    $"装备解析/判定与 2f363e2 基线不同：{entry["id"]}，破碎计数={includeFractured}");
        }
        Console.WriteLine($"INFO 装备差分 {cases.Count} 文本 × 2 计数档 × 8 配置，全部一致");
    }

    internal static JsonObject ReadCraftFixture(string name)
    {
        using var stream = typeof(ItemParsingChecks).Assembly.GetManifestResourceStream(
            $"ShiKe.InternalTests.Fixtures.craft-{name}.json")
            ?? throw new InvalidOperationException($"缺少固定差分夹具 {name}");
        return JsonNode.Parse(stream)!.AsObject();
    }
}

internal static partial class CraftFlowChecks
{
    public static void RegalMissContinuesToExaltAndCompletes(string directory)
        => AssertRegalExaltRoute(directory, exaltMatches: true);

    public static void RegalAndExaltMissReturnToScouring(string directory)
        => AssertRegalExaltRoute(directory, exaltMatches: false);

    private static void AssertRegalExaltRoute(string directory, bool exaltMatches)
    {
        var normal = Item("普通");
        var magic = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var regalMiss = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var afterExalt = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量",
            exaltMatches ? "+10% 移动速度" : "+8 智慧");
        var replies = new List<string> { normal, magic, regalMiss, afterExalt };
        if (!exaltMatches) replies.AddRange([normal, magic, Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+10% 移动速度")]);
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => replies[Math.Min(environment.Clicks.Count, replies.Count - 1)];
        Run(Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"), environment, useExalt: true);
        var expected = exaltMatches ? new[] { 60, 40, 70 } : new[] { 60, 40, 70, 50, 60, 40 };
        Require(environment.Selections.SequenceEqual(expected) &&
                environment.Clicks.SequenceEqual(expected.Select(position => (position, false))) &&
                environment.CopyShortcuts.Count == (exaltMatches ? 5 : 9) &&
                environment.ShiftHolds == expected.Length && environment.ShiftReleases == expected.Length &&
                environment.AltHolds == 0 && environment.AltReleases == 0 && !environment.IsShiftHeld,
            "富豪未达标必须继续崇高；崇高仍未达标才重铸。选币、点击、复制和修饰键次数须保持");
    }

    public static void GoalMapGoldenTrajectories(string directory)
    {
        var expected = ItemParsingChecks.ReadCraftFixture("trajectories")["cases"];
        var actual = CaptureGoalMapTrajectories(directory);
        foreach (var (name, trace) in actual)
            Require(JsonNode.DeepEquals(expected![name], trace),
                $"{name} 与 2f363e2 轨迹不同。预期 {expected[name]}；实际 {trace}");
        Require(expected!.AsObject().Count == actual.Count, "不得减少黄金轨迹");
        Console.WriteLine($"INFO 轨迹差分 {actual.Count} 条，选币/点击/复制/Shift/Alt/结果全部一致");
    }

    internal static JsonObject CaptureGoalMapTrajectories(string directory)
    {
        var traces = new JsonObject();
        var normal = Item("普通");
        var miss = Item("魔法", "+9 最大魔力");
        var one = Item("魔法", "+51 最大生命");
        var two = Item("魔法", "+51 最大生命", "+20% 冰霜抗性");
        var rareMiss = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+7 力量");
        var rareHit = Item("稀有", "+51 最大生命", "+20% 冰霜抗性", "+10% 移动速度");
        var exaltHit = rareMiss + "\n{ 后缀属性 \"速度\" }\n+10% 移动速度";
        var exaltMiss = rareMiss + "\n{ 后缀属性 \"智慧\" }\n+8 智慧";
        Check("single", Rules(CraftMode.Single, "最大生命"), [miss, one]);
        Check("harvest", Rules(CraftMode.Harvest, "最大生命"), [miss, rareHit], harvest: true);
        Check("mode2", Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), [miss, one, two]);
        Check("scour-alch", Rules(CraftMode.AltAug, "最大生命"), [rareMiss, normal, rareHit], scourAlch: true);
        Check("mode3-exalt-complete", Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"),
            [normal, two, rareMiss, exaltHit], exalt: true);
        Check("mode3-exalt-scour", Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"),
            [normal, two, rareMiss, exaltMiss, normal, two, rareHit], exalt: true);
        Check("mode3-augment", Rules(CraftMode.AltAugRegal, "最大生命", "冰霜抗性", "移动速度"),
            [rareMiss, normal, miss, one, two, rareHit]);
        Check("fractured", Rules(CraftMode.AltAug, "冰霜抗性"),
            [CraftLoopChecks.FracturedAmulet, CraftLoopChecks.FracturedAmulet + "\n{ 后缀属性 \"冰\" }\n+20% 冰霜抗性"]);
        Check("zero", Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"), [miss, MagicZero("零"), two]);
        Check("header-a", Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"),
            [miss, one, Item("魔法") + "+51 最大生命"], failure: true);
        Check("header-b", Rules(CraftMode.AltAug, "最大生命", "冰霜抗性"),
            [miss, one, MagicZero("零", ImplicitAffixHeaders)], failure: true);
        Check("supplement", Rules(CraftMode.Single, "最大生命"), [miss, miss, one], stall: "supplement");
        Check("late-recheck", Rules(CraftMode.Single, "最大生命"), [miss, one], stall: "late");
        Check("tenth-window", Rules(CraftMode.Single, "最大生命"), [miss], stall: "stop", failure: true);
        return traces;

        void Check(string name, CraftRules rules, string[] replies, bool harvest = false, bool scourAlch = false,
            bool exalt = false, bool failure = false, string? stall = null)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            var readWindow = -1;
            var readsInWindow = 0;
            environment.BeforeClipboardRead = () =>
            {
                if (stall is not null && environment.Clicks.Count > 0 &&
                    (stall == "stop" || environment.Clicks.Count == 1) && ++readsInWindow == 2) Thread.Sleep(1000);
            };
            environment.CopyReply = (_, _) =>
            {
                var clicks = environment.Clicks.Count + environment.BenchClicks.Count;
                if (readWindow != clicks) { readWindow = clicks; readsInWindow = 0; }
                if (stall == "late" && clicks == 1 && readsInWindow >= 2) return replies[^1];
                if (stall is not null && clicks > 0 && (stall == "stop" || clicks == 1) && readsInWindow < 2)
                {
                    // 固定每窗一份同文；超过 900ms 观察预算，避免机器负载改变黄金复制次数。
                    return replies[0];
                }
                var index = harvest ? clicks - 1 : clicks;
                return replies[Math.Min(index, replies.Length - 1)];
            };
            var result = Run(rules, environment, expectSuccess: !failure, mode2ScourAlch: scourAlch,
                useExalt: exalt, exhaustionThreshold: 1);
            traces[name] = JsonSerializer.SerializeToNode(new
            {
                result, environment.Selections,
                clicks = environment.Clicks.Select(click => new { click.Selected, click.Paired }),
                benchClicks = environment.BenchClicks.Select(point => new { point.X, point.Y }),
                copies = environment.CopyShortcuts.Select(copy => new { copy.Shift, copy.Alt }),
                environment.ShiftHolds, environment.ShiftReleases, environment.AltHolds, environment.AltReleases,
                environment.SentActions, environment.TraceActions,
            });
        }
    }
}
