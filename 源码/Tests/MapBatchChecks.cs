using System.Windows;
using ShiKe.Tools.Craft;

internal static class MapBatchChecks
{
    private static readonly MapBackpack Backpack = new(new(-740, 210), new(-290, 369));
    private static readonly (int X, int Y)[] Cells = Enumerable.Range(0, MapBackpack.CellCount)
        .Select(Backpack.CellAt).Select(point => ((int)point.X, (int)point.Y)).ToArray();
    private static readonly Dictionary<string, Point> Coordinates = new()
    {
        [CraftSlot.MapBackpackFirst] = Backpack.First, [CraftSlot.MapBackpackLast] = Backpack.Last,
        [Currency.Alchemy] = new(30, 40), [Currency.Scouring] = new(50, 60), [Currency.Exalted] = new(70, 80),
        [Currency.Chaos] = new(90, 100),
    };
    private const string NonMap = "物品类别: 可堆叠通货\n稀有度: 普通\n测试通货";
    private static string ReadyMap => MapGoalChecks.MapText("稀有", 4);

    internal static void BackpackUsesBothCornersAndKeepsSingleDefault()
    {
        Require(Backpack.IsValid && Cells.Distinct().Count() == 60 &&
                Cells[0] == (-740, 210) && Cells[1] == (-740, 250) &&
                Cells[4] == (-740, 369) && Cells[5] == (-699, 210) &&
                Cells[59] == (-290, 369), "每列从上到下，换列要回到顶部，并保留负坐标");
        var rules = Rules();
        var coordinates = new Dictionary<string, Point>(Coordinates);
        Require(CraftEngine.CheckCoordinates(rules, coordinates, false, false, batchMaps: true) is null &&
                CraftEngine.CheckCoordinates(rules, coordinates, false, false) == "装备位置",
            "整包只用背包角点，单张仍由装备坐标启动");
        coordinates.Remove(CraftSlot.MapBackpackLast);
        Require(CraftEngine.CheckCoordinates(rules, coordinates, false, false, batchMaps: true) == MapBackpack.LastLabel,
            "缺右下格应提示具体槽位");
        coordinates[CraftSlot.MapBackpackLast] = new(Backpack.First.X + 10, Backpack.Last.Y);
        Require(CraftEngine.CheckCoordinates(rules, coordinates, false, false, batchMaps: true) is not null,
            "须拒绝横向无法展开 12 格的录制间距");
        Require(!new MapBackpack(Backpack.Last, Backpack.First).IsValid, "录制顺序颠倒应拒绝");
    }

    internal static void ReadsAndWashesEachSlotInOrder(string directory)
    {
        var items = new Dictionary<int, string?>
        {
            [1] = null, [2] = ReadyMap, [3] = ReadyMap,
            [4] = MapGoalChecks.MapText("稀有", 4, extra: "未鉴定"),
            [5] = MapGoalChecks.MapText("普通", 0), [6] = MapGoalChecks.MapText("稀有", 4, 30),
            [7] = ReadyMap, [8] = MapGoalChecks.MapText("稀有", 0),
        };
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, alt) =>
        {
            var cell = Array.IndexOf(Cells, environment.CopyPositions[^1]);
            if (cell == 7) environment.KeepCopySequence = true;
            if (cell == 8 && alt) return ReadyMap;
            return items.GetValueOrDefault(cell, NonMap);
        };
        environment.AfterSend = (action, _) =>
        {
            if (action != "left") return;
            var click = environment.ClickTargets[^1];
            var cell = Array.IndexOf(Cells, (click.X, click.Y));
            items[cell] = environment.Clicks[^1].Paired ? MapGoalChecks.MapText("普通", 0) : ReadyMap;
        };

        var reason = Run(environment, stashMaps: false);
        Require(environment.CopyPositions.Distinct().SequenceEqual(Cells), "应按 60 格原顺序逐格读取");
        Require(environment.CopyPositions.Count(point => point == Cells[1]) == 2 &&
                environment.CopyPositions.Count(point => point == Cells[7]) == 2,
            "空格和未写入新序号的旧文应在两次短探测内结束");
        Require(environment.CopyPositions.Count(point => point == Cells[2]) == 1 &&
                environment.CopyPositions.Count(point => point == Cells[3]) == 1 &&
                environment.CopyPositions.Count(point => point == Cells[5]) == 2,
            "已达标的同文邻格各自只读一次，白图只需一次基线和一次结果复制");
        Require(environment.ClickTargets.SequenceEqual(new[]
            {
                (Cells[5].X, Cells[5].Y, true), (Cells[6].X, Cells[6].Y, true), (Cells[6].X, Cells[6].Y, true),
            }) && environment.Clicks.Select(click => click.Paired).SequenceEqual(new[] { false, true, false }),
            "两张图应独立选币，点金和配对重铸都须精确落在本格");
        Require(reason.Contains("达标 5 张，跳过 1 张，非地图 52 格，未读到物品 2 格", StringComparison.Ordinal) &&
                environment.StashTargets.Count == 0 && environment.CompletionSounds.Count == 1 &&
                environment.CompletionMessages.Single() == reason, "整包完成一次，未开启存仓时地图留在原位");
    }

    internal static void StashesOnlyCompletedMaps(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        var fullMap = MapGoalChecks.MapText("稀有", 6);
        var earlyRead = true;
        environment.CopyReply = (_, _) =>
        {
            var point = environment.CopyPositions[^1];
            if (environment.StashTargets.Contains(point))
            {
                if (point == Cells[0] && earlyRead)
                {
                    earlyRead = false;
                    return fullMap;
                }
                return null;
            }
            if (point == Cells[0]) return fullMap;
            if (point == Cells[1]) return environment.Clicks.Count == 0 ? MapGoalChecks.MapText("普通", 0)
                : MapGoalChecks.MapText("稀有", environment.Clicks.Count + 3);
            return point == Cells[2] ? MapGoalChecks.MapText("稀有", 4, extra: "已腐化") : NonMap;
        };
        environment.AfterSend = (action, _) =>
        {
            if (action == "stash" && environment.StashTargets[^1] == Cells[1])
                Require(environment.Clicks.Count == 3, "点金及两次崇高确认后才能存第二张");
        };

        var reason = Run(environment, stashMaps: true, useExalt: true);
        Require(environment.StashTargets.SequenceEqual(Cells.Take(2)) &&
                environment.ClickTargets.SequenceEqual(Enumerable.Repeat((Cells[1].X, Cells[1].Y, true), 3)) &&
                environment.Selections.SequenceEqual(new[] { 30, 70 }),
            "本来达标和洗后达标的地图各存一次，腐化图和非地图保留");
        Require(environment.CopyPositions.Count(point => point == Cells[0]) == 4 &&
                environment.CopyPositions.Count(point => point == Cells[1]) == 6,
            "存仓后等到连续两次无新写入，允许一次延迟，不重复发点击");
        Require(reason.Contains("存仓复查通过 2 张", StringComparison.Ordinal) &&
                environment.CompletionSounds.Count == 1 && environment.CompletionMessages.Count == 1,
            "存仓应与整包完成共用一次提示");
    }

    internal static void FullRareOnlyMapsStashWithoutExaltAndContinue(string directory)
    {
        var first = ItemParsingChecks.ReadMapFixtureText("rare-only-t16-three");
        var second = ItemParsingChecks.ReadMapFixtureText("rare-only-t16-zarokh");
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) =>
        {
            var point = environment.CopyPositions[^1];
            if (environment.StashTargets.Contains(point)) return null;
            if (point == Cells[32]) return first;
            return point == Cells[33] ? second : NonMap;
        };
        var rules = new CraftRules { Mode = CraftMode.Map };
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "more_maps", Min = 35 });

        var reason = Run(environment, stashMaps: true, useExalt: true, rules: rules);
        Require(reason.StartsWith("整包遍历完成", StringComparison.Ordinal) &&
                reason.Contains("存仓复查通过 2 张", StringComparison.Ordinal),
            $"已满词缀地图应完成整包并存仓，实际：{reason}");
        Require(environment.Selections.Count == 0 && environment.Clicks.Count == 0 &&
                environment.StashTargets.SequenceEqual(Cells.Skip(32).Take(2)) &&
                environment.CopyPositions.Distinct().SequenceEqual(Cells),
            "两张地图不应尝试崇高，存仓后应继续读取后续格");
    }

    internal static void GenericCurrencyRestrictionSkipsUnknownBaseAndContinuesToNightmare(string directory)
    {
        var traditional = ItemParsingChecks.UseTraditionalNightmareFields(
            ItemParsingChecks.ReadMapFixtureText("nightmare-generic-restriction"));
        var unknown = traditional.Replace("\n夢魘地圖\n--------\n", "\n地圖（16階）\n--------\n夢魘地圖\n", StringComparison.Ordinal);
        var nightmare = traditional.Replace(ItemParsingChecks.TraditionalNightmareFooter, "", StringComparison.Ordinal);
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) =>
        {
            var point = environment.CopyPositions[^1];
            if (point == Cells[0]) return unknown;
            return point == Cells[1] ? nightmare : NonMap;
        };
        var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = MapStrategy.ChaosExalt } };
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 100 });

        var reason = Run(environment, stashMaps: false, useExalt: true, rules: rules);
        Require(reason.Contains("达标 1 张，跳过 1 张，非地图 58 格", StringComparison.Ordinal) &&
                environment.CopyPositions.Distinct().SequenceEqual(Cells) &&
                environment.Selections.Count == 0 && environment.Clicks.Count == 0 &&
                environment.LogMessages.Any(message => message.Contains("第 1 格跳过：已读取地图，但无法确认可用通货", StringComparison.Ordinal)),
            $"只有首段为梦魇底材的地图可以用新版尾注确认通货，整包应继续扫描，实际：{reason}");
    }

    internal static void StopsWhenTransferOrCurrencyResultIsUnconfirmed(string directory)
    {
        foreach (var reply in new[] { ReadyMap, "非物品的新剪贴板内容" })
        {
            var transfer = new CraftTestEnvironment(directory);
            transfer.CopyReply = (_, _) => transfer.StashTargets.Count == 0 ? ReadyMap : reply;
            Require(Run(transfer, stashMaps: true).Contains("未能确认达标地图已移出背包", StringComparison.Ordinal) &&
                    transfer.StashTargets.SequenceEqual(Cells.Take(1)) &&
                    transfer.CopyPositions.All(point => point == Cells[0]) && transfer.CompletionSounds.Count == 0,
                "读到原图或无法识别的新内容时，应停止在原格且只点击一次");
        }

        var currency = new CraftTestEnvironment(directory);
        currency.CopyReply = (_, _) => currency.Clicks.Count == 0 ? MapGoalChecks.MapText("普通", 0)
            : MapGoalChecks.MapText("稀有", 4, extra: "已腐化");
        var reason = Run(currency, stashMaps: true);
        Require(reason.Contains("地图已腐化", StringComparison.Ordinal) && currency.ClickTargets.Count == 1 &&
                currency.CopyPositions.All(point => point == Cells[0]) &&
                currency.StashTargets.Count == 0 && currency.CompletionSounds.Count == 0 && !currency.IsShiftHeld,
            "点击后读到异常必须按单图规则停止并释放 Shift，不转为跳过或存仓");
    }

    internal static void StopsOnLostForegroundOrBrokenClipboard(string directory)
    {
        var foreground = new CraftTestEnvironment(directory);
        var reason = Run(foreground, stashMaps: false, runClaimed: () => foreground.ForegroundHandle = (nint)2);
        Require(reason.Contains("原游戏窗口", StringComparison.Ordinal) &&
                foreground.SentActions.Count == 0 && foreground.CompletionSounds.Count == 0,
            "按热键时的前台身份应跨任务认领保留，同进程换窗口也应停止");

        var duringTransfer = new CraftTestEnvironment(directory) { CopyReply = (_, _) => ReadyMap };
        duringTransfer.BeforeSend = (action, _, _) =>
        {
            if (action == "stash") duringTransfer.TargetInForeground = false;
            return Task.CompletedTask;
        };
        reason = Run(duringTransfer, stashMaps: true);
        Require(reason.Contains("前台", StringComparison.Ordinal) && duringTransfer.StashTargets.Count == 0 &&
                duringTransfer.CopyPositions.SequenceEqual(Cells.Take(1)) && duringTransfer.CompletionSounds.Count == 0,
            "存仓按下前失焦时，结束整包而不发送点击");

        var clipboard = new CraftTestEnvironment(directory) { CanClearClipboard = false };
        reason = Run(clipboard, stashMaps: false);
        Require(reason.Contains("无法清空剪贴板", StringComparison.Ordinal) &&
                clipboard.CopyPositions.SequenceEqual(Cells.Take(1)) && clipboard.CompletionSounds.Count == 0,
            "明确的剪贴板故障不应当成空格连续跳过");
    }

    internal static void LastSlotCancellationAndSingleModeDoNotStash(string directory)
    {
        var interrupted = new CraftTestEnvironment(directory) { CopyReply = (_, _) => NonMap };
        var stopped = Run(interrupted, stashMaps: true, wire: engine =>
        {
            interrupted.AfterSend = (action, _) =>
            {
                if (action == "copy" && interrupted.CopyPositions[^1] == Cells[^1]) engine.Stop();
            };
        });
        Require(stopped == "已停止" && interrupted.CopyPositions.SequenceEqual(Cells) &&
                interrupted.StashTargets.Count == 0 && interrupted.CompletionSounds.Count == 0 &&
                interrupted.CompletionMessages.Count == 0, "最后一格复制中途停止也不应发完成提示");

        var single = new CraftTestEnvironment(directory) { CopyReply = (_, _) => ReadyMap };
        var reason = Run(single, stashMaps: true, batchMaps: false);
        Require(reason.StartsWith("匹配成功", StringComparison.Ordinal) && single.StashTargets.Count == 0 &&
                single.CopyPositions.SequenceEqual(new[] { (100, 200) }) && single.CompletionSounds.Count == 1,
            "单张模式保持原坐标与成功提示，存仓选项只随整包生效");
    }

    private static CraftRules Rules()
    {
        var rules = new CraftRules { Mode = CraftMode.Map };
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "more_currency", Min = 90 });
        return rules;
    }

    private static string Run(CraftTestEnvironment environment, bool stashMaps, bool batchMaps = true,
        Action? runClaimed = null, Action<CraftEngine>? wire = null, bool useExalt = false, CraftRules? rules = null)
    {
        var engine = new CraftEngine(environment, null, environment.ReleaseAllKeysAsync, runClaimed: runClaimed);
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Stopped += message => stopped.TrySetResult(message);
        wire?.Invoke(engine);
        try
        {
            var coordinates = new Dictionary<string, Point>(Coordinates) { [CraftSlot.Item] = new(100, 200) };
            rules ??= Rules();
            if (batchMaps)
                engine.StartMapBatch(rules, coordinates, 10, true, true, "fixture", 10, useExalt, stashMaps);
            else
                engine.Start(rules, coordinates, 10, true, true, "fixture", 10, false, useExalt);
            return stopped.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        finally { Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "整包引擎应能完成清理"); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
