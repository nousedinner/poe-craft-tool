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
