using System.Windows;
using ShiKe.Tools.Craft;

internal static partial class CraftFlowChecks
{
    public static void Mode3FracturedScouringReusesMagicBase(string directory)
    {
        var rare = FracturedMode3Item("稀有");
        var magic = FracturedMode3Item("魔法");
        var augmented = FracturedMode3Item("魔法", "+20% 冰霜抗性");
        string[] states =
        [
            rare, magic, augmented,
            FracturedMode3Item("稀有", "+20% 冰霜抗性", "+8 力量"),
            FracturedMode3Item("稀有", "+20% 冰霜抗性", "+8 力量", "+7 智慧"),
            magic, augmented, FracturedMode3Item("稀有", "+20% 冰霜抗性", "移动速度提高 10%"),
        ];
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => states[environment.Clicks.Count];

        Run(Mode3FracturedRules(), environment, useExalt: true, coordinates: WithoutTransmutation());

        (int Selected, bool Paired)[] expected = [(50, false), (30, false), (40, false), (70, false),
            (50, false), (30, false), (40, false)];
        Require(rare.Replace("稀有度: 稀有", "稀有度: 魔法", StringComparison.Ordinal) == magic &&
                environment.Clicks.SequenceEqual(expected) && !environment.IsShiftHeld,
            "只变稀有度的重铸须确认，崇高失败回蓝后重新增幅，两轮都无需蜕变");
    }

    public static void Mode3FracturedMagicUsesCurrentAffixes(string directory)
    {
        var environment = new CraftTestEnvironment(directory);
        environment.CopyReply = (_, _) => environment.Clicks.Count == 0
            ? FracturedMode3Item("魔法", "+20% 冰霜抗性")
            : FracturedMode3Item("稀有", "+20% 冰霜抗性", "移动速度提高 10%");

        Run(Mode3FracturedRules(), environment, coordinates: WithoutTransmutation());

        Require(environment.Selections.SequenceEqual([40]) &&
                environment.Clicks.SequenceEqual([(40, false)]) && !environment.IsShiftHeld,
            "已有两条达标词缀的破碎蓝装应直接富豪");
    }

    public static void Mode3FracturedRechecksLateChanges(string directory)
    {
        var rules = Mode3FracturedRules();
        rules.ExcludeAffixes.Add(new AffixRule { Text = "力量" });
        var altered = FracturedMode3Item("魔法", "+20% 冰霜抗性");
        var finished = FracturedMode3Item("稀有", "+20% 冰霜抗性", "移动速度提高 10%");
        Check("改造", FracturedMode3Item("魔法", "+8 力量"), altered, [20, 40]);
        Check("重铸", FracturedMode3Item("稀有"), FracturedMode3Item("魔法"), [50, 30, 40]);

        void Check(string name, string baseline, string late, int[] currencies)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            environment.CopyReply = (_, _) => environment.Clicks.Count switch
            {
                0 => baseline,
                1 when environment.Selections.Count == 1 => baseline,
                1 => late,
                2 when currencies.Length == 3 => altered,
                _ => finished,
            };

            Run(rules, environment, coordinates: WithoutTransmutation());

            Require(environment.Clicks.SequenceEqual(currencies.Select(currency => (currency, false))) &&
                    environment.Selections.SequenceEqual(currencies.Prepend(currencies[0])) &&
                    environment.LogMessages.Any(log => log.Contains("补点前复查已确认原击的变化", StringComparison.Ordinal)),
                $"{name}应在复查确认迟到结果，避免再点一颗");
            if (name == "改造")
                Require(environment.LogMessages.Any(log => log.Contains("相同的破碎装备，提前收窗", StringComparison.Ordinal)),
                    "破碎蓝装连续同文应先收窗复查");
        }
    }

    public static void Mode3FracturedScouringRejectsUnexpectedAffixes(string directory)
    {
        var magic = FracturedMode3Item("魔法");
        Check("锁词变化", magic.Replace("+62 最大魔力", "+63 最大魔力", StringComparison.Ordinal), "无法确认原有的破碎词缀");
        Check("仍有可洗词缀", FracturedMode3Item("魔法", "+8 力量"), "只保留原有的破碎词缀");
        Check("稀有度错误", Item("普通"), "应读到魔法物品");

        void Check(string name, string observed, string expected)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name));
            environment.CopyReply = (_, _) => environment.Clicks.Count == 0
                ? FracturedMode3Item("稀有", "+8 力量") : observed;

            var reason = Run(Mode3FracturedRules(), environment, expectSuccess: false, coordinates: WithoutTransmutation());

            Require(reason.Contains(expected, StringComparison.Ordinal) &&
                    environment.Clicks.SequenceEqual([(50, false)]) && !environment.IsShiftHeld,
                $"{name}时应停在重铸确认，实际 {reason}");
        }
    }

    public static void Mode3FracturedChecksBeforeSpendingCurrency(string directory)
    {
        var rare = FracturedMode3Item("稀有");
        var rules = Mode3FracturedRules();
        Check("锁词不明", rare.Replace("破碎的 ", "", StringComparison.Ordinal), rules, "无法确认锁定的词缀");
        Check("普通底材缺蜕变坐标", Item("稀有", "+8 力量"), rules, "录制「蜕变石」的坐标");
        rules.ExcludeAffixes.Add(new AffixRule { Text = "最大魔力" });
        Check("锁词命中排除", rare, rules, "破碎词缀命中排除「最大魔力」");

        void Check(string name, string baseline, CraftRules testRules, string expected)
        {
            var environment = new CraftTestEnvironment(Path.Combine(directory, name)) { CopyReply = (_, _) => baseline };

            var reason = Run(testRules, environment, expectSuccess: false, coordinates: WithoutTransmutation());

            Require(reason.Contains(expected, StringComparison.Ordinal) &&
                    environment.Selections.Count == 0 && environment.Clicks.Count == 0,
                $"{name}时应在用币前停止，实际 {reason}");
        }
    }

    private static CraftRules Mode3FracturedRules() => Rules(CraftMode.AltAugRegal, "最大魔力", "冰霜抗性", "移动速度");

    private static Dictionary<string, Point> WithoutTransmutation()
    {
        var coordinates = new Dictionary<string, Point>(Coordinates);
        coordinates.Remove(Currency.Transmutation);
        return coordinates;
    }

    private static string FracturedMode3Item(string rarity, params string[] otherAffixes)
        => Item(rarity, ["+62 最大魔力", ..otherAffixes]).Replace("{ 前缀属性 \"样本\" }\n+62 最大魔力",
            "{ 破碎的 前缀属性 \"样本\" }\n+62 最大魔力", StringComparison.Ordinal) + "\n--------\n分裂之物";
}
