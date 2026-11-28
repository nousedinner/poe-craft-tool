using System.Text.Json.Nodes;
using ShiKe.Tools.Craft;

internal static class MapGoalChecks
{
    public static void MapRegistrationAndSnapshotKeepLegacyModeValues()
    {
        Require(new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal, CraftMode.Harvest, CraftMode.Map }
            .Select(mode => (int)mode).SequenceEqual([1, 2, 3, 4, 5]), "旧模式编号保持，新地图模式为5");
        Require(Currency.ModeCurrencies[CraftMode.Map].SequenceEqual(
            [Currency.Alchemy, Currency.Scouring, Currency.Chaos, Currency.Exalted]), "地图通货子集顺序固定");
        var rules = new CraftRules { Mode = CraftMode.Map, MapStrategy = MapStrategy.ChaosExalt };
        var group = new GoalGroup();
        group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40 });
        rules.GoalGroups.Add(group);
        var copy = rules.CreateSnapshot();
        rules.MapStrategy = MapStrategy.AlchScourExalt;
        group.Properties[0].Min = 100;
        Require(copy.MapStrategy == MapStrategy.ChaosExalt && copy.GoalGroups[0].Properties[0].Min == 40,
            "运行策略和目标必须独立快照");
        Require(copy.Validate().Ok && new CraftRules().MapStrategy == MapStrategy.AlchScourExalt,
            "地图纯属性目标合法，旧规则默认点金策略");
        copy.MapStrategy = (MapStrategy)99;
        Require(!copy.Validate().Ok, "未知地图策略不能启动");
    }

    public static void MapPresetRoundTripsStrategiesAndDefaultsLegacy()
    {
        foreach (var grouped in new[] { false, true })
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        {
            var rules = new CraftRules { Mode = CraftMode.Map, MapStrategy = strategy };
            rules.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
            var json = CraftPreset.FromRules(rules).ToJson();
            if (!grouped) json.Remove("goal_groups");
            Require(json["map_strategy"]!.GetValue<string>() ==
                    (strategy == MapStrategy.ChaosExalt ? "chaos_exalt" : "alch_scour_exalt"), "策略使用稳定的存储名");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            var target = new CraftRules();
            restored.ApplyTo(target);
            Require(target.MapStrategy == strategy && restored.MapStrategy == strategy &&
                    target.PrimaryAffixes.Single().Text == "无常", "新旧目标格式均保留策略并应用到规则");
            json.Remove("map_strategy");
            CraftPreset.FromJson(json).ApplyTo(target);
            Require(target.MapStrategy == MapStrategy.AlchScourExalt, "缺字段的旧预设必须重置点金策略，不能残留混沌");
        }
    }

    public static void MapPresetRejectsInvalidStrategyFields()
    {
        foreach (var value in new[] { "null", "0", "true", "[]", "{}", "\"unknown\"", "\"ChaosExalt\"", "\"\"" })
        {
            var json = JsonNode.Parse("{\"map_strategy\":" + value + "}")!.AsObject();
            try { CraftPreset.FromJson(json); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("非法 map_strategy 被接受：" + value);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
